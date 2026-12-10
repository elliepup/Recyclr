using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Recyclr.Models;
using Recyclr.Services;
using SpItem = Recyclr.Services.SharePointRecycleBinService.SpRecycleBinItem;

namespace Recyclr.Tests;

public class MappingTests
{
    private static SpItem Raw(string? dir = "sites/finance/Shared Documents/Q4", string? leaf = "Budget.xlsx",
                              int type = 1, int state = 1) => new()
    {
        Id = "id-1", Title = "Budget title", LeafName = leaf, DirName = dir, ItemType = type, ItemState = state,
        Size = 2048, DeletedDate = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
        DeletedByName = "Jamie Chen", DeletedByEmail = "jamie@contoso.com",
    };

    [Fact]
    public void Location_drops_the_site_path()
    {
        Assert.Equal("/Shared Documents/Q4", SharePointRecycleBinService.Map(Raw(), "/sites/finance").Location);
    }

    [Fact]
    public void Location_matches_the_site_path_case_insensitively()
    {
        Assert.Equal("/Shared Documents/Q4", SharePointRecycleBinService.Map(Raw(), "/Sites/Finance").Location);
    }

    [Fact]
    public void Location_keeps_paths_that_only_start_like_the_site()
    {
        // "/sites/fin" must not eat the front of "/sites/finance".
        Assert.Equal("/sites/finance/Shared Documents/Q4", SharePointRecycleBinService.Map(Raw(), "/sites/fin").Location);
    }

    [Fact]
    public void Location_on_the_root_site_is_the_whole_path()
    {
        Assert.Equal("/Shared Documents", SharePointRecycleBinService.Map(Raw(dir: "Shared Documents"), "").Location);
    }

    [Fact]
    public void Maps_files()
    {
        var item = SharePointRecycleBinService.Map(Raw(), "/sites/finance");

        Assert.Equal("id-1", item.Id);
        Assert.Equal("Budget.xlsx", item.Name);
        Assert.Equal(FileKind.Excel, item.Kind);
        Assert.False(item.IsFolder);
        Assert.Equal(2048, item.SizeBytes);
        Assert.Equal(1, item.Stage);
        Assert.Equal("Jamie Chen", item.DeletedBy.Name);
        Assert.Equal("jamie@contoso.com", item.DeletedByEmail);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero).LocalDateTime, item.DeletedAt);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void Maps_folders_without_a_size(int type)
    {
        var item = SharePointRecycleBinService.Map(Raw(leaf: "Q4", type: type), "/sites/finance");
        Assert.True(item.IsFolder);
        Assert.Equal(FileKind.Folder, item.Kind);
        Assert.Equal(0, item.SizeBytes);
    }

    [Theory]
    [InlineData(3, "ITEM")]
    [InlineData(4, "LIST")]
    [InlineData(10, "SITE")]
    public void Labels_non_file_items(int type, string label)
    {
        Assert.Equal(label, SharePointRecycleBinService.Map(Raw(type: type), "/sites/finance").Kind.Label);
    }

    [Fact]
    public void Second_stage_items_are_stage_2()
    {
        Assert.Equal(2, SharePointRecycleBinService.Map(Raw(state: 2), "/sites/finance").Stage);
    }

    [Fact]
    public void Uses_the_title_when_there_is_no_leaf_name()
    {
        Assert.Equal("Budget title", SharePointRecycleBinService.Map(Raw(leaf: null), "/sites/finance").Name);
    }
}

public class PagingTests
{
    [Fact]
    public void First_page_passes_an_empty_paging_string()
    {
        var url = SharePointRecycleBinService.PageUrl("site", "", 1);
        Assert.StartsWith("_api/site/GetRecycleBinItems(rowLimit=5000,", url);
        Assert.Contains("itemState=1,", url);
        Assert.EndsWith("pagingInfo=@p)?@p=%27%27", url);
    }

