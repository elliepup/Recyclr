using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Recyclr.Infrastructure;
using Recyclr.Models;
using Recyclr.Services;

namespace Recyclr.ViewModels;

public enum Phase { Starting, SignedOut, NoSite, Loading, Error, Ready }

/// <summary>A row in the person filter. <see cref="Person"/> is null for "Anyone".</summary>
public sealed record PersonOption(Person? Person, string Label, int Count, bool IsCurrent)
{
    public bool IsAnyone => Person is null;
    public string CountText => Count.ToString("N0");
}

/// <summary>A row in the recent-sites list.</summary>
public sealed class RecentSiteRow(RecentSite recent)
{
    public RecentSite Recent { get; } = recent;
    public SiteInfo Site => new(Recent.Url, Recent.Title);
    public string Title => Recent.Title;
    public string Url => Recent.Url;
    /// <summary>The URL without "https://", which every site shares.</summary>
    public string ShortUrl => Recent.Url.Replace("https://", "", StringComparison.OrdinalIgnoreCase);
    public string Initial => Site.Initial;

    /// <summary>"11,993 items · Today, 1:25 PM": how big the bin was, so a slow one is no surprise.</summary>
    public string DetailText
    {
        get
        {
            var when = Recent.LastOpened == default ? null : Opened(Recent.LastOpened);
            var count = Recent.ItemCount is { } n ? Format.Count(n, "item") : null;
            return string.Join("  ·  ", new[] { count, when }.Where(s => s is not null));
        }
    }

    private static string Opened(DateTime t) => (DateTime.Now.Date - t.Date).Days switch
    {
        0 => $"Today, {t:h:mm tt}",
        1 => $"Yesterday, {t:h:mm tt}",
        < 7 => $"{t:dddd}",
        _ => $"{t:MMM d}",
    };
}

/// <summary>A preset in the date filter, with how many items it would show.</summary>
public sealed record DateOption(DateRange Range, string Label, int Count, bool IsCurrent)
{
    public string CountText => Count.ToString("N0");
}

public enum DateRange { Any, Today, Yesterday, Last7Days, Last30Days, Custom }

public sealed class MainViewModel : ObservableObject
{
    private const int BatchSize = 100;

    private readonly IRecycleBinService _service;
    private readonly AppState _state;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _siteSearchTimer;

    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _siteSearchCts;

    private bool _bulkUpdate;
    private int _selectedCount;
    private long _selectedBytes;

    /// <param name="setup">Show the first-run setup screen instead of signing in.</param>
    public MainViewModel(IRecycleBinService service, AppState state, RestoreHistory? history = null,
                         SettingsViewModel? settings = null, bool setup = false)
    {
        IsSetup = setup;
        _service = service;
        _state = state;
        _history = history ?? new RestoreHistory(service.IsDemo);
        Settings = settings ?? new SettingsViewModel(new UserSettings(), new AppConfig(), new AppConfig());
        _detector = Settings.Detector;
        Settings.CanReconnect = () => !IsRestoring;
        Settings.DetectorChanged += options => { _detector = options; DetectEvent(); };

        _items = [];
        _view = CreateView(_items);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastVisible = false; };
        _siteSearchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _siteSearchTimer.Tick += (_, _) => { _siteSearchTimer.Stop(); _ = SearchSitesAsync(); };

