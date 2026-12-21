using System.IO;
using Recyclr.Models;
using Recyclr.Services;
using Recyclr.ViewModels;

namespace Recyclr.Tests;

/// <summary>
/// The restore flow as the user drives it: select, restore, then conflicts, failures, cancel,
/// a stop on error, and what lands in the history. SharePoint is replaced by <see cref="FakeService"/>.
/// </summary>
public sealed class MainViewModelRestoreTests : IDisposable
{
    private const string SiteUrl = "https://contoso.sharepoint.com/sites/test";
    private readonly string _historyRoot = Path.Combine(Path.GetTempPath(), "recyclr-tests", Guid.NewGuid().ToString("N"));

    // Test items are deleted on Dec 1, 2026; pin "now" so the detector's look-back doesn't depend on the date.
    public MainViewModelRestoreTests() => Format.Clock = () => new DateTime(2026, 12, 1, 12, 0, 0);

    public void Dispose()
    {
        if (Directory.Exists(_historyRoot)) Directory.Delete(_historyRoot, recursive: true);
    }

    private async Task<(MainViewModel Vm, RestoreHistory History)> OpenAsync(FakeService service)
    {
        var history = new RestoreHistory(_historyRoot);
        var vm = new MainViewModel(service, new AppState { ReopenLastSite = true, LastSiteUrl = SiteUrl, LastSiteTitle = "Test" }, history);
        vm.Start();
        await vm.Initialization;
        Assert.Equal(Phase.Ready, vm.Phase);
        return (vm, history);
    }

    private static async Task RestoreAllAsync(MainViewModel vm)
    {
        vm.SelectAllCommand.Execute(null);
        vm.RestoreCommand.Execute(null);
        await WaitForRestoreAsync(vm);
    }

    private static async Task WaitForRestoreAsync(MainViewModel vm)
    {
        await Ui.WaitUntil(() => vm.RestoreDone && !vm.IsRestoring, "restore to finish");
        // The history file is written just after; let it finish before Dispose deletes the folder.
        await vm.HistoryWrite;
    }

    private static async Task<IReadOnlyList<RestoreRun>> RunsAsync(RestoreHistory history, int count)
    {
        // The history is written just after the restore finishes.
        await Ui.WaitUntil(() => history.Load(SiteUrl).Count >= count, $"{count} history runs");
        return history.Load(SiteUrl);
    }

