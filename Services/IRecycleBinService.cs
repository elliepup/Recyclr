using Recyclr.Models;

namespace Recyclr.Services;

/// <summary>A SharePoint site collection. <see cref="Url"/> is absolute, without a trailing slash.</summary>
public sealed record SiteInfo(string Url, string Title, bool IsUnresolved = false)
{
    public string Host => new Uri(Url).Host;
    public string Initial => string.IsNullOrEmpty(Title) ? "?" : Title[..1].ToUpperInvariant();
    /// <summary>The URL without "https://", which every site shares.</summary>
    public string ShortUrl => Url.Replace("https://", "", StringComparison.OrdinalIgnoreCase);
}

public sealed record AccountInfo(string Name, string Username);

public sealed record RecycleBinSnapshot(IReadOnlyList<RecycleItem> Items, bool IsSiteAdmin);

/// <param name="IsNameConflict">
/// Something with the same name already sits where the item would go back. These can be
/// retried with <c>keepBoth</c>; other failures (missing parent, permissions) can't.
/// </param>
public sealed record RestoreFailure(RecycleItem Item, string Message, bool IsNameConflict = false);

public sealed record RestoreResult(IReadOnlyList<RecycleItem> Restored, IReadOnlyList<RestoreFailure> Failed);

public sealed class ServiceException(string message, int? status = null, string? code = null) : Exception(message)
{
    public int? Status { get; } = status;
    /// <summary>The SharePoint or Graph error code, e.g. "-2130575257, Microsoft.SharePoint.SPException".</summary>
    public string? Code { get; } = code;
}

/// <summary>
/// Everything the UI needs from Microsoft 365. All calls run as the signed-in user
/// (delegated permissions), so results are limited to what that user can see and do.
/// </summary>
public interface IRecycleBinService
{
    bool IsDemo { get; }

    /// <summary>Returns null when sign-in needs the user and <paramref name="interactive"/> is false, or the user cancels.</summary>
    Task<AccountInfo?> SignInAsync(bool interactive, CancellationToken ct);
    Task SignOutAsync();

    /// <summary>An empty query lists the user's followed sites.</summary>
    Task<IReadOnlyList<SiteInfo>> FindSitesAsync(string query, CancellationToken ct);
    Task<SiteInfo> ResolveSiteAsync(string url, CancellationToken ct);

    Task<RecycleBinSnapshot> LoadAsync(SiteInfo site, IProgress<int>? progress, CancellationToken ct);

    /// <summary>
    /// Restores one batch. Items that fail are reported, not thrown. With <paramref name="keepBoth"/>,
    /// a name conflict is resolved by renaming so the restored item and the existing one both stay.
    /// SharePoint Online renames the existing item ("Report (1).docx"); the restored one keeps its name.
    /// </summary>
    Task<RestoreResult> RestoreAsync(SiteInfo site, IReadOnlyList<RecycleItem> batch, bool keepBoth, CancellationToken ct);
}
