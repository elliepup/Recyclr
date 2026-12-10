using System.IO;
using System.Text.RegularExpressions;

namespace Recyclr.Services;

/// <summary>
/// A plain-text log in %LOCALAPPDATA%\Recyclr\logs, one file per day, kept for 14 days.
/// It records what IT needs to work out a failure on someone else's machine: sign-in errors
/// with their codes, failed and throttled requests, loads and restore summaries. It never
/// records tokens, and doesn't list items, though a SharePoint error message quoted in it can
/// name a file. Writing never throws.
/// </summary>
public static partial class Log
{
    private static readonly object Gate = new();
    private const int KeepDays = 14;

    /// <summary>Where logs go. Tests point it at a temp folder.</summary>
    internal static string? FolderOverride { get; set; }
    public static string Folder => FolderOverride ?? Path.Combine(AppPaths.Data, "logs");

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {Describe(ex)}");

    /// <summary>Type and message of an exception and its inner exceptions, on one line.</summary>
    public static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException)
        {
            var code = e is ServiceException { Status: { } status } se ? $" [HTTP {status}{(se.Code is null ? "" : $", {se.Code}")}]" : "";
            parts.Add($"{e.GetType().Name}{code}: {e.Message}");
        }
        return string.Join(" --> ", parts);
    }

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {Scrub(message).ReplaceLineEndings(" ")}{Environment.NewLine}";
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(Path.Combine(Folder, $"recyclr-{DateTime.Now:yyyy-MM-dd}.log"), line);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Deletes logs older than two weeks.</summary>
    public static void Prune()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var file in Directory.GetFiles(Folder, "recyclr-*.log"))
                if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-KeepDays)) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The last lines written, oldest first, across the newest files.</summary>
    public static IReadOnlyList<string> Tail(int count)
    {
        var lines = new List<string>();
        try
        {
            lock (Gate)
            {
                if (!Directory.Exists(Folder)) return lines;
                foreach (var file in Directory.GetFiles(Folder, "recyclr-*.log").OrderDescending())
                {
                    lines.InsertRange(0, File.ReadAllLines(file));
                    if (lines.Count >= count) break;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return lines.Count > count ? lines[^count..] : lines;
    }

    /// <summary>Removes anything that looks like a token, in case an error message carries one.</summary>
    internal static string Scrub(string text) => Secret().Replace(text, m => $"{m.Groups[1].Value}[removed]");

    [GeneratedRegex(@"(Bearer\s+|access_token=|refresh_token=|id_token=|client_secret=)[A-Za-z0-9\-_.~+/%=]+", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();
}