    [Fact]
    public void Restores_everything_selected() => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(250));
        var (vm, history) = await OpenAsync(service);

        await RestoreAllAsync(vm);

        Assert.Equal(new[] { 100, 100, 50 }, service.Calls.Select(c => c.Count));
        Assert.Equal(0, vm.TotalCount);
        Assert.True(vm.RestoreSucceeded);
        var run = (await RunsAsync(history, 1)).Single();
        Assert.Equal((250, 250, "Pat Admin"), (run.Requested, run.Restored, run.RestoredBy));
    });

    [Fact]
    public void Folders_are_restored_before_files_shallowest_first() => Ui.Run(async () =>
    {
        var service = new FakeService(
        [
            TestData.Item("a.txt", "/Shared Documents/Q4/Deep", id: "file"),
            TestData.Item("Deep", "/Shared Documents/Q4", folder: true, id: "deep"),
            TestData.Item("Q4", "/Shared Documents", folder: true, id: "q4"),
        ]);
        var (vm, _) = await OpenAsync(service);

        await RestoreAllAsync(vm);

        Assert.Equal(new[] { "q4", "deep", "file" }, service.Calls.Single().Ids);
    });

    [Fact]
    public void Name_conflicts_wait_for_a_choice_and_keep_both_restores_them() => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(3)) { Conflicts = { "2" } };
        var (vm, history) = await OpenAsync(service);

        await RestoreAllAsync(vm);

        Assert.True(vm.HasPendingConflicts);
        var left = Assert.Single(vm.Items);
        Assert.Equal("2", left.Id);
        Assert.False(left.IsSelected); // conflicts wait for the toast's answer, not a re-restore
        Assert.Contains("same name", vm.RestoreDetail);

        vm.KeepBothCommand.Execute(null);
        await WaitForRestoreAsync(vm);

        Assert.Equal((1, true), (service.Calls[^1].Count, service.Calls[^1].KeepBoth));
        Assert.Empty(vm.Items);
        Assert.False(vm.HasPendingConflicts);
        var runs = await RunsAsync(history, 2);
        Assert.Equal((1, true), (runs[0].Restored, runs[0].KeepBoth));
        Assert.Equal((3, 2, 1), (runs[1].Requested, runs[1].Restored, runs[1].Conflicts));
    });

    [Fact]
    public void Skip_leaves_conflicts_in_the_bin_unselected() => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(3)) { Conflicts = { "2" } };
        var (vm, _) = await OpenAsync(service);
        await RestoreAllAsync(vm);

        vm.SkipConflictsCommand.Execute(null);

        Assert.False(vm.HasPendingConflicts);
        Assert.False(vm.ToastVisible);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Single(service.Calls);
    });

    [Fact]
    public void Other_failures_stay_selected_for_a_retry() => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(3)) { Failures = { ["2"] = "Access denied." } };
        var (vm, history) = await OpenAsync(service);

        await RestoreAllAsync(vm);

        Assert.False(vm.HasPendingConflicts);
        Assert.True(vm.RestoreHadErrors);
        Assert.True(Assert.Single(vm.Items).IsSelected);
        Assert.Contains("Access denied.", vm.RestoreDetail);
        Assert.Equal(1, (await RunsAsync(history, 1))[0].Failed);
    });

    [Fact]
    public void Cancel_stops_after_the_current_batch() => Ui.Run(async () =>
    {
        var gate = new TaskCompletionSource();
        var service = new FakeService(TestData.Items(250)) { BeforeEachCall = () => gate.Task };
        var (vm, history) = await OpenAsync(service);

        vm.SelectAllCommand.Execute(null);
        vm.RestoreCommand.Execute(null);
        await Ui.WaitUntil(() => service.Calls.Count == 1, "first batch to start");
        vm.CancelRestoreCommand.Execute(null);
        Assert.True(vm.IsCancelling);
        gate.SetResult();
        await WaitForRestoreAsync(vm);

        Assert.Single(service.Calls);          // the running batch finished, no new one started
        Assert.Equal(150, vm.TotalCount);
        Assert.Equal(150, vm.SelectedCount);   // carrying on is one click
        Assert.StartsWith("Canceled", vm.RestoreTitle);
        var run = (await RunsAsync(history, 1)).Single();
        Assert.Equal((true, 100, 150), (run.Cancelled, run.Restored, run.NotRestored));
    });

    [Fact]
    public void An_error_stops_the_run_and_keeps_the_rest_selected() => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(250)) { ThrowOnCall = 2 };
        var (vm, history) = await OpenAsync(service);

        await RestoreAllAsync(vm);

        Assert.Equal(150, vm.TotalCount);
        Assert.Equal(150, vm.SelectedCount);
        Assert.Contains("Stopped: Network is down.", vm.RestoreDetail);
        Assert.False(vm.HasPendingConflicts);
        var run = (await RunsAsync(history, 1)).Single();
        Assert.Equal(("Network is down.", 100, 150), (run.StoppedBecause, run.Restored, run.NotRestored));
    });

    [Fact]
    public void Saving_detector_settings_rechecks_for_a_deletion_event() => Ui.Run(async () =>
    {
        // 50 items deleted a second apart: under the default 100, over a threshold of 30.
        var settingsPath = Path.Combine(_historyRoot, "settings.json");
        var settings = new SettingsViewModel(UserSettings.Load(settingsPath), new AppConfig(), new AppConfig());
        var vm = new MainViewModel(new FakeService(TestData.Items(50)),
            new AppState { ReopenLastSite = true, LastSiteUrl = SiteUrl, LastSiteTitle = "Test" }, new RestoreHistory(_historyRoot), settings);
        vm.Start();
        await vm.Initialization;
        Assert.False(vm.HasEvent);

        settings.MinItems = "30";
        settings.SaveCommand.Execute(null);

        Assert.True(vm.HasEvent);
        Assert.Equal(50, vm.EventCount);
    });

    [Fact]
    public void The_setup_screen_doesnt_try_to_sign_in() => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(1));
        var vm = new MainViewModel(service, new AppState(), new RestoreHistory(_historyRoot), setup: true);
        vm.Start();
        await vm.Initialization;
        Assert.True(vm.IsSetup);
        Assert.Equal(0, service.SignIns);
    });

    [Fact]
    public void A_setup_problem_points_to_settings_instead_of_retrying() => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(1))
        {
            SignInError = new Exception("AADSTS700016: Application with identifier 'x' was not found."),
        };
        var vm = new MainViewModel(service, new AppState { ReopenLastSite = true, LastSiteUrl = SiteUrl }, new RestoreHistory(_historyRoot));
        vm.Start();
        await vm.Initialization;

        Assert.Equal("Recyclr isn't set up correctly", vm.StatusTitle);
        Assert.Equal("Check connection settings", vm.StatusActionText);
        var tries = service.SignIns;

        vm.StatusActionCommand.Execute(null);
        Assert.True(vm.IsSettingsPage);
        Assert.Equal(tries, service.SignIns);
    });

    [Fact]
    public void A_dropped_connection_is_explained_in_plain_words() => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(1))
        {
            SignInError = new System.Net.Http.HttpRequestException("Error while copying content to a stream.", new IOException("forcibly closed")),
        };
        var vm = new MainViewModel(service, new AppState { LastSiteUrl = SiteUrl }, new RestoreHistory(_historyRoot));
        vm.Start();
        await vm.Initialization;

        Assert.Contains("connection to SharePoint kept dropping", vm.StatusDetail);
        Assert.Equal("Try again", vm.StatusActionText);
    });

    [Theory]
    [InlineData(nameof(MainViewModel.IsBinPage))]
    [InlineData(nameof(MainViewModel.IsEventsPage))]
    [InlineData(nameof(MainViewModel.IsHistoryPage))]
    [InlineData(nameof(MainViewModel.IsSettingsPage))]
    public void After_signing_out_you_can_sign_back_in_from_any_page(string page) => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(1));
        var (vm, _) = await OpenAsync(service);
        Assert.False(vm.CanSignIn);
        typeof(MainViewModel).GetProperty(page)!.SetValue(vm, true);

        vm.SignOutCommand.Execute(null);
        await Ui.WaitUntil(() => vm.Phase == Phase.SignedOut, "sign-out");
        Assert.True(vm.CanSignIn);
        Assert.True(vm.SignInCommand.CanExecute(null));

        vm.SignInCommand.Execute(null);
        await Ui.WaitUntil(() => vm.Phase == Phase.Ready, "sign-in and load");
        Assert.True(vm.IsSignedIn);
        Assert.False(vm.CanSignIn);
        Assert.True(vm.IsBinPage);
    });

    [Fact]
    public void Other_sign_in_errors_offer_a_retry() => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(1)) { SignInError = new Exception("The operation has timed out.") };
        var vm = new MainViewModel(service, new AppState { ReopenLastSite = true, LastSiteUrl = SiteUrl }, new RestoreHistory(_historyRoot));
        vm.Start();
        await vm.Initialization;

        Assert.Equal("Try again", vm.StatusActionText);
        Assert.Contains("timed out", vm.StatusDetail);
    });

    /// <summary>Two bursts: Priya's 120 items at 9:00, then Jamie's 150 at 10:00, plus a few strays.</summary>
    private static List<RecycleItem> TwoEvents()
    {
        var day = new DateTime(2026, 12, 1);
        var items = new List<RecycleItem>();
        int id = 0;
        for (int i = 0; i < 120; i++)
            items.Add(TestData.Item($"p{i}.docx", "/Shared Documents/HR", TestData.Priya, day.AddHours(9).AddSeconds(i), id: $"{++id}"));
        for (int i = 0; i < 150; i++)
            items.Add(TestData.Item($"j{i}.xlsx", "/Shared Documents/Q4 Close", TestData.Jamie, day.AddHours(10).AddSeconds(i), id: $"{++id}"));
        for (int i = 0; i < 5; i++)
            items.Add(TestData.Item($"s{i}.txt", at: day.AddHours(i), id: $"{++id}"));
        return items;
    }

    [Fact]
    public void The_events_page_lists_every_event_newest_first() => Ui.Run(async () =>
    {
        var (vm, _) = await OpenAsync(new FakeService(TwoEvents()));

        Assert.Equal(2, vm.EventsCount);
        Assert.Equal(["150 items from Q4 Close", "120 items from HR"], vm.DeletionEvents.Select(r => r.Title));
        Assert.Contains("1 more on the Deletion events page", vm.EventSummary);
    });

    [Fact]
    public void Reviewing_an_event_shows_only_its_items_selected_on_the_bin() => Ui.Run(async () =>
    {
        var (vm, _) = await OpenAsync(new FakeService(TwoEvents()));
        vm.IsEventsPage = true;

        vm.ReviewEventRowCommand.Execute(vm.DeletionEvents[1]); // Priya's, not the largest

        Assert.True(vm.IsBinPage);
        Assert.True(vm.EventOnly);
        Assert.Equal(120, vm.FilteredCount);
        Assert.Equal(120, vm.SelectedCount);
        Assert.Contains("Priya Natarajan", vm.EventChipText);
    });

    [Fact]
    public void Restoring_an_event_removes_it_from_the_page() => Ui.Run(async () =>
    {
        var (vm, _) = await OpenAsync(new FakeService(TwoEvents()));
        vm.ReviewEventRowCommand.Execute(vm.DeletionEvents[0]);

        vm.RestoreCommand.Execute(null);
        await WaitForRestoreAsync(vm);

        Assert.Equal(["120 items from HR"], vm.DeletionEvents.Select(r => r.Title));
        Assert.False(vm.EventOnly);
        Assert.Equal(125, vm.TotalCount);
    });

    /// <summary>One item per day from Nov 1 to Dec 1 (the pinned "today"), at 9:00.</summary>
    private static List<RecycleItem> OnePerDay() =>
        Enumerable.Range(0, 31)
            .Select(d => TestData.Item($"d{d}.txt", id: $"{d + 1}", at: new DateTime(2026, 11, 1, 9, 0, 0).AddDays(d)))
            .ToList();

    [Theory]
    [InlineData(DateRange.Any, 31)]
    [InlineData(DateRange.Today, 1)]
    [InlineData(DateRange.Yesterday, 1)]
    [InlineData(DateRange.Last7Days, 7)]
    [InlineData(DateRange.Last30Days, 30)]
    public void Date_presets_filter_by_whole_days(DateRange range, int expected) => Ui.Run(async () =>
    {
        var (vm, _) = await OpenAsync(new FakeService(OnePerDay()));
        vm.OpenDatePickerCommand.Execute(null);
        var option = vm.DateOptions.Single(o => o.Range == range);
        Assert.Equal(expected, option.Count); // the count shown is what the filter gives

        vm.PickDateCommand.Execute(option);

        Assert.Equal(expected, vm.FilteredCount);
        Assert.Equal(range != DateRange.Any, vm.HasDateFilter);
    });

    [Fact]
    public void A_custom_range_includes_both_end_days() => Ui.Run(async () =>
    {
        var (vm, _) = await OpenAsync(new FakeService(OnePerDay()));
        vm.CustomFrom = new DateTime(2026, 11, 10);
        vm.CustomTo = new DateTime(2026, 11, 12);
        vm.ApplyCustomDatesCommand.Execute(null);

        Assert.Equal(3, vm.FilteredCount);
        Assert.Equal("Nov 10 – Nov 12", vm.DateFilterText);
    });

    [Fact]
    public void A_custom_range_can_be_open_ended_but_not_backwards() => Ui.Run(async () =>
    {
        var (vm, _) = await OpenAsync(new FakeService(OnePerDay()));
        Assert.False(vm.CanApplyCustomDates);

        vm.CustomFrom = new DateTime(2026, 11, 29);
        Assert.True(vm.CanApplyCustomDates);
        vm.ApplyCustomDatesCommand.Execute(null);
        Assert.Equal(3, vm.FilteredCount);
        Assert.Equal("Since Nov 29", vm.DateFilterText);

        vm.CustomTo = new DateTime(2026, 11, 20);
        Assert.False(vm.CanApplyCustomDates);
        Assert.NotNull(vm.CustomDatesError);
    });

    [Fact]
    public void The_date_filter_combines_with_others_and_clears_with_them() => Ui.Run(async () =>
    {
        var (vm, _) = await OpenAsync(new FakeService(OnePerDay()));
        vm.OpenDatePickerCommand.Execute(null);
        vm.PickDateCommand.Execute(vm.DateOptions.Single(o => o.Range == DateRange.Last7Days));
        vm.SearchText = "d30";
        Assert.Equal(1, vm.FilteredCount);

        vm.ClearFiltersCommand.Execute(null);

        Assert.Equal(31, vm.FilteredCount);
        Assert.False(vm.HasDateFilter);
        Assert.Equal("Any time", vm.DateFilterText);
    });

    [Fact]
    public void Header_clicks_sort_and_flip_direction() => Ui.Run(async () =>
    {
        var (vm, _) = await OpenAsync(new FakeService(TestData.Items(12)));
        Assert.Equal((SortColumn.Deleted, true), (vm.SortBy, vm.SortDescending));
        Assert.Equal("File 12.txt", vm.View.Cast<RecycleItem>().First().Name);

        vm.SortCommand.Execute("Name");
        Assert.Equal((SortColumn.Name, false), (vm.SortBy, vm.SortDescending));
        Assert.Equal(["File 1.txt", "File 2.txt"], vm.View.Cast<RecycleItem>().Take(2).Select(i => i.Name));

        vm.SortCommand.Execute("Name");
        Assert.True(vm.SortDescending);
        Assert.Equal("File 12.txt", vm.View.Cast<RecycleItem>().First().Name);
    });

    [Fact]
    public void The_sort_survives_a_refresh_and_export_follows_it() => Ui.Run(async () =>
    {
        var (vm, _) = await OpenAsync(new FakeService(TestData.Items(3)));
        vm.SortCommand.Execute("Name");
        vm.RefreshCommand.Execute(null);
        await Ui.WaitUntil(() => vm.Phase == Phase.Ready && vm.TotalCount == 3, "reload");

        Assert.Equal(SortColumn.Name, vm.SortBy);
        Assert.Equal(["File 1.txt", "File 2.txt", "File 3.txt"], vm.View.Cast<RecycleItem>().Select(i => i.Name));

        var path = Path.Combine(_historyRoot, "export.csv");
        Directory.CreateDirectory(_historyRoot);
        vm.PickExportPath = _ => path;
        vm.ExportCommand.Execute(null);
        await Ui.WaitUntil(() => File.Exists(path) && new FileInfo(path).Length > 0, "export");
        var names = File.ReadAllLines(path).Skip(1).Select(l => l.Split(',')[0].Trim('"')).ToArray();
        Assert.Equal(["File 1.txt", "File 2.txt", "File 3.txt"], names);
    });

    // ------------------------------------------------------------------ site chooser

    private static AppState WithRecent(params string[] urls)
    {
        var state = new AppState();
        foreach (var url in urls.Reverse()) state.Remember(new SiteInfo(url, url.Split('/')[^1]), new DateTime(2026, 12, 1));
        return state;
    }

    [Fact]
    public void Start_shows_the_site_chooser_and_loads_nothing() => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(3));
        var vm = new MainViewModel(service, WithRecent(SiteUrl), new RestoreHistory(_historyRoot));
        vm.Start();
        await vm.Initialization;

        Assert.True(vm.IsSiteChooserVisible);
        Assert.Equal(0, service.Loads);
        Assert.Equal([SiteUrl], vm.RecentSites.Select(r => r.Url));
        Assert.Equal("Choose a site", vm.PageTitle);
    });

    [Fact]
    public void Opening_a_site_moves_it_to_the_top_and_records_its_size() => Ui.Run(async () =>
    {
        const string other = "https://contoso.sharepoint.com/sites/other";
        var state = WithRecent(other, SiteUrl);
        var vm = new MainViewModel(new FakeService(TestData.Items(3)), state, new RestoreHistory(_historyRoot));
        vm.Start();
        await vm.Initialization;

        await vm.OpenSiteAsync(new SiteInfo(SiteUrl, "Test"));

        Assert.False(vm.IsSiteChooserVisible);
        Assert.Equal([SiteUrl, other], vm.RecentSites.Select(r => r.Url));
        Assert.Equal(3, state.RecentSites[0].ItemCount);
        Assert.StartsWith("3 items  ·  Today", vm.RecentSites[0].DetailText);
        Assert.Equal(SiteUrl, state.LastSiteUrl);
    });

    [Fact]
    public void Recent_sites_are_capped_and_can_be_removed()
    {
        var state = new AppState();
        for (int i = 0; i < 10; i++) state.Remember(new SiteInfo($"https://c/sites/s{i}", $"s{i}"), DateTime.Now);
        Assert.Equal(AppState.MaxRecentSites, state.RecentSites.Count);
        Assert.Equal("https://c/sites/s9", state.RecentSites[0].Url);

        state.Forget("https://c/sites/s9");
        Assert.Equal("https://c/sites/s8", state.LastSiteUrl);
        Assert.DoesNotContain(state.RecentSites, r => r.Url.EndsWith("s9"));
    }

    [Fact]
    public void Followed_sites_already_in_recent_arent_listed_twice() => Ui.Run(async () =>
    {
        var vm = new MainViewModel(new FakeService(TestData.Items(1)), WithRecent(SiteUrl), new RestoreHistory(_historyRoot));
        vm.Start();
        await vm.Initialization;
        await Ui.WaitUntil(() => !vm.IsSearchingSites, "followed sites");

        Assert.DoesNotContain(vm.SiteResults, s => s.Url == SiteUrl);
        Assert.Contains(vm.SiteResults, s => s.Url != SiteUrl);
        Assert.True(vm.ShowRecentSitesInList);

        vm.SiteQuery = "test";
        Assert.False(vm.ShowRecentSitesInList); // a search replaces the recent list
    });

    [Fact]
    public void Followed_sites_are_fetched_once_and_reopening_the_picker_is_instant() => Ui.Run(async () =>
    {
        var service = new FakeService(TestData.Items(1));
        var vm = new MainViewModel(service, WithRecent(SiteUrl), new RestoreHistory(_historyRoot));
        vm.Start();
        await vm.Initialization;
        await Ui.WaitUntil(() => !vm.IsSearchingSites, "followed sites");
        await vm.OpenSiteAsync(new SiteInfo(SiteUrl, "Test"));

        vm.OpenSitePickerCommand.Execute(null);

        Assert.False(vm.IsSearchingSites);  // straight from the cache: no "Searching…"
        Assert.Equal(["HR"], vm.SiteResults.Select(r => r.Title));
        Assert.Equal(1, service.SiteSearches);
    });

    [Fact]
    public void With_nothing_followed_the_followed_section_is_hidden() => Ui.Run(async () =>
    {
        var vm = new MainViewModel(new FakeService(TestData.Items(1)) { FollowsNothing = true }, WithRecent(SiteUrl),
                                   new RestoreHistory(_historyRoot));
        vm.Start();
        await vm.Initialization;
        await Ui.WaitUntil(() => !vm.IsSearchingSites, "followed sites");

        Assert.False(vm.HasSiteResults);
        Assert.False(vm.HasSiteSearchMessage);
        Assert.False(vm.ShowSiteChooserEmpty); // there's a recent site to show
    });

    [Fact]
    public void A_first_run_explains_how_to_find_a_site() => Ui.Run(async () =>
    {
        var vm = new MainViewModel(new FakeService(TestData.Items(1)) { FollowsNothing = true }, new AppState(),
                                   new RestoreHistory(_historyRoot));
        vm.Start();
        await vm.Initialization;
        await Ui.WaitUntil(() => !vm.IsSearchingSites, "followed sites");

        Assert.True(vm.ShowSiteChooserEmpty);
        vm.SiteQuery = "fin";
        Assert.False(vm.ShowSiteChooserEmpty);
        Assert.True(vm.HasSiteResults); // the section shows, for results or "no match"
    });

    [Fact]
    public void Reopen_last_site_skips_the_chooser() => Ui.Run(async () =>
    {
        var state = WithRecent(SiteUrl);
        state.ReopenLastSite = true;
        var service = new FakeService(TestData.Items(2));
        var vm = new MainViewModel(service, state, new RestoreHistory(_historyRoot));
        vm.Start();
        await vm.Initialization;

        Assert.False(vm.IsSiteChooserVisible);
        Assert.Equal(1, service.Loads);
        Assert.Equal(2, vm.TotalCount);
    });

    [Fact]
    public void Nav_switches_one_page_at_a_time() => Ui.Run(async () =>
    {
        var (vm, _) = await OpenAsync(new FakeService(TestData.Items(1)));

        vm.IsSettingsPage = true;
        Assert.Equal((false, false, true, "Settings"), (vm.IsBinPage, vm.IsHistoryPage, vm.IsSettingsPage, vm.PageTitle));

        vm.IsHistoryPage = true;
        Assert.Equal((false, true, false), (vm.IsBinPage, vm.IsHistoryPage, vm.IsSettingsPage));

        vm.IsHistoryPage = false; // a radio button unchecking itself doesn't leave the page
        Assert.True(vm.IsHistoryPage);
    });

    [Fact]
    public void The_person_filter_limits_what_gets_restored() => Ui.Run(async () =>
    {
        var items = TestData.Items(4);
        var service = new FakeService(
        [
            .. items.Take(3),
            TestData.Item("theirs.txt", by: TestData.Priya, id: "p"),
        ]);
        var (vm, _) = await OpenAsync(service);

        vm.OpenPersonPickerCommand.Execute(null);
        var priya = vm.PersonResults.Single(p => p.Person == TestData.Priya);
        Assert.Equal(1, priya.Count);
        vm.PickPersonCommand.Execute(priya);
        Assert.Equal(1, vm.FilteredCount);

        await RestoreAllAsync(vm);

        Assert.Equal(new[] { "p" }, service.Calls.Single().Ids);
    });
}