    [Fact]
    public void Paging_string_quotes_are_doubled_and_escaped()
    {
        Assert.EndsWith("?@p=%27it%27%27s%27", SharePointRecycleBinService.PageUrl("web", "it's", 1));
    }

    [Fact]
    public void Next_page_is_keyed_on_the_last_id_and_url_encoded_title()
    {
        var info = SharePointRecycleBinService.NextPagingInfo(new SpItem { Id = "abc", Title = "R&D budget 100%" });
        Assert.Equal("id=abc&title=R%26D+budget+100%25", info);
    }

    [Fact]
    public void Next_page_falls_back_to_the_leaf_name()
    {
        var info = SharePointRecycleBinService.NextPagingInfo(new SpItem { Id = "abc", LeafName = "O'Brien.docx" });
        Assert.Equal("id=abc&title=O%27Brien.docx", info);
    }
}

public class SharePointRecycleBinServiceTests
{
    private static readonly SiteInfo Site = new("https://contoso.sharepoint.com/sites/finance", "Finance");

    private static SharePointRecycleBinService Service(FakeHandler handler) =>
        new(new AppConfig(), (_, _) => Task.FromResult("token"), handler) { RetryDelayUnit = TimeSpan.Zero };

    private static HttpRequestException Dropped() =>
        new("Error while copying content to a stream.",
            new System.IO.IOException("Unable to read data from the transport connection: An existing connection was forcibly closed by the remote host."));

    private static string Page(IEnumerable<int> ids) => JsonSerializer.Serialize(new
    {
        value = ids.Select(i => new
        {
            Id = $"id-{i}", Title = $"File {i}.txt", LeafName = $"File {i}.txt", DirName = "sites/finance/Shared Documents",
            ItemType = 1, ItemState = 1, Size = "10", DeletedDate = "2026-12-01T09:00:00Z",
            DeletedByName = "Jamie Chen", DeletedByEmail = "jamie@contoso.com",
        }),
    });

    private static HttpResponseMessage CurrentUser(bool admin) => FakeHandler.Json($$"""{"IsSiteAdmin":{{(admin ? "true" : "false")}}}""");

    // ------------------------------------------------------------------ loading

    [Fact]
    public async Task Loads_every_page_until_a_short_one()
    {
        var handler = new FakeHandler(r =>
            r.Url.Contains("itemState=2") ? FakeHandler.Json(Page([]))
            : r.Url.Contains("@p=''") ? FakeHandler.Json(Page(Enumerable.Range(1, 5000)))
            : FakeHandler.Json(Page(Enumerable.Range(5001, 3))));
        var progress = new List<int>();

        var snapshot = await Service(handler).LoadAsync(Site, new SyncProgress(progress.Add), CancellationToken.None);

        Assert.Equal(5003, snapshot.Items.Count);
        Assert.True(snapshot.IsSiteAdmin);
        Assert.Equal([5000, 5003, 5003], progress);
        var pages = handler.Requests.Where(r => r.Url.Contains("itemState=1")).ToList();
        Assert.Equal(2, pages.Count);
        Assert.All(pages, p => Assert.Contains("/_api/site/", p.Url));
        Assert.Contains("@p='id=id-5000&title=File+5000.txt'", pages[1].Url);
    }

    [Fact]
    public async Task Stops_when_a_page_brings_nothing_new()
    {
        // If paging doesn't advance, SharePoint returns the first page again; don't loop forever.
        var handler = new FakeHandler(r =>
            r.Url.Contains("itemState=2") ? FakeHandler.Json(Page([])) : FakeHandler.Json(Page(Enumerable.Range(1, 5000))));

        var snapshot = await Service(handler).LoadAsync(Site, null, CancellationToken.None);

        Assert.Equal(5000, snapshot.Items.Count);
        Assert.Equal(2, handler.Requests.Count(r => r.Url.Contains("itemState=1")));
    }

