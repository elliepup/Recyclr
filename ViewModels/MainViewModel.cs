using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Recyclr.Infrastructure;
using Recyclr.Models;

namespace Recyclr.ViewModels;

/// <summary>
/// UI state only. SharePoint calls are stubbed: "restore" just animates through
/// batches and removes items from the list so the design can be evaluated.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private const int BatchSize = 100;

    private readonly DispatcherTimer _restoreTimer;
    private readonly DispatcherTimer _toastTimer;

    private bool _bulkUpdate;
    private int _selectedCount;
    private long _selectedBytes;

    public ObservableCollection<RecycleItem> Items { get; }
    public ICollectionView View { get; }

    public MainViewModel()
    {
        Items = new ObservableCollection<RecycleItem>(SampleData.Create());
        foreach (var item in Items) item.PropertyChanged += OnItemPropertyChanged;

        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => Matches((RecycleItem)o);

        EventCount = Items.Count(i => i.IsFromEvent);

        _restoreTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
        _restoreTimer.Tick += RestoreTick;
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastVisible = false; };

        ReviewEventCommand = new RelayCommand(ReviewEvent);
        DismissEventCommand = new RelayCommand(() => ShowEventCard = false);
        ClearEventFilterCommand = new RelayCommand(() => { EventOnly = false; ApplyFilter(); });
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        ClearSelectionCommand = new RelayCommand(() => SetSelection(Items, false));
        SelectAllCommand = new RelayCommand(() => AllMatchingSelected = true);
        RestoreCommand = new RelayCommand(StartRestore, () => HasSelection && !IsRestoring);
        CloseToastCommand = new RelayCommand(() => { _toastTimer.Stop(); ToastVisible = false; });

        RefreshCounts();
    }

    // ---------------------------------------------------------------- commands

    public RelayCommand ReviewEventCommand { get; }
    public RelayCommand DismissEventCommand { get; }
    public RelayCommand ClearEventFilterCommand { get; }
    public RelayCommand ClearFiltersCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand RestoreCommand { get; }
    public RelayCommand CloseToastCommand { get; }

    // ---------------------------------------------------------------- event card

    public int EventCount { get; }

    public string EventSummary =>
        $"{EventCount:N0} items were deleted from {SampleData.EventFolderName} in under 8 minutes by " +
        $"{SampleData.Jamie.Name}'s OneDrive sync client, yesterday at {SampleData.EventStart:h:mm tt}.";

    public string EventChipText => $"Mass deletion · {SampleData.EventStart:MMM d}";

    private bool _showEventCard = true;
    public bool ShowEventCard { get => _showEventCard; set => Set(ref _showEventCard, value); }

    private void ReviewEvent()
    {
        _searchText = "";
        OnPropertyChanged(nameof(SearchText));
        SetStage(0);
        EventOnly = true;
        ShowEventCard = false;
        ApplyFilter();
        AllMatchingSelected = true;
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
        ApplyFilter();
    }

    private bool Matches(RecycleItem item)
    {
        if (_eventOnly && !item.IsFromEvent) return false;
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
    public string TotalSizeText => Format.Bytes(Items.Sum(i => i.SizeBytes));

    private int _filteredCount;
    public int FilteredCount { get => _filteredCount; private set => Set(ref _filteredCount, value); }

    public bool IsEmpty => FilteredCount == 0;

    public string ResultSummary => FilteredCount == TotalCount
        ? $"{TotalCount:N0} items"
        : $"{FilteredCount:N0} of {TotalCount:N0} items";

    private void RefreshCounts()
    {
        FilteredCount = Items.Count(Matches);
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(TotalSizeText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ResultSummary));
        OnPropertyChanged(nameof(AllMatchingSelected));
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

    // ---------------------------------------------------------------- restore (simulated)

    private List<RecycleItem> _queue = [];
    private int _done;
    private int _batches;

    private bool _isRestoring;
    public bool IsRestoring { get => _isRestoring; private set => Set(ref _isRestoring, value); }

    private bool _restoreDone;
    public bool RestoreDone { get => _restoreDone; private set => Set(ref _restoreDone, value); }

    private bool _toastVisible;
    public bool ToastVisible { get => _toastVisible; private set => Set(ref _toastVisible, value); }

    private double _restoreProgress;
    public double RestoreProgress { get => _restoreProgress; private set => Set(ref _restoreProgress, value); }

    private string _restoreTitle = "";
    public string RestoreTitle { get => _restoreTitle; private set => Set(ref _restoreTitle, value); }

    private string _restoreDetail = "";
    public string RestoreDetail { get => _restoreDetail; private set => Set(ref _restoreDetail, value); }

    private void StartRestore()
    {
        // Folders first so children have somewhere to land, shallowest paths first.
        _queue = Items.Where(i => i.IsSelected)
                      .OrderByDescending(i => i.IsFolder)
                      .ThenBy(i => i.Location.Length)
                      .ToList();
        if (_queue.Count == 0) return;

        SetSelection(_queue, false);
        _done = 0;
        _batches = (int)Math.Ceiling(_queue.Count / (double)BatchSize);

        _toastTimer.Stop();
        RestoreDone = false;
        IsRestoring = true;
        RestoreProgress = 0;
        RestoreTitle = $"Restoring {_queue.Count:N0} items";
        RestoreDetail = $"Batch 1 of {_batches} · folders first";
        ToastVisible = true;
        _restoreTimer.Start();
    }

    private void RestoreTick(object? sender, EventArgs e)
    {
        var take = Math.Min(BatchSize, _queue.Count - _done);
        for (int k = 0; k < take; k++)
        {
            var item = _queue[_done + k];
            item.PropertyChanged -= OnItemPropertyChanged;
            Items.Remove(item);
        }
        _done += take;

        RestoreProgress = _done / (double)_queue.Count;
        var batch = Math.Min(_batches, _done / BatchSize + 1);
        var phase = _queue[_done - 1].IsFolder ? "folders first" : "files";
        RestoreDetail = $"Batch {batch} of {_batches} · {phase}";
        RefreshCounts();

        if (_done < _queue.Count) return;

        _restoreTimer.Stop();
        IsRestoring = false;
        RestoreDone = true;
        RestoreTitle = $"Restored {_queue.Count:N0} items";
        RestoreDetail = "Everything is back in its original location";
        if (EventOnly && FilteredCount == 0) { EventOnly = false; ApplyFilter(); }
        _toastTimer.Start();
    }
}