/// <summary>A recycle bin in memory. Restores succeed unless told otherwise.</summary>
internal sealed class FakeService(List<RecycleItem> bin) : IRecycleBinService
{
    public sealed record Call(int Count, bool KeepBoth, string[] Ids);

    public List<Call> Calls { get; } = [];
    /// <summary>Ids that hit a name conflict unless restored with keep both.</summary>
    public HashSet<string> Conflicts { get; } = [];
    public Dictionary<string, string> Failures { get; } = [];
    /// <summary>1-based call number that throws, as a dropped connection would.</summary>
    public int? ThrowOnCall { get; init; }
    public Func<Task>? BeforeEachCall { get; init; }

    public bool IsDemo => false;

    public Exception? SignInError { get; init; }
    public int SignIns { get; private set; }

    public Task<AccountInfo?> SignInAsync(bool interactive, CancellationToken ct)
    {
        SignIns++;
        return SignInError is { } error ? Task.FromException<AccountInfo?>(error)
            : Task.FromResult<AccountInfo?>(new AccountInfo("Pat Admin", "pat@contoso.com"));
    }

    public Task SignOutAsync() => Task.CompletedTask;

    public bool FollowsNothing { get; init; }
    public int SiteSearches { get; private set; }

    /// <summary>Two followed sites (the test site and one other), unless <see cref="FollowsNothing"/>.</summary>
    public Task<IReadOnlyList<SiteInfo>> FindSitesAsync(string query, CancellationToken ct)
    {
        SiteSearches++;
        return Task.FromResult<IReadOnlyList<SiteInfo>>(FollowsNothing
            ? []
            : [new("https://contoso.sharepoint.com/sites/test", "Test"), new("https://contoso.sharepoint.com/sites/hr", "HR")]);
    }

