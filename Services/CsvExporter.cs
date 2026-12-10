using System.Globalization;
using System.IO;
using System.Text;
using Recyclr.Models;

namespace Recyclr.Services;

/// <summary>
/// Writes recycle bin items as CSV, a record IT can keep before restoring or file with a ticket.
/// UTF-8 with a byte-order mark so Excel shows accented and CJK names correctly.
/// </summary>
public static class CsvExporter
{
    private static readonly string[] Header =
    [
        "Name", "Type", "Original location", "Full URL", "Deleted by", "Deleted by email",
        "Deleted", "Size (bytes)", "Stage", "Recycle bin ID",
    ];

    public static async Task WriteAsync(string path, string siteUrl, IEnumerable<RecycleItem> items, CancellationToken ct = default)
    {
        await using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        await writer.WriteLineAsync(Row(Header));
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(Row(Fields(siteUrl, item)));
        }
    }

    private static readonly string[] RunHeader =
    [
        "Outcome", "Error", "Name", "Original location", "Deleted by", "Deleted by email", "Deleted",
        "Recycle bin ID", "Restored by", "Restore started",
    ];

    /// <summary>One restore run from the history, one row per item with its outcome.</summary>
    public static async Task WriteRunAsync(string path, RestoreRun run, IEnumerable<RestoreRunItem> items, CancellationToken ct = default)
    {
        await using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        await writer.WriteLineAsync(Row(RunHeader));
        var by = string.IsNullOrEmpty(run.RestoredByUsername) ? run.RestoredBy : $"{run.RestoredBy} <{run.RestoredByUsername}>";
        var started = run.Started.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        foreach (var i in items)
        {
            ct.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(Row(
            [
                i.Outcome switch
                {
                    RestoreOutcome.Restored => run.KeepBoth ? "Restored (kept both)" : "Restored",
                    RestoreOutcome.NameConflict => "Name conflict",
                    RestoreOutcome.Failed => "Failed",
                    _ => "Not restored",
                },
                i.Error ?? "",
                i.Name,
                i.Location,
                i.DeletedBy,
                i.DeletedByEmail,
                i.DeletedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                i.Id,
                by,
                started,
            ]));
        }
    }

    internal static string[] Fields(string siteUrl, RecycleItem item) =>
    [
        item.Name,
        item.IsFolder ? "Folder" : string.IsNullOrEmpty(item.Kind.Label) ? "File" : item.Kind.Label,
        item.Location,
        FullUrl(siteUrl, item),
        item.DeletedBy.Name,
        item.DeletedByEmail,
        // Sortable and unambiguous in any locale; Excel still reads it as a date.
        item.DeletedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        item.IsFolder ? "" : item.SizeBytes.ToString(CultureInfo.InvariantCulture),
        item.Stage == 2 ? "Second stage" : "First stage",
        item.Id,
    ];

    private static string FullUrl(string siteUrl, RecycleItem item) =>
        siteUrl.TrimEnd('/') + "/" + string.Join('/', $"{item.Location.Trim('/')}/{item.Name}"
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString));

    internal static string Row(IEnumerable<string> fields) => string.Join(',', fields.Select(Escape));

    internal static string Escape(string value)
    {
        // A leading = + - @ makes Excel treat the cell as a formula; a file named
        // "=HYPERLINK(...)" must stay text. The apostrophe is Excel's own text marker.
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }
}
