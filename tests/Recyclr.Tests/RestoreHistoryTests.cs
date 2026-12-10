using System.IO;
using Recyclr.Services;

namespace Recyclr.Tests;

public sealed class RestoreHistoryTests : IDisposable
{
    private const string Site = "https://contoso.sharepoint.com/sites/finance";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "recyclr-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static RestoreRun Run(DateTime started, int requested = 2, string site = Site) => new()
    {
        SiteUrl = site, SiteTitle = "Finance", RestoredBy = "Pat", Started = started,
        Finished = started.AddSeconds(5), Requested = requested, Restored = requested,
    };

    private static RestoreRunItem RunItem(string id, RestoreOutcome outcome, string? error = null) =>
        new(id, $"{id}.txt", "/Shared Documents", "Jamie", "jamie@contoso.com", new DateTime(2026, 12, 1), outcome, error);

    [Fact]
    public void An_unknown_site_has_no_history()
    {
        Assert.Empty(new RestoreHistory(_root).Load(Site));
    }

    [Fact]
    public async Task Lists_runs_newest_first()
    {
        var history = new RestoreHistory(_root);
        await history.SaveAsync(Run(new DateTime(2026, 12, 1)), []);
        await history.SaveAsync(Run(new DateTime(2026, 12, 2)), []);

        Assert.Equal(new[] { new DateTime(2026, 12, 2), new DateTime(2026, 12, 1) },
                     history.Load(Site).Select(r => r.Started));
    }

    [Fact]
    public async Task Keeps_each_items_outcome()
    {
        var history = new RestoreHistory(_root);
        var run = Run(new DateTime(2026, 12, 1), requested: 3);
        await history.SaveAsync(run, [
            RunItem("a", RestoreOutcome.Restored),
            RunItem("b", RestoreOutcome.NameConflict, "already exists"),
            RunItem("c", RestoreOutcome.NotRestored, "Cancelled"),
        ]);

        var items = await history.LoadItemsAsync(history.Load(Site).Single());

        Assert.Equal(new[] { RestoreOutcome.Restored, RestoreOutcome.NameConflict, RestoreOutcome.NotRestored },
                     items.Select(i => i.Outcome));
        Assert.Equal("already exists", items[1].Error);
    }

    [Fact]
    public async Task Sites_are_kept_apart_but_url_case_and_trailing_slash_dont_matter()
    {
        var history = new RestoreHistory(_root);
        await history.SaveAsync(Run(new DateTime(2026, 12, 1)), []);

        Assert.Single(history.Load(Site.ToUpperInvariant() + "/"));
        Assert.Empty(history.Load("https://contoso.sharepoint.com/sites/legal"));
    }

    [Fact]
    public async Task A_damaged_line_doesnt_lose_the_rest()
    {
        var history = new RestoreHistory(_root);
        await history.SaveAsync(Run(new DateTime(2026, 12, 1)), []);
        var index = Directory.GetFiles(_root, "index.jsonl", SearchOption.AllDirectories).Single();
        await File.AppendAllTextAsync(index, "{not json\n");
        await history.SaveAsync(Run(new DateTime(2026, 12, 2)), []);

        Assert.Equal(2, history.Load(Site).Count);
    }

    [Theory]
    [InlineData(false, false, 2, "Restored")]
    [InlineData(true, false, 2, "Restored, kept both")]
    [InlineData(false, false, 1, "Partly restored")]
    [InlineData(false, true, 1, "Cancelled")]
    public void Describes_the_result(bool keepBoth, bool cancelled, int restored, string expected)
    {
        var run = new RestoreRun { Requested = 2, Restored = restored, KeepBoth = keepBoth, Cancelled = cancelled };
        Assert.Equal(expected, run.ResultText);
    }
}