    [Fact]
    public async Task Admins_get_each_stage_asked_for_separately()
    {
        // Asking for both stages at once left second-stage items out on a live tenant.
        var handler = new FakeHandler(r =>
            r.Url.Contains("itemState=2") ? FakeHandler.Json(Page([7, 8])) : FakeHandler.Json(Page([1, 2, 3])));

        var snapshot = await Service(handler).LoadAsync(Site, null, CancellationToken.None);

        Assert.Equal(5, snapshot.Items.Count);
        Assert.Equal(["id-7", "id-8"], snapshot.Items.Where(i => i.Stage == 2).Select(i => i.Id).Order());
        Assert.DoesNotContain(handler.Requests, r => r.Url.Contains("itemState=0"));
    }

    [Fact]
    public async Task A_dropped_connection_retries_the_page_and_keeps_what_was_loaded()
    {
        int secondPageTries = 0;
        var handler = new FakeHandler(r =>
            r.Url.Contains("itemState=2") ? FakeHandler.Json(Page([]))
            : r.Url.Contains("@p=''") ? FakeHandler.Json(Page(Enumerable.Range(1, 5000)))
            : ++secondPageTries < 3 ? throw Dropped()
            : FakeHandler.Json(Page(Enumerable.Range(5001, 3))));

        var snapshot = await Service(handler).LoadAsync(Site, null, CancellationToken.None);

        Assert.Equal(5003, snapshot.Items.Count);
        Assert.Equal(3, secondPageTries);
        Assert.Equal(1, handler.Requests.Count(r => r.Url.Contains("@p=''") && r.Url.Contains("itemState=1"))); // page 1 not refetched
    }

    [Fact]
    public async Task A_connection_that_keeps_dropping_gives_up()
    {
        var handler = new FakeHandler(_ => throw Dropped());

        await Assert.ThrowsAsync<HttpRequestException>(() => Service(handler).LoadAsync(Site, null, CancellationToken.None));
        Assert.Equal(SharePointRecycleBinService.MaxLoadAttempts, handler.Requests.Count);
    }

    [Fact]
    public async Task Cancelling_isnt_retried()
    {
        using var cts = new CancellationTokenSource();
        var handler = new FakeHandler(_ => { cts.Cancel(); throw new TaskCanceledException(); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(handler).LoadAsync(Site, null, cts.Token));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_network_failures_count_as_dropped(bool network)
    {
        Exception ex = network ? Dropped() : new HttpRequestException("Forbidden", null, System.Net.HttpStatusCode.Forbidden);
        Assert.Equal(network, SharePointRecycleBinService.IsDroppedConnection(ex, CancellationToken.None));
    }

    [Fact]
    public async Task Members_are_refused_the_site_collection_bin_and_load_the_web_bin()
    {
        var handler = new FakeHandler(r => r.Url.Contains("/_api/site/")
            ? FakeHandler.SharePointError(HttpStatusCode.Forbidden, "Access denied.", "-2147024891, System.UnauthorizedAccessException")
            : FakeHandler.Json(Page([1])));

        var snapshot = await Service(handler).LoadAsync(Site, null, CancellationToken.None);

        Assert.False(snapshot.IsSiteAdmin);
        Assert.Single(snapshot.Items);
        Assert.Contains("/_api/web/GetRecycleBinItems", handler.Requests.Last().Url);
        Assert.DoesNotContain(handler.Requests, r => r.Url.Contains("/_api/web/") && r.Url.Contains("itemState=2"));
    }

    [Fact]
    public async Task Admins_by_group_ownership_still_get_the_site_collection_bin()
    {
        // currentuser.IsSiteAdmin says false for Microsoft 365 group owners; it isn't asked.
        var handler = new FakeHandler(r =>
            r.Url.Contains("currentuser") ? CurrentUser(false) : FakeHandler.Json(Page([1])));

        var snapshot = await Service(handler).LoadAsync(Site, null, CancellationToken.None);

        Assert.True(snapshot.IsSiteAdmin);
        Assert.DoesNotContain(handler.Requests, r => r.Url.Contains("currentuser"));
        Assert.All(handler.Requests, r => Assert.Contains("/_api/site/", r.Url));
    }

    [Fact]
    public async Task A_refusal_partway_through_is_an_error_not_a_fallback()
    {
        var handler = new FakeHandler(r => r.Url.Contains("@p=''")
            ? FakeHandler.Json(Page(Enumerable.Range(1, 5000)))
            : FakeHandler.SharePointError(HttpStatusCode.Forbidden, "Access denied."));

        await Assert.ThrowsAsync<ServiceException>(() => Service(handler).LoadAsync(Site, null, CancellationToken.None));
    }

    [Fact]
    public async Task Load_errors_carry_the_SharePoint_message()
    {
        var handler = new FakeHandler(r => r.Url.Contains("currentuser")
            ? CurrentUser(true)
            : FakeHandler.SharePointError(HttpStatusCode.BadRequest, "The parameter pagingInfo is wrong."));

        var ex = await Assert.ThrowsAsync<ServiceException>(() => Service(handler).LoadAsync(Site, null, CancellationToken.None));

        Assert.Equal("The parameter pagingInfo is wrong.", ex.Message);
        Assert.Equal(400, ex.Status);
    }

    // ------------------------------------------------------------------ restoring

    private static List<RecycleItem> Batch(params string[] ids) =>
        ids.Select(id => TestData.Item($"{id}.txt", id: id)).ToList();

    private static string[] IdsIn(string? body) =>
        JsonDocument.Parse(body!).RootElement.GetProperty("ids").EnumerateArray().Select(e => e.GetString()!).ToArray();

    [Fact]
    public async Task Restores_a_batch_in_one_call()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));

