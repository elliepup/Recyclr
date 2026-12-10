using Recyclr.Models;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Recyclr.Services;

public enum RestoreOutcome { Restored, NameConflict, Failed, NotRestored }

/// <summary>One restore run: what was asked for, by whom, and how it ended.</summary>
public sealed class RestoreRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string SiteUrl { get; set; } = "";
    public string SiteTitle { get; set; } = "";
    public string RestoredBy { get; set; } = "";
    public string RestoredByUsername { get; set; } = "";
    public DateTime Started { get; set; }
    public DateTime Finished { get; set; }
    public bool KeepBoth { get; set; }
    public int Requested { get; set; }
    public int Restored { get; set; }
    public int Conflicts { get; set; }
    public int Failed { get; set; }
    public int NotRestored { get; set; }
    public bool Cancelled { get; set; }
    /// <summary>Set when the run stopped on an error (network, sign-in), not by the user.</summary>
    public string? StoppedBecause { get; set; }

    public bool HadProblems => Restored < Requested;

    [System.Text.Json.Serialization.JsonIgnore]
    public string RequestedText => Format.Count(Requested, "item");

    public string ResultText =>
        Cancelled ? "Cancelled"
        : StoppedBecause is not null ? "Stopped on an error"
        : !HadProblems ? (KeepBoth ? "Restored, kept both" : "Restored")
        : "Partly restored";

    public string DetailText
    {
        get
        {
            var parts = new List<string> { $"{Restored:N0} of {Requested:N0} restored" };
            if (Conflicts > 0) parts.Add(Format.Count(Conflicts, "name conflict"));
            if (Failed > 0) parts.Add($"{Failed:N0} failed");
            if (NotRestored > 0) parts.Add($"{NotRestored:N0} not reached");
            return string.Join(" · ", parts);
        }
    }

    public string WhenText => Started.ToString("MMM d, yyyy 'at' h:mm tt");
    public string DurationText
    {
        get
        {
            var d = Finished - Started;
            return d.TotalSeconds < 60 ? $"{Math.Max(1, (int)d.TotalSeconds)} s" : $"{(int)d.TotalMinutes} min {d.Seconds} s";
        }
    }
}

/// <summary>What happened to one item in a run.</summary>
public sealed record RestoreRunItem(
    string Id, string Name, string Location, string DeletedBy, string DeletedByEmail,
    DateTime DeletedAt, RestoreOutcome Outcome, string? Error);

/// <summary>
/// Restore runs kept on this computer, per site. SharePoint keeps no record of restores, so this
/// is the only one. Layout: history[.demo]/&lt;site key&gt;/index.jsonl (one summary per line,
/// cheap to list) plus &lt;run id&gt;.json with the per-item outcomes.
/// </summary>
public sealed class RestoreHistory
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly string _root;

    public RestoreHistory(bool demo) : this(Path.Combine(AppPaths.Data, demo ? "history.demo" : "history")) { }

    /// <summary>For tests: keep the history under <paramref name="root"/>.</summary>
    internal RestoreHistory(string root) => _root = root;

    public async Task SaveAsync(RestoreRun run, IReadOnlyList<RestoreRunItem> items)
    {
        var dir = SiteDir(run.SiteUrl);
        Directory.CreateDirectory(dir);
        // Items first: an index line never points at a missing file.
        await using (var fs = File.Create(Path.Combine(dir, $"{run.Id}.json")))
            await JsonSerializer.SerializeAsync(fs, items, Json);
        await File.AppendAllTextAsync(Path.Combine(dir, "index.jsonl"), JsonSerializer.Serialize(run, Json) + "\n");
    }

    /// <summary>Newest first. Unreadable lines are skipped rather than losing the whole history.</summary>
    public IReadOnlyList<RestoreRun> Load(string siteUrl)
    {
        var index = Path.Combine(SiteDir(siteUrl), "index.jsonl");
        if (!File.Exists(index)) return [];
        var runs = new List<RestoreRun>();
        foreach (var line in File.ReadLines(index))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { if (JsonSerializer.Deserialize<RestoreRun>(line, Json) is { } run) runs.Add(run); }
            catch (JsonException) { }
        }
        runs.Reverse();
        return runs;
    }

    public async Task<IReadOnlyList<RestoreRunItem>> LoadItemsAsync(RestoreRun run)
    {
        var path = Path.Combine(SiteDir(run.SiteUrl), $"{run.Id}.json");
        if (!File.Exists(path)) return [];
        await using var fs = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<List<RestoreRunItem>>(fs, Json) ?? [];
    }

    private string SiteDir(string siteUrl)
    {
        // A readable prefix for anyone browsing the folder, a hash so it is unique and path-safe.
        var uri = new Uri(siteUrl);
        var readable = string.Concat((uri.Host.Split('.')[0] + uri.AbsolutePath.Replace('/', '-'))
            .Where(c => char.IsLetterOrDigit(c) || c == '-')).TrimEnd('-');
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(siteUrl.TrimEnd('/').ToLowerInvariant())))[..12];
        return Path.Combine(_root, $"{readable}-{hash}".ToLowerInvariant());
    }
}
