using Recyclr.Models;

namespace Recyclr.Services;

/// <summary>Sample data with realistic delays. Used when no ClientId is configured.</summary>
public sealed class MockRecycleBinService : IRecycleBinService
{
    private static readonly SiteInfo[] Sites =
    [
        new("https://contoso.sharepoint.com/sites/finance", "Finance"),
        new("https://contoso.sharepoint.com/sites/board", "Board"),
        new("https://contoso.sharepoint.com/sites/people", "People & Culture"),
        new("https://contoso.sharepoint.com/sites/legal", "Legal"),
    ];

    public MockRecycleBinService()
    {
        // Fixed "now" so the sample data reads consistently.
        Format.Clock = () => new DateTime(2026, 12, 1, 9, 12, 0);
    }

    public bool IsDemo => true;

    public Task<AccountInfo?> SignInAsync(bool interactive, CancellationToken ct) =>
        Task.FromResult<AccountInfo?>(new AccountInfo("Alex Morgan", "alex@contoso.com"));

    public Task SignOutAsync() => Task.CompletedTask;

    public async Task<IReadOnlyList<SiteInfo>> FindSitesAsync(string query, CancellationToken ct)
    {
        await Task.Delay(150, ct);
        return Sites.Where(s => s.Title.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public Task<SiteInfo> ResolveSiteAsync(string url, CancellationToken ct) =>
        Task.FromResult(Sites.FirstOrDefault(s => s.Url.Equals(url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                        ?? new SiteInfo(url.TrimEnd('/'), url.TrimEnd('/').Split('/')[^1]));

    public async Task<RecycleBinSnapshot> LoadAsync(SiteInfo site, IProgress<int>? progress, CancellationToken ct)
    {
        await Task.Delay(400, ct);
        var items = SampleData.Create();
        progress?.Report(items.Count);
        return new RecycleBinSnapshot(items, IsSiteAdmin: true);
    }

    public async Task<RestoreResult> RestoreAsync(SiteInfo site, IReadOnlyList<RecycleItem> batch, bool keepBoth, CancellationToken ct)
    {
        await Task.Delay(70, ct);
        if (keepBoth) return new RestoreResult(batch, []);

        // Pretend the "(final)" files were recreated after the deletion, so they clash on restore.
        var conflicts = batch.Where(i => i.Name.Contains("(final)", StringComparison.Ordinal)).ToList();
        return new RestoreResult(
            batch.Except(conflicts).ToList(),
            conflicts.Select(i => new RestoreFailure(i,
                $"A file with the name {i.Location.TrimStart('/')}/{i.Name} already exists.", IsNameConflict: true)).ToList());
    }
}