        ReviewEventCommand = new RelayCommand(() => ReviewEvent(null), () => HasEvent);
        ReviewEventRowCommand = new RelayCommand<DeletionEventRow>(r => ReviewEvent(r?.Event), _ => !IsRestoring);
        ExportEventCommand = new RelayCommand<DeletionEventRow>(r => _ = ExportEventAsync(r?.Event));
        ShowSettingsCommand = new RelayCommand(() => IsSettingsPage = true);
        DismissEventCommand = new RelayCommand(() => { _eventDismissed = true; RaiseEventChanged(); });
        ClearEventFilterCommand = new RelayCommand(() => { EventOnly = false; ApplyFilter(); });
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        ClearSelectionCommand = new RelayCommand(() => SetSelection(Items, false));
        SelectAllCommand = new RelayCommand(() => AllMatchingSelected = true, () => Phase == Phase.Ready);
        RestoreCommand = new RelayCommand(() => _ = RestoreAsync(), () => HasSelection && !IsRestoring);
        CloseToastCommand = new RelayCommand(SkipConflicts);
        KeepBothCommand = new RelayCommand(() => _ = RestoreAsync(_pendingConflicts, keepBoth: true), () => HasPendingConflicts && !IsRestoring);
        SkipConflictsCommand = new RelayCommand(SkipConflicts, () => HasPendingConflicts);
        CancelRestoreCommand = new RelayCommand(CancelRestore, () => IsRestoring && !_cancelRequested);
        OpenPersonPickerCommand = new RelayCommand(OpenPersonPicker, () => Phase == Phase.Ready);
        PickPersonCommand = new RelayCommand<PersonOption>(PickPerson);
        SubmitPersonQueryCommand = new RelayCommand(() => { if (PersonResults.FirstOrDefault() is { } p) PickPerson(p); });
        OpenDatePickerCommand = new RelayCommand(OpenDatePicker, () => Phase == Phase.Ready);
        PickDateCommand = new RelayCommand<DateOption>(o => { IsDatePickerOpen = false; SetDateFilter(o?.Range ?? DateRange.Any); ApplyFilter(); });
        ApplyCustomDatesCommand = new RelayCommand(() => { IsDatePickerOpen = false; SetDateFilter(DateRange.Custom); ApplyFilter(); },
                                                   () => CanApplyCustomDates);
        ExportRunCommand = new RelayCommand<RestoreRun>(r => _ = ExportRunAsync(r));
        ExportCommand = new RelayCommand(() => _ = ExportAsync(), () => Phase == Phase.Ready && FilteredCount > 0 && !IsRestoring);
        RefreshCommand = new RelayCommand(() => _ = LoadAsync(), () => CurrentSite is not null && !IsRestoring && Phase != Phase.Loading);
        StatusActionCommand = new RelayCommand(StatusAction);
        SignInCommand = new RelayCommand(SignIn, () => CanSignIn);
        SignOutCommand = new RelayCommand(() => _ = SignOutAsync(), () => IsSignedIn && !IsRestoring);
        OpenSitePickerCommand = new RelayCommand(OpenSitePicker, () => IsSignedIn && !IsRestoring);
        PickSiteCommand = new RelayCommand<SiteInfo>(s => _ = PickSiteAsync(s));
        OpenRecentSiteCommand = new RelayCommand<RecentSiteRow>(r => _ = PickSiteAsync(r.Site), _ => !IsRestoring);
        ForgetRecentSiteCommand = new RelayCommand<RecentSiteRow>(r =>
        {
            _state.Forget(r.Url);
            _state.Save();
            RebuildRecentSites();
            if (_siteQuery.Trim().Length == 0 && _followedSites is { } followed) ShowSiteResults(WithoutRecent(followed));
        });
        SubmitSiteQueryCommand = new RelayCommand(() => { if (SiteResults.FirstOrDefault() is { } s) _ = PickSiteAsync(s); });
    }

    /// <summary>Completes once the first load finishes (or stops for sign-in). Used by the debug snapshot.</summary>
    public Task Initialization { get; private set; } = Task.CompletedTask;

    public void Start()
    {
        if (!IsSetup) Initialization = InitializeAsync();
    }

    /// <summary>No connection is configured: the setup screen covers the window.</summary>
    public bool IsSetup { get; }

    /// <summary>On sample data (by choice or RECYCLR_DEMO): a banner says so.</summary>
    public bool IsSampleData => IsDemo && !IsSetup;

    // ---------------------------------------------------------------- commands

    public RelayCommand ReviewEventCommand { get; }
    public RelayCommand<DeletionEventRow> ReviewEventRowCommand { get; }
    public RelayCommand<DeletionEventRow> ExportEventCommand { get; }
    public RelayCommand ShowSettingsCommand { get; }
    public RelayCommand DismissEventCommand { get; }
    public RelayCommand ClearEventFilterCommand { get; }
    public RelayCommand ClearFiltersCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand RestoreCommand { get; }
    public RelayCommand CloseToastCommand { get; }
    public RelayCommand KeepBothCommand { get; }
    public RelayCommand SkipConflictsCommand { get; }
    public RelayCommand CancelRestoreCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand<RestoreRun> ExportRunCommand { get; }
    public RelayCommand OpenPersonPickerCommand { get; }
    public RelayCommand<PersonOption> PickPersonCommand { get; }
    public RelayCommand SubmitPersonQueryCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand StatusActionCommand { get; }
    public RelayCommand SignInCommand { get; }
    public RelayCommand SignOutCommand { get; }
    public RelayCommand OpenSitePickerCommand { get; }
    public RelayCommand<RecentSiteRow> OpenRecentSiteCommand { get; }
    public RelayCommand<RecentSiteRow> ForgetRecentSiteCommand { get; }
    public RelayCommand<SiteInfo> PickSiteCommand { get; }
    public RelayCommand SubmitSiteQueryCommand { get; }

    // ---------------------------------------------------------------- phase / status panel

    private Phase _phase = Phase.Starting;
    public Phase Phase
    {
        get => _phase;
        private set
        {
            if (!Set(ref _phase, value)) return;
            OnPropertyChanged(nameof(ShowStatus));
            OnPropertyChanged(nameof(CanSignIn));
            OnPropertyChanged(nameof(IsSiteChooserVisible));
            OnPropertyChanged(nameof(PageTitle));
            OnPropertyChanged(nameof(IsLoading));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(ShowList));
            OnPropertyChanged(nameof(ShowEventCard));
            OnPropertyChanged(nameof(ResultSummary));
            OnPropertyChanged(nameof(AccessNote));
            OnPropertyChanged(nameof(HasAccessNote));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool ShowStatus => Phase != Phase.Ready;
    public bool ShowList => Phase == Phase.Ready;
    public bool IsLoading => Phase is Phase.Loading or Phase.Starting;

    private string _statusTitle = "";
    public string StatusTitle { get => _statusTitle; private set => Set(ref _statusTitle, value); }

    private string _statusDetail = "";
    public string StatusDetail { get => _statusDetail; private set => Set(ref _statusDetail, value); }

    private string? _statusActionText;
    public string? StatusActionText
    {
        get => _statusActionText;
        private set { if (Set(ref _statusActionText, value)) OnPropertyChanged(nameof(HasStatusAction)); }
    }
    public bool HasStatusAction => _statusActionText is not null;

    // True when the status panel's button should open Settings (a setup problem) rather than retry.
    private bool _statusOpensSettings;

    private void SetStatus(Phase phase, string title, string detail, string? action = null)
    {
        _statusOpensSettings = false;
        StatusTitle = title;
        StatusDetail = detail;
        StatusActionText = action;
        Phase = phase;
    }

    /// <summary>A setup problem gets an explanation and a way to Settings; anything else a retry.</summary>
    private void ShowError(string title, Exception ex)
    {
        Log.Error(title, ex);
        if (SetupErrors.Explain(ex) is { } explanation)
        {
            SetStatus(Phase.Error, "Recyclr isn't set up correctly", explanation, "Check connection settings");
            _statusOpensSettings = true;
        }
        else if (SharePointRecycleBinService.IsDroppedConnection(ex, CancellationToken.None))
            SetStatus(Phase.Error, title,
                $"The connection to SharePoint kept dropping (tried {SharePointRecycleBinService.MaxLoadAttempts} times). " +
                "This happens now and then, more often when the site is busy. Try again in a minute.", "Try again");
        else SetStatus(Phase.Error, title, ex.Message, "Try again");
    }

    private void StatusAction()
    {
        if (_statusOpensSettings)
        {
            IsSettingsPage = true;
            return;
        }
        switch (Phase)
        {
            case Phase.SignedOut:
            case Phase.Error when !IsSignedIn:
                _ = SignInAsync();
                break;
            case Phase.NoSite:
                OpenSitePicker();
                break;
            case Phase.Error:
                _ = LoadAsync();
                break;
        }
    }

    // ---------------------------------------------------------------- session

    public bool IsDemo => _service.IsDemo;

    private AccountInfo? _account;
    public AccountInfo? Account
    {
        get => _account;
        private set
        {
            if (!Set(ref _account, value)) return;
            OnPropertyChanged(nameof(IsSignedIn));
            OnPropertyChanged(nameof(CanSignIn));
            OnPropertyChanged(nameof(IsSiteChooserVisible));
            OnPropertyChanged(nameof(AccountName));
            OnPropertyChanged(nameof(AccountInitials));
            OnPropertyChanged(nameof(AccountDetail));
        }
    }

    public bool IsSignedIn => _account is not null;
    /// <summary>Signed out and no sign-in under way: the sidebar offers "Sign in" on every page.</summary>
    public bool CanSignIn => !IsSignedIn && Phase != Phase.Starting;
    public string AccountName => _account?.Name ?? "Not signed in";
    public string AccountInitials => _account is null ? "?" : People.Initials(_account.Name);

    public string AccountDetail =>
        _account is null ? "Sign in to continue"
        : IsDemo ? "Sample data"
        : _isSiteAdmin is null ? _account.Username
        : _isSiteAdmin == true ? "Signed in · Site collection admin" : "Signed in · Member";

    private bool? _isSiteAdmin;

    public string? AccessNote =>
        _isSiteAdmin == false && Phase == Phase.Ready
            ? "Showing this site's recycle bin as your permissions allow. Second-stage items and subsites need a site collection admin."
            : null;
    public bool HasAccessNote => AccessNote is not null;

    private async Task InitializeAsync()
    {
        SetStatus(Phase.Starting, "Signing in…", "");
        if (_state.SignedOut && !IsDemo)
        {
            ShowSignedOut();
            return;
        }
        try
        {
            Account = await _service.SignInAsync(interactive: false, CancellationToken.None);
            if (Account is not null) Log.Info("Signed in (cached account)");
        }
        catch (Exception ex)
        {
            ShowError("Couldn't sign in", ex);
            return;
        }
        if (Account is null) { ShowSignedOut(); return; }
        await AfterSignInAsync();
    }

    /// <summary>Sign in from the sidebar. Progress, errors and the site chooser are on the bin page, so go there.</summary>
    private void SignIn()
    {
        IsBinPage = true;
        _ = SignInAsync();
    }

    private async Task SignInAsync()
    {
        try
        {
            SetStatus(Phase.Starting, "Signing in…", "Finish signing in in the window that opened.");
            Account = await _service.SignInAsync(interactive: true, CancellationToken.None);
            if (Account is not null) Log.Info("Signed in");
        }
        catch (Exception ex)
        {
            ShowError("Couldn't sign in", ex);
            return;
        }
        if (Account is null) { ShowSignedOut(); return; }
        _state.SignedOut = false;
        _state.Save();
        await AfterSignInAsync();
    }

    private async Task AfterSignInAsync()
    {
        RebuildRecentSites();
        // A large bin can take a minute to load, so start on the site chooser rather than
        // loading whatever was open last, unless the user asked for that.
        if (_state.ReopenLastSite && _state.LastSiteUrl is { } url)
        {
            CurrentSite = new SiteInfo(url, _state.LastSiteTitle ?? url);
            await LoadAsync();
        }
        else ShowSiteChooser();
    }

    // ---------------------------------------------------------------- site chooser

    /// <summary>The start screen: recent sites, and the sites you follow or search for.</summary>
    public bool IsSiteChooserVisible => IsSignedIn && Phase == Phase.NoSite;

    private void ShowSiteChooser()
    {
        SetStatus(Phase.NoSite, "Choose a site", "Pick the SharePoint site whose recycle bin you want to work with.", "Choose a site");
        _siteQuery = "";
        OnPropertyChanged(nameof(SiteQuery));
        _ = SearchSitesAsync();
    }

    public ObservableCollection<RecentSiteRow> RecentSites { get; } = [];
    public bool HasRecentSites => RecentSites.Count > 0;
    /// <summary>Recent sites head the list until a search is typed.</summary>
    public bool ShowRecentSitesInList => HasRecentSites && _siteQuery.Trim().Length == 0;
    public string SiteListHeading => _siteQuery.Trim().Length == 0 ? "Sites you follow" : "Search results";

    private void RebuildRecentSites()
    {
        RecentSites.Clear();
        foreach (var r in _state.RecentSites) RecentSites.Add(new RecentSiteRow(r));
        OnPropertyChanged(nameof(HasRecentSites));
        OnPropertyChanged(nameof(ShowRecentSitesInList));
        OnPropertyChanged(nameof(ShowSiteChooserEmpty));
    }

    public bool ReopenLastSite
    {
        get => _state.ReopenLastSite;
        set
        {
            if (_state.ReopenLastSite == value) return;
            _state.ReopenLastSite = value;
            _state.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Opens a site and waits for its bin to load. For the debug snapshot and tests.</summary>
    internal Task OpenSiteAsync(SiteInfo site) => PickSiteAsync(site);

    private async Task SignOutAsync()
    {
        _loadCts?.Cancel();
        await _service.SignOutAsync();
        _state.SignedOut = true;
        _state.Save();
        Account = null;
        _isSiteAdmin = null;
        CurrentSite = null;
        ReplaceItems([]);
        ShowSignedOut();
    }

    private void ShowSignedOut() =>
        SetStatus(Phase.SignedOut, "Sign in to Microsoft 365",
            "Recyclr works as you: it can see and restore only what your account can in SharePoint.", "Sign in");

    // ---------------------------------------------------------------- site picker

    private SiteInfo? _currentSite;
    public SiteInfo? CurrentSite
    {
        get => _currentSite;
        private set
        {
            if (!Set(ref _currentSite, value)) return;
            OnPropertyChanged(nameof(SiteTitle));
            OnPropertyChanged(nameof(SiteHost));
            OnPropertyChanged(nameof(SiteInitial));
            if (IsHistoryPage) ReloadHistory();
        }
    }

    public string SiteTitle => _currentSite?.Title ?? "No site";
    public string SiteHost => _currentSite?.Host ?? "Choose a site";
    public string SiteInitial => _currentSite?.Initial ?? "?";

    private bool _isSitePickerOpen;
    public bool IsSitePickerOpen { get => _isSitePickerOpen; set => Set(ref _isSitePickerOpen, value); }

    private string _siteQuery = "";
    public string SiteQuery
    {
        get => _siteQuery;
        set
        {
            if (!Set(ref _siteQuery, value)) return;
            OnPropertyChanged(nameof(ShowRecentSitesInList));
            OnPropertyChanged(nameof(SiteListHeading));
            OnPropertyChanged(nameof(HasSiteResults));
            OnPropertyChanged(nameof(ShowSiteChooserEmpty));
            _siteSearchTimer.Stop();
            _siteSearchTimer.Start();
        }
    }

    public ObservableCollection<SiteInfo> SiteResults { get; } = [];

    private bool _isSearchingSites;
    public bool IsSearchingSites
    {
        get => _isSearchingSites;
        private set
        {
            if (!Set(ref _isSearchingSites, value)) return;
            OnPropertyChanged(nameof(ShowSearchingText));
            OnPropertyChanged(nameof(ShowSiteChooserEmpty));
        }
    }

    private string? _siteSearchMessage;
    public string? SiteSearchMessage
    {
        get => _siteSearchMessage;
        private set { if (Set(ref _siteSearchMessage, value)) OnPropertyChanged(nameof(HasSiteSearchMessage)); }
    }
    public bool HasSiteSearchMessage => _siteSearchMessage is not null;

    private void OpenSitePicker()
    {
        if (!IsSignedIn) return;
        _siteQuery = "";
        OnPropertyChanged(nameof(SiteQuery));
        IsSitePickerOpen = true;
        _ = SearchSitesAsync();
    }

    // Followed sites, fetched once per session: reopening the picker shows them at once.
    private IReadOnlyList<SiteInfo>? _followedSites;

    private async Task SearchSitesAsync()
    {
        _siteSearchCts?.Cancel();
        var cts = _siteSearchCts = new CancellationTokenSource();
        var query = _siteQuery.Trim();
        SiteSearchMessage = null;

        // A pasted URL goes straight to that site.
        if (query.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            IsSearchingSites = false;
            ShowSiteResults([new SiteInfo(query.TrimEnd('/'), $"Open {query}", IsUnresolved: true)]);
            return;
        }

        if (query.Length == 0 && _followedSites is { } cached)
        {
            IsSearchingSites = false;
            ShowSiteResults(WithoutRecent(cached));
            return;
        }

        // The old results stay (dimmed) until the new ones arrive, so the list doesn't flash empty.
        IsSearchingSites = true;
        try
        {
            var sites = await _service.FindSitesAsync(query, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (query.Length == 0)
            {
                _followedSites = sites;
                sites = WithoutRecent(sites);
            }
            ShowSiteResults(sites);
            if (sites.Count == 0 && query.Length > 0)
                SiteSearchMessage = "No sites match. Try another part of the name, or paste the site's URL.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            ShowSiteResults([]);
            // Not following anything is normal; failing to list followed sites isn't worth an error.
            if (query.Length > 0) SiteSearchMessage = ex.Message;
            else Log.Warn($"Couldn't list followed sites: {Log.Describe(ex)}");
        }
        finally
        {
            if (_siteSearchCts == cts) IsSearchingSites = false;
        }
    }

    /// <summary>Recent sites have their own list; don't repeat them among the followed ones.</summary>
    private IReadOnlyList<SiteInfo> WithoutRecent(IReadOnlyList<SiteInfo> sites) =>
        [.. sites.Where(s => !_state.RecentSites.Any(r => string.Equals(r.Url, s.Url, StringComparison.OrdinalIgnoreCase)))];

    private void ShowSiteResults(IReadOnlyList<SiteInfo> sites)
    {
        SiteResults.Clear();
        foreach (var s in sites) SiteResults.Add(s);
        OnPropertyChanged(nameof(HasSiteResults));
        OnPropertyChanged(nameof(ShowSearchingText));
        OnPropertyChanged(nameof(ShowSiteChooserEmpty));
    }

    /// <summary>The second list has something to show: followed sites, results, or a "no match".</summary>
    public bool HasSiteResults => SiteResults.Count > 0 || _siteQuery.Trim().Length > 0;

    /// <summary>"Searching…" only when there is nothing else to look at yet.</summary>
    public bool ShowSearchingText => IsSearchingSites && SiteResults.Count == 0 && _siteQuery.Trim().Length > 0;

    /// <summary>A first run: no recent sites, nothing followed, no search typed.</summary>
    public bool ShowSiteChooserEmpty => !IsSearchingSites && SiteResults.Count == 0 && !HasRecentSites && _siteQuery.Trim().Length == 0;

    private async Task PickSiteAsync(SiteInfo site)
    {
        if (site.IsUnresolved)
        {
            try
            {
                IsSearchingSites = true;
                site = await _service.ResolveSiteAsync(site.Url, CancellationToken.None);
            }
            catch (Exception ex)
            {
                SiteSearchMessage = ex.Message;
                return;
            }
            finally { IsSearchingSites = false; }
        }

        IsSitePickerOpen = false;
        CurrentSite = site;
        _state.Remember(site, DateTime.Now);
        _state.Save();
        RebuildRecentSites();
        await LoadAsync();
    }

    // ---------------------------------------------------------------- loading

    private async Task LoadAsync()
    {
        if (CurrentSite is not { } site) return;
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();

        ReplaceItems([]);
        SetStatus(Phase.Loading, "Loading recycle bin…", $"Reading {site.Title}");
        try
        {
            var progress = new Progress<int>(n => { if (!cts.IsCancellationRequested) StatusDetail = $"{Format.Count(n, "item")} so far"; });
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var snapshot = await _service.LoadAsync(site, progress, cts.Token);
            if (cts.IsCancellationRequested) return;
            Log.Info($"Loaded {Format.Count(snapshot.Items.Count, "item")} from {site.Url} in {timer.Elapsed.TotalSeconds:0.0}s" +
                     $"{(snapshot.IsSiteAdmin ? " (site admin)" : "")}");
            _state.RecordItemCount(site.Url, snapshot.Items.Count);
            _state.Save();
            RebuildRecentSites();

            _isSiteAdmin = snapshot.IsSiteAdmin;
            OnPropertyChanged(nameof(AccountDetail));
            ReplaceItems(snapshot.Items);
            Phase = Phase.Ready;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            ShowError("Couldn't load the recycle bin", ex);
        }
    }

    // ---------------------------------------------------------------- items

    private ObservableCollection<RecycleItem> _items;
    public ObservableCollection<RecycleItem> Items => _items;

    private ICollectionView _view;
    public ICollectionView View { get => _view; private set => Set(ref _view, value); }

    private ICollectionView CreateView(ObservableCollection<RecycleItem> items)
    {
        var view = new CollectionViewSource { Source = items }.View;
        view.Filter = o => Matches((RecycleItem)o);
        if (view is ListCollectionView list) list.CustomSort = _sort;
        return view;
    }

    // ---------------------------------------------------------------- sorting

    private ItemSort _sort = new(SortColumn.Deleted, descending: true);

    public SortColumn SortBy => _sort.Column;
    /// <summary>The sorted column's name, for the headers' triggers.</summary>
    public string SortKey => _sort.Column.ToString();
    public bool SortDescending => _sort.Descending;

    /// <summary>A header click: the same column flips direction, another starts at its natural direction.</summary>
    public RelayCommand<string> SortCommand => _sortCommand ??= new RelayCommand<string>(name =>
    {
        if (!Enum.TryParse<SortColumn>(name, out var column)) return;
        SetSort(column, column == _sort.Column ? !_sort.Descending : ItemSort.DescendingByDefault(column));
    });
    private RelayCommand<string>? _sortCommand;

    private void SetSort(SortColumn column, bool descending)
    {
        _sort = new ItemSort(column, descending);
        if (View is ListCollectionView list) list.CustomSort = _sort;
        OnPropertyChanged(nameof(SortBy));
        OnPropertyChanged(nameof(SortKey));
        OnPropertyChanged(nameof(SortDescending));
    }

    /// <summary>Swaps the whole list at once; adding 10k items one by one would refilter 10k times.</summary>
    private void ReplaceItems(IReadOnlyList<RecycleItem> items)
    {
        foreach (var i in _items) i.PropertyChanged -= OnItemPropertyChanged;
        _items = new ObservableCollection<RecycleItem>(items);
        foreach (var i in _items) i.PropertyChanged += OnItemPropertyChanged;
        OnPropertyChanged(nameof(Items));
        // Keep the person filter across a refresh, but not onto a bin where they deleted nothing.
        // (Loading empties the list first; only judge once items are back.)
        if (_personFilter is not null && _items.Count > 0 && !_items.Any(i => i.DeletedBy == _personFilter)) SetPersonFilter(null);
        View = CreateView(_items);

        DetectEvent();
        _eventDismissed = false;

        _selectedCount = 0;
        _selectedBytes = 0;
        RaiseSelectionChanged();
        RefreshCounts();

        // A reload replaces the items, so an open "keep both?" question no longer applies.
        if (HasPendingConflicts) SkipConflicts();
    }

    // ---------------------------------------------------------------- deletion events

    // Every burst the detector found (the Deletion events page), the largest of them (the banner),
    // and the one being reviewed: its items are marked IsFromEvent and the EventOnly filter shows them.
    private IReadOnlyList<DeletionEvent> _events = [];
    private DeletionEvent? _event;
    private DeletionEvent? _reviewing;
    private bool _eventDismissed;

    public ObservableCollection<DeletionEventRow> DeletionEvents { get; } = [];

    /// <summary>Runs the mass-deletion detector over the current items, and clears the event filter.</summary>
    private void DetectEvent()
    {
        _events = DeletionEventDetector.DetectAll(_items, Format.Now, _detector);
        _event = _events.OrderByDescending(e => e.Items.Count).FirstOrDefault();
        MarkReviewing(_event);
        if (_eventOnly)
        {
            _eventOnly = false;
            OnPropertyChanged(nameof(EventOnly));
            ApplyFilter();
        }
        RaiseEventChanged();
    }

    private void MarkReviewing(DeletionEvent? e)
    {
        _reviewing = e;
        foreach (var i in _items) i.IsFromEvent = false;
        if (e is not null) foreach (var i in e.Items) i.IsFromEvent = true;
    }

    public bool HasEvent => _event is not null;
    public bool HasEvents => _events.Count > 0;
    public int EventsCount => _events.Count;
    public bool ShowEventCard => _event is not null && !_eventDismissed && Phase == Phase.Ready;
    public int EventCount => _event?.Items.Count ?? 0;

    public string EventSummary
    {
        get
        {
            if (_event is not { } e) return "";
            var minutes = (e.End - e.Start).TotalMinutes;
            var span = minutes < 1 ? "in under a minute" : $"in {Math.Ceiling(minutes):0} minutes";
            var more = _events.Count > 1 ? $" {_events.Count - 1:N0} more on the Deletion events page." : "";
            return $"{Format.Count(e.Items.Count, "item")} were deleted from {e.FolderName} {span} by {e.Person.Name}, {When(e.Start)}.{more}";
        }
    }

    public string EventChipText => _reviewing is { } e ? $"Mass deletion · {e.Person.Name} · {e.Start:MMM d}" : "";

    /// <summary>What the Deletion events page says counts as an event, from the detector settings.</summary>
    public string EventsNote =>
        $"Bursts of at least {Format.Count(_detector.MinItems, "item")} deleted by one person, no more than " +
        $"{_detector.MaxGapMinutes} minute{(_detector.MaxGapMinutes == 1 ? "" : "s")} apart, in the last {_detector.LookbackDays} days. " +
        "The recycle bin doesn't record why items were deleted, so check before restoring.";

    internal static string When(DateTime t, bool capitalize = false)
    {
        var text = (Format.Now.Date - t.Date).Days switch
        {
            0 => $"today at {t:h:mm tt}",
            1 => $"yesterday at {t:h:mm tt}",
            _ => $"on {t:MMM d} at {t:h:mm tt}",
        };
        if (!capitalize) return text;
        if (text.StartsWith("on ")) text = text[3..];
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private void RaiseEventChanged()
    {
        DeletionEvents.Clear();
        foreach (var e in _events) DeletionEvents.Add(new DeletionEventRow(e));
        OnPropertyChanged(nameof(HasEvent));
        OnPropertyChanged(nameof(HasEvents));
        OnPropertyChanged(nameof(EventsCount));
        OnPropertyChanged(nameof(ShowEventCard));
        OnPropertyChanged(nameof(EventCount));
        OnPropertyChanged(nameof(EventSummary));
        OnPropertyChanged(nameof(EventChipText));
        OnPropertyChanged(nameof(EventsNote));
    }

    /// <summary>Shows one event's items in the bin, all selected, ready to restore. Null means the largest.</summary>
    private void ReviewEvent(DeletionEvent? e)
    {
        e ??= _event;
        if (e is null) return;
        MarkReviewing(e);
        _searchText = "";
        OnPropertyChanged(nameof(SearchText));
        SetStage(0);
        SetPersonFilter(null);
        SetDateFilter(DateRange.Any);
        EventOnly = true;
        _eventDismissed = true;
        RaiseEventChanged();
        IsBinPage = true;
        ApplyFilter();
        AllMatchingSelected = true;
    }

    private async Task ExportEventAsync(DeletionEvent? e)
    {
        if (e is null || CurrentSite is not { } site || PickExportPath is null) return;
        var suggested = $"Deletion event - {site.Title} - {e.Person.Name} - {e.Start:yyyy-MM-dd HHmm}.csv";
        suggested = string.Concat(suggested.Split(System.IO.Path.GetInvalidFileNameChars()));
        if (PickExportPath(suggested) is not { } path) return;
        try
        {
            await CsvExporter.WriteAsync(path, site.Url, [.. e.Items.OrderByDescending(i => i.DeletedAt)]);
            ShowNotice($"Exported {Format.Count(e.Items.Count, "item")}", System.IO.Path.GetFileName(path), isError: false);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            ShowNotice("Couldn't export", ex.Message, isError: true);
        }
    }

    // ---------------------------------------------------------------- filters

    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) ApplyFilter(); }
    }

    private int _stage; // 0 = all, 1 = first stage, 2 = second stage
    public bool StageAll { get => _stage == 0; set { if (value) { SetStage(0); ApplyFilter(); } } }
    public bool StageFirst { get => _stage == 1; set { if (value) { SetStage(1); ApplyFilter(); } } }
    public bool StageSecond { get => _stage == 2; set { if (value) { SetStage(2); ApplyFilter(); } } }

    private void SetStage(int stage)
    {
        _stage = stage;
        OnPropertyChanged(nameof(StageAll));
        OnPropertyChanged(nameof(StageFirst));
        OnPropertyChanged(nameof(StageSecond));
    }

    private bool _eventOnly;
    public bool EventOnly { get => _eventOnly; set => Set(ref _eventOnly, value); }

    private void ClearFilters()
    {
        _searchText = "";
        OnPropertyChanged(nameof(SearchText));
        SetStage(0);
        EventOnly = false;
        SetPersonFilter(null);
        SetDateFilter(DateRange.Any);
        ApplyFilter();
    }

    // ---------------------------------------------------------------- date filter

    public RelayCommand OpenDatePickerCommand { get; }
    public RelayCommand<DateOption> PickDateCommand { get; }
    public RelayCommand ApplyCustomDatesCommand { get; }

    private DateRange _dateRange = DateRange.Any;
    // Deleted at or after _dateStart and before _dateEnd; fixed when the filter is chosen.
    private DateTime _dateStart = DateTime.MinValue, _dateEnd = DateTime.MaxValue;

    public bool HasDateFilter => _dateRange != DateRange.Any;

    public string DateFilterText => _dateRange switch
    {
        DateRange.Custom => (_customFrom, _customTo) switch
        {
            ({ } f, { } t) when f.Date == t.Date => $"{f:MMM d}",
            ({ } f, { } t) => $"{f:MMM d} – {t:MMM d}",
            ({ } f, null) => $"Since {f:MMM d}",
            (null, { } t) => $"Up to {t:MMM d}",
            _ => "Any time",
        },
        _ => Label(_dateRange),
    };

    private static string Label(DateRange range) => range switch
    {
        DateRange.Today => "Today",
        DateRange.Yesterday => "Yesterday",
        DateRange.Last7Days => "Last 7 days",
        DateRange.Last30Days => "Last 30 days",
        DateRange.Custom => "Custom",
        _ => "Any time",
    };

    /// <summary>Start (inclusive) and end (exclusive) of a range, in whole local days.</summary>
    private (DateTime Start, DateTime End) Bounds(DateRange range)
    {
        var today = Format.Now.Date;
        return range switch
        {
            DateRange.Today => (today, today.AddDays(1)),
            DateRange.Yesterday => (today.AddDays(-1), today),
            DateRange.Last7Days => (today.AddDays(-6), DateTime.MaxValue),
            DateRange.Last30Days => (today.AddDays(-29), DateTime.MaxValue),
            DateRange.Custom => (_customFrom?.Date ?? DateTime.MinValue, _customTo?.Date.AddDays(1) ?? DateTime.MaxValue),
            _ => (DateTime.MinValue, DateTime.MaxValue),
        };
    }

    private void SetDateFilter(DateRange range)
    {
        _dateRange = range;
        (_dateStart, _dateEnd) = Bounds(range);
        OnPropertyChanged(nameof(HasDateFilter));
        OnPropertyChanged(nameof(DateFilterText));
    }

    private bool _isDatePickerOpen;
    public bool IsDatePickerOpen { get => _isDatePickerOpen; set => Set(ref _isDatePickerOpen, value); }

    public ObservableCollection<DateOption> DateOptions { get; } = [];

    private void OpenDatePicker()
    {
        DateOptions.Clear();
        foreach (var range in new[] { DateRange.Any, DateRange.Today, DateRange.Yesterday, DateRange.Last7Days, DateRange.Last30Days })
        {
            var (start, end) = Bounds(range);
            DateOptions.Add(new DateOption(range, Label(range), Items.Count(i => i.DeletedAt >= start && i.DeletedAt < end),
                                           range == _dateRange));
        }
        IsDatePickerOpen = true;
    }

    private DateTime? _customFrom, _customTo;
    public DateTime? CustomFrom
    {
        get => _customFrom;
        set { if (Set(ref _customFrom, value)) OnCustomDatesChanged(); }
    }
    public DateTime? CustomTo
    {
        get => _customTo;
        set { if (Set(ref _customTo, value)) OnCustomDatesChanged(); }
    }

    public string? CustomDatesError =>
        _customFrom is { } f && _customTo is { } t && f.Date > t.Date ? "The start date is after the end date." : null;
    public bool CanApplyCustomDates => (_customFrom is not null || _customTo is not null) && CustomDatesError is null;

    private void OnCustomDatesChanged()
    {
        OnPropertyChanged(nameof(CustomDatesError));
        OnPropertyChanged(nameof(CanApplyCustomDates));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    // ---------------------------------------------------------------- person filter

    // Person instances are shared per user (People.Get), so reference equality is identity.
    private Person? _personFilter;
    public bool HasPersonFilter => _personFilter is not null;
    public string PersonFilterText => _personFilter?.Name ?? "Anyone";

    private void SetPersonFilter(Person? person)
    {
        _personFilter = person;
        OnPropertyChanged(nameof(HasPersonFilter));
        OnPropertyChanged(nameof(PersonFilterText));
    }

    private bool _isPersonPickerOpen;
    public bool IsPersonPickerOpen { get => _isPersonPickerOpen; set => Set(ref _isPersonPickerOpen, value); }

    private string _personQuery = "";
    public string PersonQuery
    {
        get => _personQuery;
        set { if (Set(ref _personQuery, value)) RebuildPersonResults(); }
    }

    public ObservableCollection<PersonOption> PersonResults { get; } = [];

    private void OpenPersonPicker()
    {
        _personQuery = "";
        OnPropertyChanged(nameof(PersonQuery));
        RebuildPersonResults();
        IsPersonPickerOpen = true;
    }

    /// <summary>Everyone who deleted something in the loaded bin, most deletions first.</summary>
    private void RebuildPersonResults()
    {
        var q = _personQuery.Trim();
        PersonResults.Clear();
        if (q.Length == 0) PersonResults.Add(new PersonOption(null, "Anyone", Items.Count, _personFilter is null));
        foreach (var g in Items.GroupBy(i => i.DeletedBy)
                               .Where(g => q.Length == 0
                                   || g.Key.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                                   || g.First().DeletedByEmail.Contains(q, StringComparison.OrdinalIgnoreCase))
                               .OrderByDescending(g => g.Count())
                               .ThenBy(g => g.Key.Name, StringComparer.CurrentCultureIgnoreCase))
            PersonResults.Add(new PersonOption(g.Key, g.Key.Name, g.Count(), g.Key == _personFilter));
    }

    private void PickPerson(PersonOption? option)
    {
        IsPersonPickerOpen = false;
        SetPersonFilter(option?.Person);
        ApplyFilter();
    }

    private bool Matches(RecycleItem item)
    {
        if (_eventOnly && !item.IsFromEvent) return false;
        if (_personFilter is not null && item.DeletedBy != _personFilter) return false;
        if (item.DeletedAt < _dateStart || item.DeletedAt >= _dateEnd) return false;
        if (_stage != 0 && item.Stage != _stage) return false;
        if (string.IsNullOrWhiteSpace(_searchText)) return true;
        var q = _searchText.Trim();
        return item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
            || item.Location.Contains(q, StringComparison.OrdinalIgnoreCase)
            || item.DeletedBy.Name.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyFilter()
    {
        View.Refresh();
        RefreshCounts();
    }

    // ---------------------------------------------------------------- counts

    public int TotalCount => Items.Count;
    public string TotalCountText => Format.Count(TotalCount, "item");
    public string TotalSizeText => Format.Bytes(Items.Sum(i => i.SizeBytes));

    private int _filteredCount;
    public int FilteredCount { get => _filteredCount; private set => Set(ref _filteredCount, value); }

    public bool IsEmpty => Phase == Phase.Ready && FilteredCount == 0;
    public bool IsBinEmpty => TotalCount == 0;
    public string EmptyTitle => IsBinEmpty ? "The recycle bin is empty" : "Nothing matches";
    public string EmptyDetail => IsBinEmpty ? "Nothing has been deleted here in the last 93 days." : "Try another search, or clear the filters.";

    public string ResultSummary => Phase != Phase.Ready ? ""
        : FilteredCount == TotalCount ? $"{Format.Count(TotalCount, "item")}"
        : $"{FilteredCount:N0} of {Format.Count(TotalCount, "item")}";

    private void RefreshCounts()
    {
        FilteredCount = Items.Count(Matches);
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(TotalCountText));
        OnPropertyChanged(nameof(TotalSizeText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsBinEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDetail));
        OnPropertyChanged(nameof(ResultSummary));
        OnPropertyChanged(nameof(AllMatchingSelected));
    }

    // ---------------------------------------------------------------- pages

    public enum AppPage { Bin, Events, History, Settings }

    private AppPage _page = AppPage.Bin;

    // Two-way bound to the nav radio buttons; only "checked" switches page.
    public bool IsBinPage { get => _page == AppPage.Bin; set { if (value) ShowPage(AppPage.Bin); } }
    public bool IsEventsPage { get => _page == AppPage.Events; set { if (value) ShowPage(AppPage.Events); } }
    public bool IsHistoryPage { get => _page == AppPage.History; set { if (value) ShowPage(AppPage.History); } }
    public bool IsSettingsPage { get => _page == AppPage.Settings; set { if (value) ShowPage(AppPage.Settings); } }

    public string PageTitle => _page switch
    {
        AppPage.Events => "Deletion events",
        AppPage.History => "Restore history",
        AppPage.Settings => "Settings",
        _ when IsSiteChooserVisible => "Choose a site",
        _ => "Recycle bin",
    };

    private void ShowPage(AppPage page)
    {
        if (_page == page) return;
        _page = page;
        OnPropertyChanged(nameof(IsBinPage));
        OnPropertyChanged(nameof(IsEventsPage));
        OnPropertyChanged(nameof(IsHistoryPage));
        OnPropertyChanged(nameof(IsSettingsPage));
        OnPropertyChanged(nameof(PageTitle));
        if (page == AppPage.History) ReloadHistory();
    }

    // ---------------------------------------------------------------- settings

    public SettingsViewModel Settings { get; }

    private DetectorOptions _detector;

    // ---------------------------------------------------------------- restore history

    private readonly RestoreHistory _history;

    public ObservableCollection<RestoreRun> HistoryRuns { get; } = [];
    public bool HasHistory => HistoryRuns.Count > 0;

    public string HistoryNote => CurrentSite is null ? ""
        : $"Restores run with Recyclr on this computer for {CurrentSite.Title}. SharePoint doesn't keep a record of restores, so this is the only one.";

    private string? _historyError;
    public string? HistoryError
    {
        get => _historyError;
        private set { if (Set(ref _historyError, value)) OnPropertyChanged(nameof(HasHistoryError)); }
    }
    public bool HasHistoryError => _historyError is not null;

    private void ReloadHistory()
    {
        HistoryRuns.Clear();
        if (CurrentSite is { } site)
        {
            try
            {
                foreach (var run in _history.Load(site.Url)) HistoryRuns.Add(run);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                HistoryError = $"Couldn't read the history: {ex.Message}";
            }
        }
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(HistoryNote));
    }

    private async Task ExportRunAsync(RestoreRun? run)
    {
        if (run is null || PickExportPath is null) return;
        var suggested = $"Restore - {run.SiteTitle} - {run.Started:yyyy-MM-dd HHmm}.csv";
        suggested = string.Concat(suggested.Split(System.IO.Path.GetInvalidFileNameChars()));
        if (PickExportPath(suggested) is not { } path) return;
        try
        {
            var items = await _history.LoadItemsAsync(run);
            await CsvExporter.WriteRunAsync(path, run, items);
            ShowNotice($"Exported {Format.Count(items.Count, "item")}", System.IO.Path.GetFileName(path), isError: false);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowNotice("Couldn't export", ex.Message, isError: true);
        }
    }

    // ---------------------------------------------------------------- export

    /// <summary>Set by the window: shows a save dialog for the suggested file name, returns the path or null.</summary>
    public Func<string, string?>? PickExportPath { get; set; }

    /// <summary>Exports what the filters show (not just the selection), in the order on screen.</summary>
    private async Task ExportAsync()
    {
        if (CurrentSite is not { } site || PickExportPath is null) return;

        bool filtered = FilteredCount != TotalCount;
        var suggested = $"Recycle bin - {site.Title} - {Format.Now:yyyy-MM-dd}{(filtered ? " (filtered)" : "")}.csv";
        suggested = string.Concat(suggested.Split(System.IO.Path.GetInvalidFileNameChars()));
        if (PickExportPath(suggested) is not { } path) return;

        var items = View.Cast<RecycleItem>().ToList(); // filtered and sorted as on screen
        try
        {
            await CsvExporter.WriteAsync(path, site.Url, items);
            ShowNotice($"Exported {Format.Count(items.Count, "item")}", System.IO.Path.GetFileName(path), isError: false);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // Most often the file is open in Excel.
            ShowNotice("Couldn't export", ex.Message, isError: true);
        }
    }

    /// <summary>Uses the toast for a one-off message, unless it is busy with a restore or a conflict question.</summary>
    private void ShowNotice(string title, string detail, bool isError)
    {
        if (IsRestoring || HasPendingConflicts) return;
        RestoreTitle = title;
        RestoreDetail = detail;
        RestoreProgress = 1;
        RestoreDone = true;
        RestoreHadErrors = isError;
        ToastVisible = true;
        _toastTimer.Stop();
        if (!isError) _toastTimer.Start();
    }

    // ---------------------------------------------------------------- selection

    public int SelectedCount => _selectedCount;
    public bool HasSelection => _selectedCount > 0;
    public string SelectedSizeText => Format.Bytes(_selectedBytes);

    /// <summary>
    /// Header checkbox. Selects every item matching the current filters, not just
    /// the rows on screen. This is the whole point of the app.
    /// </summary>
    public bool? AllMatchingSelected
    {
        get
        {
            int matching = 0, selected = 0;
            foreach (var i in Items)
            {
                if (!Matches(i)) continue;
                matching++;
                if (i.IsSelected) selected++;
            }
            if (matching == 0 || selected == 0) return false;
            return selected == matching ? true : null;
        }
        set => SetSelection(Items.Where(Matches).ToList(), value == true);
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_bulkUpdate || e.PropertyName != nameof(RecycleItem.IsSelected)) return;
        var item = (RecycleItem)sender!;
        _selectedCount += item.IsSelected ? 1 : -1;
        _selectedBytes += item.IsSelected ? item.SizeBytes : -item.SizeBytes;
        RaiseSelectionChanged();
    }

    private void SetSelection(IEnumerable<RecycleItem> items, bool selected)
    {
        _bulkUpdate = true;
        foreach (var i in items) i.IsSelected = selected;
        _bulkUpdate = false;

        _selectedCount = 0;
        _selectedBytes = 0;
        foreach (var i in Items)
        {
            if (!i.IsSelected) continue;
            _selectedCount++;
            _selectedBytes += i.SizeBytes;
        }
        RaiseSelectionChanged();
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedSizeText));
        OnPropertyChanged(nameof(AllMatchingSelected));
        CommandManager.InvalidateRequerySuggested();
    }

    // ---------------------------------------------------------------- restore

    private bool _isRestoring;
    public bool IsRestoring
    {
        get => _isRestoring;
        private set { if (Set(ref _isRestoring, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    private bool _restoreDone;
    public bool RestoreDone
    {
        get => _restoreDone;
        private set { if (Set(ref _restoreDone, value)) OnPropertyChanged(nameof(RestoreSucceeded)); }
    }

    private bool _restoreHadErrors;
    public bool RestoreHadErrors
    {
        get => _restoreHadErrors;
        private set { if (Set(ref _restoreHadErrors, value)) OnPropertyChanged(nameof(RestoreSucceeded)); }
    }

    public bool RestoreSucceeded => _restoreDone && !_restoreHadErrors;

    private bool _toastVisible;
    public bool ToastVisible { get => _toastVisible; private set => Set(ref _toastVisible, value); }

    private double _restoreProgress;
    public double RestoreProgress { get => _restoreProgress; private set => Set(ref _restoreProgress, value); }

    private string _restoreTitle = "";
    public string RestoreTitle { get => _restoreTitle; private set => Set(ref _restoreTitle, value); }

    private string _restoreDetail = "";
    public string RestoreDetail { get => _restoreDetail; private set => Set(ref _restoreDetail, value); }

    /// <summary>
    /// Items from the last restore whose name is taken at their original location. The toast
    /// asks whether to keep both or skip them; they are deliberately left unselected meanwhile.
    /// </summary>
    private List<RecycleItem> _pendingConflicts = [];
    public bool HasPendingConflicts => _pendingConflicts.Count > 0;

    private void SetPendingConflicts(List<RecycleItem> items)
    {
        _pendingConflicts = items;
        OnPropertyChanged(nameof(HasPendingConflicts));
        CommandManager.InvalidateRequerySuggested();
    }

    private void SkipConflicts()
    {
        SetPendingConflicts([]);
        _toastTimer.Stop();
        ToastVisible = false;
    }

    private Task RestoreAsync() =>
        RestoreAsync(Items.Where(i => i.IsSelected).ToList(), keepBoth: false);

    // Cancel takes effect between batches. Abandoning a RestoreByIds call mid-flight would
    // leave us not knowing which of its items SharePoint restored.
    private bool _cancelRequested;
    public bool IsCancelling => _cancelRequested && IsRestoring;

    private void CancelRestore()
    {
        _cancelRequested = true;
        OnPropertyChanged(nameof(IsCancelling));
        RestoreDetail = "Stopping after this batch…";
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>For the close prompt: how far the running restore has got.</summary>
    public string RestoreProgressText { get; private set; } = "";

    private async Task RestoreAsync(List<RecycleItem> items, bool keepBoth)
    {
        if (CurrentSite is not { } site) return;

        // Folders first so children have somewhere to land, shallowest paths first.
        var queue = items.OrderByDescending(i => i.IsFolder)
                         .ThenBy(i => i.Location.Length)
                         .ToList();
        if (queue.Count == 0) return;

        SetPendingConflicts([]);
        SetSelection(queue, false);
        int batches = (int)Math.Ceiling(queue.Count / (double)BatchSize);
        int processed = 0, restored = 0;
        var failures = new List<RestoreFailure>();
        var restoredItems = new List<RecycleItem>();
        string? stoppedBecause = null;
        var started = DateTime.Now;

        _toastTimer.Stop();
        _cancelRequested = false;
        RestoreDone = false;
        RestoreHadErrors = false;
        IsRestoring = true;
        RestoreProgressText = $"0 of {queue.Count:N0}";
        RestoreProgress = 0;
        RestoreTitle = keepBoth ? $"Restoring {Format.Count(queue.Count, "item")}, keeping both" : $"Restoring {Format.Count(queue.Count, "item")}";
        RestoreDetail = $"Batch 1 of {batches} · {(queue[0].IsFolder ? "folders first" : "files")}";
        ToastVisible = true;

        bool cancelled = false;
        for (int b = 0; b < batches; b++)
        {
            if (_cancelRequested)
            {
                cancelled = true;
                break;
            }
            var batch = queue.GetRange(b * BatchSize, Math.Min(BatchSize, queue.Count - b * BatchSize));
            RestoreDetail = $"Batch {b + 1} of {batches} · {(batch[0].IsFolder ? "folders first" : "files")}";
            try
            {
                var result = await _service.RestoreAsync(site, batch, keepBoth, CancellationToken.None);
                foreach (var item in result.Restored)
                {
                    item.PropertyChanged -= OnItemPropertyChanged;
                    Items.Remove(item);
                }
                restored += result.Restored.Count;
                restoredItems.AddRange(result.Restored);
                failures.AddRange(result.Failed);
            }
            catch (Exception ex)
            {
                // Network loss, expired consent and the like: stop rather than fail every remaining item.
                stoppedBecause = ex.Message;
                failures.AddRange(queue.Skip(processed).Select(i => new RestoreFailure(i, ex.Message)));
                break;
            }
            processed += batch.Count;
            RestoreProgress = processed / (double)queue.Count;
            RestoreProgressText = $"{processed:N0} of {queue.Count:N0}";
            RefreshCounts();
        }

        IsRestoring = false;
        _cancelRequested = false;
        OnPropertyChanged(nameof(IsCancelling));
        RestoreDone = true;

        var notReached = cancelled || stoppedBecause is not null ? queue.Skip(processed).ToList() : [];
        HistoryWrite = RecordRunAsync(site, keepBoth, started, queue.Count, restoredItems, failures, notReached, cancelled, stoppedBecause);

        if (cancelled)
        {
            // What never got a turn stays selected beside any failures, so carrying on is one click.
            var notRestored = failures.Select(f => f.Item).Concat(queue.Skip(processed)).ToList();
            SetSelection(notRestored, true);
            RestoreHadErrors = true;
            RestoreTitle = $"Canceled · restored {restored:N0} of {Format.Count(queue.Count, "item")}";
            RestoreDetail = $"The other {notRestored.Count:N0} are still in the recycle bin and still selected. Restore again to carry on.";
            FinishRestore();
            return;
        }

        RestoreHadErrors = failures.Count > 0;

        // Conflicts get their own choice on the toast. After "keep both" (or a stop) they are
        // ordinary failures, so the same items are never offered the choice twice.
        var conflicts = keepBoth || stoppedBecause is not null
            ? []
            : failures.Where(f => f.IsNameConflict).Select(f => f.Item).ToList();
        var conflictSet = conflicts.ToHashSet();
        var others = failures.Where(f => !conflictSet.Contains(f.Item)).ToList();

        if (failures.Count == 0)
        {
            RestoreTitle = $"Restored {Format.Count(restored, "item")}";
            RestoreDetail = keepBoth
                ? "They have their original names; the items already there were renamed with a number, like \"Report (1).docx\""
                : "Everything is back in its original location";
            _toastTimer.Start();
        }
        else
        {
            // Leave what didn't restore selected, so retrying is one click.
            SetSelection(others.Select(f => f.Item), true);
            SetPendingConflicts(conflicts);
            RestoreTitle = $"Restored {restored:N0} of {Format.Count(queue.Count, "item")}";

            var parts = new List<string>();
            if (stoppedBecause is not null)
                parts.Add($"Stopped: {stoppedBecause}");
            else
            {
                if (conflicts.Count > 0)
                    parts.Add(conflicts.Count == 1
                        ? $"{conflicts[0].Name} has the same name as an item already in its folder."
                        : $"{conflicts.Count:N0} have the same name as an item already in their folder.");
                if (others.Count > 0)
                    parts.Add($"{others.Count:N0} {(conflicts.Count > 0 ? "others " : "")}couldn't be restored and are still selected. " +
                              $"First error: {others[0].Message}");
            }
            RestoreDetail = string.Join(" ", parts);
        }
        FinishRestore();
    }

    /// <summary>Saving the last restore to history, which finishes after the restore does. Tests wait on it.</summary>
    internal Task HistoryWrite { get; private set; } = Task.CompletedTask;

    private async Task RecordRunAsync(
        SiteInfo site, bool keepBoth, DateTime started, int requested, List<RecycleItem> restoredItems,
        List<RestoreFailure> failures, List<RecycleItem> notReached, bool cancelled, string? stoppedBecause)
    {
        var notReachedSet = notReached.ToHashSet();
        var items = new List<RestoreRunItem>(requested);
        foreach (var i in restoredItems) items.Add(RunItem(i, RestoreOutcome.Restored, null));
        foreach (var f in failures.Where(f => !notReachedSet.Contains(f.Item)))
            items.Add(RunItem(f.Item, f.IsNameConflict ? RestoreOutcome.NameConflict : RestoreOutcome.Failed, f.Message));
        foreach (var i in notReached)
            items.Add(RunItem(i, RestoreOutcome.NotRestored, cancelled ? "Canceled before this item's batch" : stoppedBecause));

        var run = new RestoreRun
        {
            SiteUrl = site.Url,
            SiteTitle = site.Title,
            RestoredBy = _account?.Name ?? "",
            RestoredByUsername = _account?.Username ?? "",
            Started = started,
            Finished = DateTime.Now,
            KeepBoth = keepBoth,
            Requested = requested,
            Restored = items.Count(i => i.Outcome == RestoreOutcome.Restored),
            Conflicts = items.Count(i => i.Outcome == RestoreOutcome.NameConflict),
            Failed = items.Count(i => i.Outcome == RestoreOutcome.Failed),
            NotRestored = items.Count(i => i.Outcome == RestoreOutcome.NotRestored),
            Cancelled = cancelled,
            StoppedBecause = stoppedBecause,
        };
        Log.Info($"Restore on {site.Url}{(keepBoth ? " (keep both)" : "")}: {run.Restored:N0} of {Format.Count(requested, "item")} restored, " +
                 $"{run.Conflicts:N0} name conflicts, {run.Failed:N0} failed, {run.NotRestored:N0} not reached, " +
                 $"{(run.Finished - run.Started).TotalSeconds:0}s" +
                 (cancelled ? ", canceled" : "") + (stoppedBecause is null ? "" : $", stopped: {stoppedBecause}") +
                 (failures.FirstOrDefault(f => !f.IsNameConflict) is { } first ? $". First error: {first.Message}" : ""));
        try
        {
            await _history.SaveAsync(run, items);
            if (CurrentSite?.Url == site.Url) ReloadHistory();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // The restore itself happened; only the local record is missing.
            HistoryError = $"This restore couldn't be added to the history: {ex.Message}";
        }

        static RestoreRunItem RunItem(RecycleItem i, RestoreOutcome outcome, string? error) =>
            new(i.Id, i.Name, i.Location, i.DeletedBy.Name, i.DeletedByEmail, i.DeletedAt, outcome, error);
    }

    private void FinishRestore()
    {
        if (EventOnly && FilteredCount == 0) { EventOnly = false; ApplyFilter(); }
        // Re-detect over what is left, keeping the filter on whatever of the reviewed event remains.
        var reviewing = _reviewing;
        _events = DeletionEventDetector.DetectAll(_items, Format.Now, _detector);
        _event = _events.OrderByDescending(e => e.Items.Count).FirstOrDefault();
        if (reviewing is not null && !_items.Any(i => i.IsFromEvent)) _reviewing = null;
        RaiseEventChanged();
        RefreshCounts();
    }
}
