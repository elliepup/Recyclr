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
/// Finds the largest recent burst of deletions by one person: at least
/// <see cref="DetectorOptions.MinItems"/> items with no gap longer than
/// <see cref="DetectorOptions.MaxGap"/>. The recycle bin doesn't say which client did the
/// deleting, so this is a heuristic, not a record.
/// </summary>
public static class DeletionEventDetector
{
    public static DeletionEvent? Detect(IEnumerable<RecycleItem> items, DateTime now, DetectorOptions? options = null)
    {
        var o = options ?? DetectorOptions.Default;
        List<RecycleItem>? best = null;
        foreach (var group in items.Where(i => now - i.DeletedAt <= o.Lookback).GroupBy(i => i.DeletedBy))
        {
            var sorted = group.OrderBy(i => i.DeletedAt).ToList();
            int start = 0;
            for (int k = 1; k <= sorted.Count; k++)
            {
                if (k < sorted.Count && sorted[k].DeletedAt - sorted[k - 1].DeletedAt <= o.MaxGap) continue;
                int count = k - start;
                if (count >= o.MinItems && (best is null || count > best.Count)) best = sorted.GetRange(start, count);
                start = k;
            }
        }
        if (best is null) return null;

        return new DeletionEvent(best, best[0].DeletedBy, best[0].DeletedAt, best[^1].DeletedAt, CommonFolder(best));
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
