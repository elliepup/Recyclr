using Recyclr.Models;

namespace Recyclr.Services;

public sealed record DeletionEvent(IReadOnlyList<RecycleItem> Items, Person Person, DateTime Start, DateTime End, string FolderName);

/// <summary>What counts as a mass deletion. Adjustable in Settings.</summary>
public sealed record DetectorOptions(int MinItems, int MaxGapMinutes, int LookbackDays)
{
    public static readonly DetectorOptions Default = new(MinItems: 100, MaxGapMinutes: 3, LookbackDays: 14);

    public TimeSpan MaxGap => TimeSpan.FromMinutes(MaxGapMinutes);
    public TimeSpan Lookback => TimeSpan.FromDays(LookbackDays);
}

/// <summary>
/// Finds recent bursts of deletions by one person: at least
/// <see cref="DetectorOptions.MinItems"/> items with no gap longer than
/// <see cref="DetectorOptions.MaxGap"/>. The recycle bin doesn't say which client did the
/// deleting, so this is a heuristic, not a record.
/// </summary>
public static class DeletionEventDetector
{
    /// <summary>The largest event, or null. This is the one the recycle bin's banner shows.</summary>
    public static DeletionEvent? Detect(IEnumerable<RecycleItem> items, DateTime now, DetectorOptions? options = null) =>
        DetectAll(items, now, options).OrderByDescending(e => e.Items.Count).FirstOrDefault();

    /// <summary>Every burst that meets the thresholds, newest first. One person can have several.</summary>
    public static IReadOnlyList<DeletionEvent> DetectAll(IEnumerable<RecycleItem> items, DateTime now, DetectorOptions? options = null)
    {
        var o = options ?? DetectorOptions.Default;
        var events = new List<DeletionEvent>();
        foreach (var group in items.Where(i => now - i.DeletedAt <= o.Lookback).GroupBy(i => i.DeletedBy))
        {
            var sorted = group.OrderBy(i => i.DeletedAt).ToList();
            int start = 0;
            for (int k = 1; k <= sorted.Count; k++)
            {
                if (k < sorted.Count && sorted[k].DeletedAt - sorted[k - 1].DeletedAt <= o.MaxGap) continue;
                if (k - start >= o.MinItems)
                {
                    var burst = sorted.GetRange(start, k - start);
                    events.Add(new DeletionEvent(burst, burst[0].DeletedBy, burst[0].DeletedAt, burst[^1].DeletedAt, CommonFolder(burst)));
                }
                start = k;
            }
        }
        return [.. events.OrderByDescending(e => e.End)];
    }

    /// <summary>Last segment of the deepest folder every item sits in (or is).</summary>
    private static string CommonFolder(List<RecycleItem> items)
    {
        string[]? common = null;
        foreach (var item in items)
        {
            var dir = item.Location.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var path = item.IsFolder ? [.. dir, item.Name] : dir;
            if (common is null) { common = path; continue; }
            int n = 0;
            while (n < common.Length && n < path.Length &&
                   string.Equals(common[n], path[n], StringComparison.OrdinalIgnoreCase)) n++;
            common = common[..n];
        }
        return common is { Length: > 0 } ? common[^1] : "the site";
    }
}