        var result = await Service(handler).RestoreAsync(Site, Batch("a", "b"), keepBoth: false, CancellationToken.None);

        Assert.Equal(2, result.Restored.Count);
        Assert.Empty(result.Failed);
        var call = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.EndsWith("/_api/web/RecycleBin/RestoreByIds", call.Url);
        Assert.Equal(["a", "b"], IdsIn(call.Body));
        Assert.DoesNotContain("bRenameExistingItems", call.Body);
    }

    [Fact]
    public async Task Admins_restore_through_the_site_collection_bin()
    {
        var handler = new FakeHandler(r =>
            r.Url.Contains("currentuser") ? CurrentUser(true)
            : r.Url.Contains("GetRecycleBinItems") ? FakeHandler.Json(Page([]))
            : new HttpResponseMessage(HttpStatusCode.OK));
        var service = Service(handler);
        await service.LoadAsync(Site, null, CancellationToken.None);

        await service.RestoreAsync(Site, Batch("a"), keepBoth: false, CancellationToken.None);

        Assert.EndsWith("/_api/site/RecycleBin/RestoreByIds", handler.Requests.Last().Url);
    }

    [Fact]
    public async Task Keep_both_sends_the_rename_flag_on_every_call()
    {
        // The batch fails, so the per-item retries must carry the flag too.
        var handler = new FakeHandler(r => IdsIn(r.Body).Length > 1
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : new HttpResponseMessage(HttpStatusCode.OK));

        await Service(handler).RestoreAsync(Site, Batch("a", "b"), keepBoth: true, CancellationToken.None);

        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, r =>
            Assert.True(JsonDocument.Parse(r.Body!).RootElement.GetProperty("bRenameExistingItems").GetBoolean()));
    }

    [Fact]
    public async Task A_failed_batch_is_retried_item_by_item_with_each_outcome_reported()
    {
        // a: restores on retry.  b: name conflict.  c: errors, but the batch call already restored it.
        // d: errors and is still in the bin.
        var handler = new FakeHandler(r =>
        {
            if (r.Method == HttpMethod.Get)
                return r.Url.Contains("('c')") ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK);
            var ids = IdsIn(r.Body);
            if (ids.Length > 1) return FakeHandler.SharePointError(HttpStatusCode.BadRequest, "Batch failed.");
            return ids[0] switch
            {
                "a" => new HttpResponseMessage(HttpStatusCode.OK),
                "b" => FakeHandler.SharePointError(HttpStatusCode.BadRequest, "A file with the name Shared Documents/b.txt already exists."),
                "c" => FakeHandler.SharePointError(HttpStatusCode.BadRequest, "Item does not exist."),
                _ => FakeHandler.SharePointError(HttpStatusCode.Forbidden, "Access denied."),
            };
        });

        var result = await Service(handler).RestoreAsync(Site, Batch("a", "b", "c", "d"), keepBoth: false, CancellationToken.None);

        Assert.Equal(["a", "c"], result.Restored.Select(i => i.Id));
        Assert.Collection(result.Failed,
            f => { Assert.Equal("b", f.Item.Id); Assert.True(f.IsNameConflict); },
            f => { Assert.Equal("d", f.Item.Id); Assert.False(f.IsNameConflict); Assert.Equal("Access denied.", f.Message); });
        // Only items that failed get the "still in the bin?" check.
        Assert.Equal(["b", "c", "d"], handler.Requests.Where(r => r.Method == HttpMethod.Get)
                                                    .Select(r => r.Url.Split("('")[1].TrimEnd(')', '\'')));
    }

    // ------------------------------------------------------------------ errors

    [Theory]
    [InlineData("A file with the name x.docx already exists.", "-1, Microsoft.SharePoint.SPException", true)]
    [InlineData("Something else.", "-2130575257, Microsoft.SharePoint.SPException", true)]
    [InlineData("Access denied.", "-2147024891, System.UnauthorizedAccessException", false)]
    public void Recognises_name_conflicts(string message, string code, bool expected)
    {
        Assert.Equal(expected, SharePointRecycleBinService.IsNameConflict(new ServiceException(message, 400, code)));
    }

    [Fact]
    public async Task Reads_SharePoint_errors()
    {
        var ex = await SharePointRecycleBinService.ErrorFromAsync(
            FakeHandler.SharePointError(HttpStatusCode.BadRequest, "Bad thing.", "-123, Some.Exception"), default);
        Assert.Equal(("Bad thing.", 400, "-123, Some.Exception"), (ex.Message, ex.Status, ex.Code));
    }

    [Fact]
    public async Task Reads_Graph_errors()
    {
        var ex = await SharePointRecycleBinService.ErrorFromAsync(
            FakeHandler.Json("""{"error":{"code":"accessDenied","message":"Access denied."}}""", HttpStatusCode.Forbidden), default);
        Assert.Equal(("Access denied.", "accessDenied"), (ex.Message, ex.Code));
    }

    [Theory]
    [InlineData(401, "Your sign-in wasn't accepted. Your organization may need to approve Recyclr.")]
    [InlineData(403, "You don't have permission to do that on this site.")]
    public async Task Explains_errors_without_a_body(int status, string expected)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("<html>nope</html>") };
        Assert.Equal(expected, (await SharePointRecycleBinService.ErrorFromAsync(response, default)).Message);
    }
}

public class ThrottlingHandlerTests
{
    [Fact]
    public async Task Retries_after_429_and_resends_the_body()
    {
        int calls = 0;
        var fake = new FakeHandler(_ =>
        {
            if (Interlocked.Increment(ref calls) > 1) return new HttpResponseMessage(HttpStatusCode.OK);
            var throttled = new HttpResponseMessage((HttpStatusCode)429);
            throttled.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
            return throttled;
        });
        using var http = new HttpClient(new ThrottlingHandler(fake));

        var response = await http.PostAsync("https://contoso.sharepoint.com/x", new StringContent("{\"ids\":[]}", Encoding.UTF8));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, fake.Requests.Count);
        Assert.All(fake.Requests, r => Assert.Equal("{\"ids\":[]}", r.Body));
    }
}

/// <summary>Progress&lt;T&gt; reports on the thread pool, after the fact; tests need it inline.</summary>
internal sealed class SyncProgress(Action<int> report) : IProgress<int>
{
    public void Report(int value) => report(value);
}