    public Task<SiteInfo> ResolveSiteAsync(string url, CancellationToken ct) => Task.FromResult(new SiteInfo(url, "Test"));

    public int Loads { get; private set; }

    public Task<RecycleBinSnapshot> LoadAsync(SiteInfo site, IProgress<int>? progress, CancellationToken ct) =>
        LoadCounted();

    private Task<RecycleBinSnapshot> LoadCounted()
    {
        Loads++;
        return LoadCore();
    }

    private Task<RecycleBinSnapshot> LoadCore() =>
        Task.FromResult(new RecycleBinSnapshot(bin.ToList(), IsSiteAdmin: true));

    public async Task<RestoreResult> RestoreAsync(SiteInfo site, IReadOnlyList<RecycleItem> batch, bool keepBoth, CancellationToken ct)
    {
        Calls.Add(new Call(batch.Count, keepBoth, batch.Select(i => i.Id).ToArray()));
        if (BeforeEachCall is not null) await BeforeEachCall();
        else await Task.Yield();
        if (Calls.Count == ThrowOnCall) throw new ServiceException("Network is down.");

        var failed = new List<RestoreFailure>();
        foreach (var i in batch)
        {
            if (!keepBoth && Conflicts.Contains(i.Id)) failed.Add(new RestoreFailure(i, $"{i.Name} already exists.", IsNameConflict: true));
            else if (Failures.TryGetValue(i.Id, out var message)) failed.Add(new RestoreFailure(i, message));
        }
        var failedItems = failed.Select(f => f.Item).ToHashSet();
        return new RestoreResult(batch.Where(i => !failedItems.Contains(i)).ToList(), failed);
    }
}
