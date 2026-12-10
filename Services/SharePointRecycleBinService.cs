using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Recyclr.Models;

namespace Recyclr.Services;

/// <summary>
/// Live implementation. Microsoft Graph for sign-in identity and finding sites;
/// SharePoint REST for the recycle bin itself, since that is where bulk restore lives.
/// </summary>
public sealed class SharePointRecycleBinService : IRecycleBinService
{
    // SharePoint's cap per GetRecycleBinItems call; PnP PowerShell pages the same way.
    private const int PageSize = 5000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private readonly AppConfig _config;
    private readonly AuthService? _auth;
    private readonly Func<string[], CancellationToken, Task<string>> _getToken;
    private readonly HttpClient _http;

    // Site collection admins use the site collection bin (both stages, every subsite);
    // everyone else uses the web's bin, which is all SharePoint lets them read.
    private readonly Dictionary<string, string> _scopeBySite = new(StringComparer.OrdinalIgnoreCase);

    public SharePointRecycleBinService(AppConfig config, Func<IntPtr> owner)
        : this(config, new AuthService(config, owner))
    {
    }

    private SharePointRecycleBinService(AppConfig config, AuthService auth)
        : this(config, auth.GetTokenAsync, new HttpClientHandler())
    {
        _auth = auth;
    }

    /// <summary>For tests: tokens from <paramref name="getToken"/>, HTTP through <paramref name="handler"/>.</summary>
    internal SharePointRecycleBinService(
        AppConfig config, Func<string[], CancellationToken, Task<string>> getToken, HttpMessageHandler handler)
    {
        _config = config;
        _getToken = getToken;
        _http = new HttpClient(new ThrottlingHandler(handler)) { Timeout = TimeSpan.FromSeconds(100) };
        // Decorated traffic is throttled less aggressively by SharePoint Online.
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "NONISV|Recyclr|Recyclr/0.1");
    }

    private AuthService Auth => _auth ?? throw new InvalidOperationException("Sign-in isn't available in this configuration.");

    public bool IsDemo => false;

    // ------------------------------------------------------------------ account

    public async Task<AccountInfo?> SignInAsync(bool interactive, CancellationToken ct)
    {
        var result = await Auth.AcquireAsync(AuthService.GraphScopes, interactive, ct, selectAccount: interactive);
        if (result is null) return null;
        var name = result.ClaimsPrincipal?.FindFirst("name")?.Value;
        return new AccountInfo(string.IsNullOrWhiteSpace(name) ? result.Account.Username : name, result.Account.Username);
    }

    public Task SignOutAsync() => Auth.SignOutAsync();

    // ------------------------------------------------------------------ sites

    public async Task<IReadOnlyList<SiteInfo>> FindSitesAsync(string query, CancellationToken ct)
    {
        var path = string.IsNullOrWhiteSpace(query)
            ? "me/followedSites?$select=webUrl,displayName"
            : $"sites?search={Uri.EscapeDataString(query.Trim())}&$select=webUrl,displayName&$top=25";
        var page = await GraphGetAsync<ODataPage<GraphSite>>(path, ct);
        return page.Value
            .Where(s => !string.IsNullOrEmpty(s.WebUrl))
            .Select(s => new SiteInfo(s.WebUrl!.TrimEnd('/'), s.DisplayName ?? s.WebUrl!))
            .ToList();
    }

    public async Task<SiteInfo> ResolveSiteAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ServiceException("That doesn't look like a SharePoint site URL.");

        // Keep only the site collection part: /sites/x, /teams/x, /personal/x, or the root.
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var sitePath = segments.Length >= 2 && segments[0].ToLowerInvariant() is "sites" or "teams" or "personal"
            ? $"/{segments[0]}/{segments[1]}"
            : "";
        var graphPath = sitePath.Length == 0 ? $"sites/{uri.Host}" : $"sites/{uri.Host}:{sitePath}";

        var site = await GraphGetAsync<GraphSite>($"{graphPath}?$select=webUrl,displayName", ct);
        var webUrl = (site.WebUrl ?? $"https://{uri.Host}{sitePath}").TrimEnd('/');
        return new SiteInfo(webUrl, site.DisplayName ?? webUrl);
    }

    // ------------------------------------------------------------------ recycle bin

    public async Task<RecycleBinSnapshot> LoadAsync(SiteInfo site, IProgress<int>? progress, CancellationToken ct)
    {
        // Site collection admins read the site collection's bin: both stages, every subsite.
        // Try it rather than asking: currentuser.IsSiteAdmin is false for admins who get the
        // right through a Microsoft 365 group's owners, though SharePoint lets them in. Anyone
        // else is refused, and reads the site's own bin (first stage only).
        var scope = "site";

        var sitePath = new Uri(site.Url).AbsolutePath.TrimEnd('/');
        var items = new List<RecycleItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // One stage at a time: asking for both at once (itemState=0) was seen to leave out
        // second-stage items. The site's own bin has no second stage.
        foreach (var stage in new[] { FirstStage, SecondStage })
        {
            if (stage == SecondStage && scope == "web") break;
            var pagingInfo = "";
            while (true)
            {
                using var response = await GetWithRetryAsync(site, PageUrl(scope, pagingInfo, stage), ct);
                if (scope == "site" && stage == FirstStage && pagingInfo.Length == 0
                    && response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                {
                    Log.Info($"No access to the site collection recycle bin of {site.Url} with {string.Join(", ", _config.SharePointScopes)}; " +
                             "reading the site's bin (first stage only). Site collection admins need AllSites.FullControl.");
                    scope = "web";
                    continue;
                }
                if (!response.IsSuccessStatusCode) throw await ErrorFromAsync(response, ct);
                var page = await response.Content.ReadFromJsonAsync<ODataPage<SpRecycleBinItem>>(Json, ct)
                           ?? new ODataPage<SpRecycleBinItem>();

                int added = 0;
                foreach (var raw in page.Value)
                {
                    if (!seen.Add(raw.Id)) continue;
                    items.Add(Map(raw, sitePath, stage));
                    added++;
                }
                progress?.Report(items.Count);

                // A short page is the last one; a page of only repeats means paging isn't advancing.
                if (page.Value.Count < PageSize || added == 0) break;
                pagingInfo = NextPagingInfo(page.Value[^1]);
            }
        }

        _scopeBySite[site.Url] = scope;
        items.Sort((a, b) => b.DeletedAt.CompareTo(a.DeletedAt));
        return new RecycleBinSnapshot(items, IsSiteAdmin: scope == "site");
    }

    internal const int FirstStage = 1, SecondStage = 2;

    // A page of 5,000 items is a download of several MB, and SharePoint Online (or a proxy on the
    // way) sometimes drops the connection partway through, more often when the site is busy. Pages
    // are only read, so retrying one is safe; what was already loaded is kept.
    internal const int MaxLoadAttempts = 4;
    /// <summary>Wait before retry n is n times this. Tests set it to zero.</summary>
    internal TimeSpan RetryDelayUnit { get; set; } = TimeSpan.FromSeconds(3);

    private async Task<HttpResponseMessage> GetWithRetryAsync(SiteInfo site, string relativeUrl, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await SharePointSendAsync(site, HttpMethod.Get, relativeUrl, null, ct);
            }
            catch (Exception ex) when (attempt < MaxLoadAttempts && IsDroppedConnection(ex, ct))
            {
                var delay = RetryDelayUnit * attempt;
                Log.Warn($"Connection dropped reading the recycle bin of {site.Url} ({Log.Describe(ex)}); " +
                         $"retrying in {delay.TotalSeconds:0}s, attempt {attempt + 1} of {MaxLoadAttempts}");
                await Task.Delay(delay, ct);
            }
        }
    }

    /// <summary>
    /// The network failed rather than SharePoint answering: a reset or closed connection, or the
    /// request timing out. Not the user cancelling, and not an HTTP error status (those are answers).
    /// </summary>
    internal static bool IsDroppedConnection(Exception ex, CancellationToken ct) =>
        !ct.IsCancellationRequested && ex switch
        {
            HttpRequestException { StatusCode: null } => true,
            IOException => true,
            TaskCanceledException => true, // HttpClient's own timeout
            _ => false,
        };

    // orderBy=0 (default); itemState 1 = first stage, 2 = second stage. pagingInfo is built from
    // the previous page's last item, the same format PnP PowerShell uses; empty for the first page.
    internal static string PageUrl(string scope, string pagingInfo, int itemState) =>
        $"_api/{scope}/GetRecycleBinItems(rowLimit={PageSize},isAscending=false,orderBy=0,itemState={itemState},pagingInfo=@p)" +
        $"?@p={Uri.EscapeDataString(ODataString(pagingInfo))}";

    internal static string NextPagingInfo(SpRecycleBinItem last) =>
        $"id={last.Id}&title={WebUtility.UrlEncode(last.Title ?? last.LeafName ?? "")}";

    public async Task<RestoreResult> RestoreAsync(SiteInfo site, IReadOnlyList<RecycleItem> batch, bool keepBoth, CancellationToken ct)
    {
        var scope = _scopeBySite.GetValueOrDefault(site.Url, "web");

        using (var response = await RestoreByIdsAsync(site, scope, batch.Select(i => i.Id), keepBoth, ct))
        {
            if (response.IsSuccessStatusCode) return new RestoreResult(batch, []);
        }

        // RestoreByIds stops at the first failure (a name conflict, a missing parent), possibly
        // after restoring some of the batch. Go one at a time so each item gets its own outcome.
        // Single items go through RestoreByIds too, so keepBoth applies to them as well.
        var restored = new List<RecycleItem>();
        var failed = new List<RestoreFailure>();
        foreach (var item in batch)
        {
            ct.ThrowIfCancellationRequested();
            using var response = await RestoreByIdsAsync(site, scope, [item.Id], keepBoth, ct);
            if (response.IsSuccessStatusCode) { restored.Add(item); continue; }

            var error = await ErrorFromAsync(response, ct);
            // Already gone from the bin means the failed batch call restored it.
            if (await StillInBinAsync(site, scope, item.Id, ct))
                failed.Add(new RestoreFailure(item, error.Message, IsNameConflict(error)));
            else restored.Add(item);
        }
        return new RestoreResult(restored, failed);
    }

    private Task<HttpResponseMessage> RestoreByIdsAsync(
        SiteInfo site, string scope, IEnumerable<string> ids, bool keepBoth, CancellationToken ct)
    {
        // bRenameExistingItems is what the SharePoint UI sends to keep both copies on a name
        // conflict. It is undocumented, so it is only sent when the user asks to keep both.
        // Verified live: the item already in the folder becomes "Name (1).ext".
        object body = keepBoth
            ? new { ids = ids.ToArray(), bRenameExistingItems = true }
            : new { ids = ids.ToArray() };
        return SharePointSendAsync(site, HttpMethod.Post, $"_api/{scope}/RecycleBin/RestoreByIds", body, ct);
    }

    /// <summary>
    /// SharePoint reports "already exists" as a generic SPException, so the message is the
    /// reliable signal. 0x81020067 (-2130575257) is the file-exists code where one is given.
    /// </summary>
    internal static bool IsNameConflict(ServiceException error) =>
        error.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase) ||
        error.Code?.StartsWith("-2130575257", StringComparison.Ordinal) == true;

    private async Task<bool> StillInBinAsync(SiteInfo site, string scope, string id, CancellationToken ct)
    {
        using var response = await SharePointSendAsync(site, HttpMethod.Get, $"_api/{scope}/RecycleBin('{id}')", null, ct);
        return response.StatusCode != HttpStatusCode.NotFound;
    }

    /// <param name="stage">The stage that was asked for; when not given, the item's own ItemState.</param>
    internal static RecycleItem Map(SpRecycleBinItem raw, string sitePath, int? stage = null)
    {
        // DirName is server-relative without a leading slash: "sites/finance/Shared Documents/Q4".
        var dir = "/" + (raw.DirName ?? "").Trim('/');
        var location = sitePath.Length > 0 && dir.StartsWith(sitePath + "/", StringComparison.OrdinalIgnoreCase)
            ? dir[sitePath.Length..]
            : dir;

        var name = string.IsNullOrEmpty(raw.LeafName) ? raw.Title ?? "(untitled)" : raw.LeafName;
        // SP.RecycleBinItemType: 1 File, 3 ListItem, 4 List, 5 Folder, 6 FolderWithLists, 10 Web.
        bool isFolder = raw.ItemType is 5 or 6;
        var kind = raw.ItemType switch
        {
            5 or 6 => FileKind.Folder,
            3 => FileKind.Other("ITEM"),
            4 => FileKind.Other("LIST"),
            10 => FileKind.Other("SITE"),
            _ => FileKind.FromName(name),
        };

        return new RecycleItem
        {
            Id = raw.Id,
            Name = name,
            Location = location,
            DeletedBy = People.Get(raw.DeletedByName, raw.DeletedByEmail),
            DeletedByEmail = raw.DeletedByEmail ?? "",
            DeletedAt = raw.DeletedDate.LocalDateTime,
            Kind = kind,
            IsFolder = isFolder,
            SizeBytes = isFolder ? 0 : raw.Size,
            Stage = stage ?? (raw.ItemState == SecondStage ? SecondStage : FirstStage),
        };
    }

    // ------------------------------------------------------------------ http

    private async Task<T> GraphGetAsync<T>(string pathAndQuery, CancellationToken ct) where T : new()
    {
        var token = await _getToken(AuthService.GraphScopes, ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://graph.microsoft.com/v1.0/" + pathAndQuery);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw await ErrorFromAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? new T();
    }

    private async Task<HttpResponseMessage> SharePointSendAsync(
        SiteInfo site, HttpMethod method, string relativeUrl, object? body, CancellationToken ct)
    {
        var scopes = _config.SharePointScopes.Select(s => $"https://{site.Host}/{s}").ToArray();
        var token = await _getToken(scopes, ct);

        var request = new HttpRequestMessage(method, $"{site.Url}/{relativeUrl}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/json;odata=nometadata");
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return await _http.SendAsync(request, ct);
    }

    private static string ODataString(string value) => "'" + value.Replace("'", "''") + "'";

    /// <summary>Pulls the human-readable message out of a Graph or SharePoint error body.</summary>
    internal static async Task<ServiceException> ErrorFromAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        string? message = null, code = null;
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.TryGetProperty("odata.error", out var sp))
            {
                if (sp.TryGetProperty("code", out var c)) code = c.GetString();
                if (sp.TryGetProperty("message", out var m) && m.TryGetProperty("value", out var v))
                    message = v.GetString();
            }
            else if (root.TryGetProperty("error", out var g))
            {
                if (g.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString();
                if (g.TryGetProperty("message", out var gm))
                    message = gm.ValueKind == JsonValueKind.String ? gm.GetString()
                            : gm.TryGetProperty("value", out var gv) ? gv.GetString() : null;
            }
        }
        catch (JsonException) { }

        message ??= status switch
        {
            401 => "Your sign-in wasn't accepted. Your organization may need to approve Recyclr.",
            403 => "You don't have permission to do that on this site.",
            404 => "Not found.",
            _ => $"{(int)response.StatusCode} {response.ReasonPhrase}",
        };
        return new ServiceException(message, status, code);
    }

    // ------------------------------------------------------------------ wire types

    private sealed class ODataPage<T>
    {
        public List<T> Value { get; set; } = [];
    }

    private sealed class GraphSite
    {
        public string? WebUrl { get; set; }
        public string? DisplayName { get; set; }
    }

    internal sealed class SpRecycleBinItem
    {
        public string Id { get; set; } = "";
        public string? Title { get; set; }
        public string? LeafName { get; set; }
        public string? DirName { get; set; }
        public int ItemType { get; set; }
        public int ItemState { get; set; }
        public long Size { get; set; }
        public DateTimeOffset DeletedDate { get; set; }
        public string? DeletedByName { get; set; }
        public string? DeletedByEmail { get; set; }
    }
}
