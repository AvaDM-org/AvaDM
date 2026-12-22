using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AvaDM.Core;
using AvaDM.UI.Converters;
using AvaDM.UI.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace AvaDM.UI.ViewModels;

/// <summary>One item of the Status or Type menu: label, live count, a coloured dot and whether it's the current choice.</summary>
public sealed partial class FilterOptionViewModel : ObservableObject
{
    public FilterOptionViewModel(string label, string? dotClass, bool hollow, Action<FilterOptionViewModel> select, object value)
    {
        Label = label;
        DotClass = dotClass;
        IsHollow = hollow;
        Value = value;
        _select = select;
    }

    private readonly Action<FilterOptionViewModel> _select;

    public string Label { get; }

    /// <summary>Text style class ("accent", "warn", ...) colouring the dot; null = no dot (the Type menu).</summary>
    public string? DotClass { get; }

    public bool HasDot => DotClass is not null || IsHollow;

    public bool IsHollow { get; }

    public object Value { get; }

    [ObservableProperty]
    private int _count;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>The Interrupted and Cancelled items are only shown while at least one download is in that state.</summary>
    [ObservableProperty]
    private bool _isVisible = true;

    [RelayCommand]
    private void Select() => _select(this);
}

/// <summary>One entry of the Sort menu; it maps onto the same column sort the headers use.</summary>
public sealed partial class SortOptionViewModel : ObservableObject
{
    public SortOptionViewModel(string label, DownloadColumnId column, bool ascending, Action<SortOptionViewModel> select)
    {
        Label = label;
        Column = column;
        Ascending = ascending;
        _select = select;
    }

    private readonly Action<SortOptionViewModel> _select;

    public string Label { get; }
    public DownloadColumnId Column { get; }
    public bool Ascending { get; }

    [ObservableProperty]
    private bool _isSelected;

    [RelayCommand]
    private void Select() => _select(this);
}

/// <summary>
/// Downloads page: the full set of persisted downloads (each optionally backed by a live
/// <see cref="DownloadHandle"/> when active in this process), search/Status/Type filters and sort,
/// the multi-selection and its bulk actions, the status bar (speed, total speed limit, counts), and
/// a periodic reconciliation poll that keeps the list in sync with downloads started/finished/removed
/// elsewhere (or, after a restart, downloads this process hasn't touched yet - see
/// <see cref="DownloadRowViewModel"/>'s derived Interrupted status).
///
/// Newly-added downloads (from the Add Download flow) are inserted immediately via
/// <see cref="AddOrUpdateRow"/> rather than waiting on the next poll tick.
/// </summary>
public sealed partial class DownloadListViewModel : ViewModelBase, IDownloadRowHost, IDisposable
{
    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SearchDebounceInterval = TimeSpan.FromMilliseconds(250);
    private const decimal BytesPerMegabyte = 1024 * 1024;
    private const decimal MinLimitMegabytes = 0.1m;
    private const decimal MaxLimitMegabytes = 10000m;

    private readonly DownloadManager _downloadManager;
    private readonly DownloadSettings _settings;
    private readonly UiPreferencesRepository _uiPreferences;
    private readonly LinkProbe _probe;
    private readonly Action _navigateToSettings;
    private readonly Func<DownloadDoubleClickAction> _getDoubleClickAction;
    private readonly Action<string> _showToast;
    private readonly DispatcherTimer _reconcileTimer;

    /// <summary>Column layout (order, visibility, widths) and the active sort for the downloads
    /// table. A sort change re-runs <see cref="ApplyFilter"/> so <see cref="FilteredDownloads"/> reorders to match.</summary>
    public DownloadColumnsViewModel Columns { get; }

    /// <summary>Debounces <see cref="SearchText"/> so <see cref="ApplyFilter"/> - an O(n) scan
    /// plus O(n) list-diff per call - runs once typing pauses rather than on every keystroke.</summary>
    private readonly DispatcherTimer _searchDebounceTimer;
    private Task _refresh = Task.CompletedTask;

    /// <summary>Full row set, independent of the current filter/search.</summary>
    private readonly List<DownloadRowViewModel> _allRows = [];

    /// <summary>The same rows as <see cref="_allRows"/>, by download id.</summary>
    private readonly Dictionary<Guid, DownloadRowViewModel> _rowsById = [];

    /// <summary>Counts changes made to the list outside a refresh, so a refresh can tell that the snapshot it
    /// read in the background is already out of date.</summary>
    private int _changesOutsideRefresh;

    private bool _batching;
    private bool _downloadsChangedInBatch;
    private bool _selectionChangedInBatch;
    private bool _filterChangedInBatch;

    private Dictionary<Guid, QueueRecord> _queues = [];

    public SelectionCollection<DownloadRowViewModel> FilteredDownloads { get; } = new();

    /// <summary>Rows the user has ticked/selected. Two-way bound to the list's <c>SelectedItems</c>, so it
    /// tracks click / Ctrl+click / Shift+click / row checkbox / select-all alike.</summary>
    public SelectionCollection<DownloadRowViewModel> SelectedDownloads { get; } = new();

    /// <summary>Guards <see cref="SelectAllState"/> against re-entrancy.</summary>
    private bool _syncingSelectAll;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(SelectionText))]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private int _selectedCount;

    public bool HasSelection => SelectedCount > 0;

    public string SelectionText => $"{SelectedCount} selected";

    /// <summary>Header select-all checkbox: true = every visible row selected, false = none, null = some.</summary>
    [ObservableProperty]
    private bool? _selectAllState = false;

    /// <summary>Fires whenever a row is added, removed, or changes <see cref="DownloadRowViewModel.DisplayStatus"/> -
    /// i.e. whenever the set of "what's currently happening" genuinely changes, not on every progress tick.
    /// Used by <see cref="TrayIconService"/> to rebuild the tray menu's structure at meaningful transitions.</summary>
    public event EventHandler? DownloadsChanged;

    /// <summary>Runs <paramref name="changes"/> to many rows with the work that covers the whole list (counts, filter
    /// and order, selection summary, tray menu) done once at the end instead of once per row (#138).</summary>
    private void Batch(Action changes)
    {
        _batching = true;
        try
        {
            changes();
        }
        finally
        {
            _batching = false;
            var (filter, selection, downloads) = (_filterChangedInBatch, _selectionChangedInBatch, _downloadsChangedInBatch);
            _filterChangedInBatch = _selectionChangedInBatch = _downloadsChangedInBatch = false;
            if (filter)
                ApplyFilter();
            if (selection)
                RecomputeSelectionSummary();
            if (downloads)
                RaiseDownloadsChanged();
        }
    }

    private void RecomputeSelectionSummary()
    {
        if (_batching)
        {
            _selectionChangedInBatch = true;
            return;
        }

        RecomputeSelectionActions();
        RecomputeMulti();
    }

    private void RaiseDownloadsChanged()
    {
        if (_batching)
        {
            _downloadsChangedInBatch = true;
            return;
        }

        RecomputeCounts();
        DownloadsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TrackRow(DownloadRowViewModel row) => row.PropertyChanged += OnRowPropertyChanged;

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DownloadRowViewModel.DisplayStatus))
        {
            if (!_batching)
                _changesOutsideRefresh++;
            RaiseDownloadsChanged();
            RecomputeSelectionSummary();
            // Status filter/sort depend on the status: re-evaluate membership and order.
            if (StatusFilter != StatusGroup.All || Columns.SortColumnId == DownloadColumnId.Status)
                ApplyFilter();
        }
    }

    // ----- search, filters, sort -----

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusFilterLabel))]
    [NotifyPropertyChangedFor(nameof(IsFiltering))]
    private StatusGroup _statusFilter = StatusGroup.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TypeFilterLabel))]
    [NotifyPropertyChangedFor(nameof(IsFiltering))]
    private TypeCategory _typeFilter = TypeCategory.All;

    public ObservableCollection<FilterOptionViewModel> StatusOptions { get; } = new();

    public ObservableCollection<FilterOptionViewModel> TypeOptions { get; } = new();

    public ObservableCollection<SortOptionViewModel> SortOptions { get; } = new();

    public string StatusFilterLabel => DownloadStatusMap.LabelOf(StatusFilter);

    public string TypeFilterLabel => DownloadStatusMap.LabelOf(TypeFilter);

    /// <summary>The Sort trigger's value; always agrees with the active column header.</summary>
    public string SortLabel => SortOptions.FirstOrDefault(o => o.IsSelected)?.Label
        ?? Columns.Columns.FirstOrDefault(c => c.Id == Columns.SortColumnId)?.Title ?? "Added";

    public bool IsFiltering => StatusFilter != StatusGroup.All || TypeFilter != TypeCategory.All || SearchText.Trim().Length > 0;

    private void BuildFilterMenus()
    {
        StatusOptions.Add(new FilterOptionViewModel("All", null, hollow: true, SelectStatus, StatusGroup.All));
        StatusOptions.Add(new FilterOptionViewModel("Running", "accent", false, SelectStatus, StatusGroup.Running));
        StatusOptions.Add(new FilterOptionViewModel("Paused", "warn", false, SelectStatus, StatusGroup.Paused));
        StatusOptions.Add(new FilterOptionViewModel("Queued", null, hollow: true, SelectStatus, StatusGroup.Queued));
        StatusOptions.Add(new FilterOptionViewModel("Failed", "bad", false, SelectStatus, StatusGroup.Failed));
        StatusOptions.Add(new FilterOptionViewModel("Completed", "ok", false, SelectStatus, StatusGroup.Completed));
        StatusOptions.Add(new FilterOptionViewModel("Interrupted", "warn", false, SelectStatus, StatusGroup.Interrupted) { IsVisible = false });
        StatusOptions.Add(new FilterOptionViewModel("Cancelled", "fg3", false, SelectStatus, StatusGroup.Cancelled) { IsVisible = false });
        StatusOptions[0].IsSelected = true;

        foreach (var category in Enum.GetValues<TypeCategory>())
            TypeOptions.Add(new FilterOptionViewModel(DownloadStatusMap.LabelOf(category), null, false, SelectType, category));
        TypeOptions[0].IsSelected = true;

        SortOptions.Add(new SortOptionViewModel("Newest first", DownloadColumnId.Created, false, SelectSort));
        SortOptions.Add(new SortOptionViewModel("Name", DownloadColumnId.Name, true, SelectSort));
        SortOptions.Add(new SortOptionViewModel("Size", DownloadColumnId.Size, false, SelectSort));
        SortOptions.Add(new SortOptionViewModel("Status", DownloadColumnId.Status, true, SelectSort));
        SortOptions.Add(new SortOptionViewModel("Speed", DownloadColumnId.Speed, false, SelectSort));
        SyncSortOptions();
    }

    [RelayCommand]
    private void ClearFilters()
    {
        SearchText = string.Empty;
        SelectStatus(StatusOptions[0]);
        SelectType(TypeOptions[0]);
    }

    private void SelectStatus(FilterOptionViewModel option)
    {
        StatusFilter = (StatusGroup)option.Value;
        foreach (var o in StatusOptions)
            o.IsSelected = ReferenceEquals(o, option);
    }

    private void SelectType(FilterOptionViewModel option)
    {
        TypeFilter = (TypeCategory)option.Value;
        foreach (var o in TypeOptions)
            o.IsSelected = ReferenceEquals(o, option);
    }

    private void SelectSort(SortOptionViewModel option) => Columns.SetSort(option.Column, option.Ascending);

    private void SyncSortOptions()
    {
        foreach (var o in SortOptions)
            o.IsSelected = o.Column == Columns.SortColumnId && o.Ascending == Columns.SortAscending;
        OnPropertyChanged(nameof(SortLabel));
    }

    partial void OnStatusFilterChanged(StatusGroup value)
    {
        _ = value;
        ApplyFilter();
    }

    partial void OnTypeFilterChanged(TypeCategory value)
    {
        _ = value;
        ApplyFilter();
    }

    partial void OnSearchTextChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(IsFiltering));
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    // ----- dialogs (each is a fresh view model; the view shows whichever is non-null) -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAddDownloadOpen))]
    [NotifyPropertyChangedFor(nameof(IsAnyDialogOpen))]
    private AddDownloadViewModel? _activeAddDownload;

    public bool IsAddDownloadOpen => ActiveAddDownload is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBulkImportOpen))]
    [NotifyPropertyChangedFor(nameof(IsAnyDialogOpen))]
    private BulkImportViewModel? _activeBulkImport;

    public bool IsBulkImportOpen => ActiveBulkImport is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemoveConfirmationOpen))]
    [NotifyPropertyChangedFor(nameof(IsAnyDialogOpen))]
    private RemoveConfirmationViewModel? _activeRemoveConfirmation;

    public bool IsRemoveConfirmationOpen => ActiveRemoveConfirmation is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCancelConfirmationOpen))]
    [NotifyPropertyChangedFor(nameof(IsAnyDialogOpen))]
    private CancelConfirmationViewModel? _activeCancelConfirmation;

    public bool IsCancelConfirmationOpen => ActiveCancelConfirmation is not null;

    /// <summary>True while any dialog is open: the content layer is blurred and dimmed behind it.</summary>
    public bool IsAnyDialogOpen => IsAddDownloadOpen || IsBulkImportOpen || IsRemoveConfirmationOpen || IsCancelConfirmationOpen;

    // ----- interrupted -----

    /// <summary>Drives the status bar's "N interrupted · Resume all" chip.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResumeAllInterruptedCommand))]
    [NotifyPropertyChangedFor(nameof(InterruptedChipText))]
    private bool _hasInterruptedDownloads;

    public string InterruptedChipText => $"{_interruptedCount} interrupted · Resume all";

    private int _interruptedCount;

    // ----- counts and the status bar -----

    [ObservableProperty]
    private string _summaryTextBase = string.Empty;

    /// <summary>Right side of the status bar: "1 running · 1 paused · 1 queued ...", or "3 of 8 selected".</summary>
    public string SummaryText
    {
        get
        {
            if (HasSelection)
                return $"{SelectedCount} of {FilteredDownloads.Count} selected";
            return SummaryTextBase;
        }
    }

    /// <summary>Appended to the summary while a filter or search hides rows ("Showing 3 of 9").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private string _filterNote = string.Empty;

    partial void OnSummaryTextBaseChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(SummaryText));
    }

    /// <summary>Total download speed: the sum over running rows. There is no upload speed (the core doesn't measure it).</summary>
    [ObservableProperty]
    private string _totalSpeedText = "0 B/s";

    public bool IsListEmpty => _allRows.Count == 0;

    public bool IsFilterEmpty => _allRows.Count > 0 && FilteredDownloads.Count == 0;

    public bool HasRows => FilteredDownloads.Count > 0;

    private void RecomputeCounts()
    {
        var counts = new Dictionary<StatusGroup, int>();
        foreach (var row in _allRows)
            counts[row.Group] = counts.GetValueOrDefault(row.Group) + 1;

        foreach (var option in StatusOptions)
        {
            var group = (StatusGroup)option.Value;
            option.Count = group == StatusGroup.All ? _allRows.Count : counts.GetValueOrDefault(group);
            if (group is StatusGroup.Interrupted or StatusGroup.Cancelled)
                option.IsVisible = option.Count > 0 || StatusFilter == group;
        }

        foreach (var option in TypeOptions)
        {
            var category = (TypeCategory)option.Value;
            option.Count = category == TypeCategory.All ? _allRows.Count : _allRows.Count(r => r.TypeCategory == category);
        }

        _interruptedCount = counts.GetValueOrDefault(StatusGroup.Interrupted);
        HasInterruptedDownloads = _interruptedCount > 0;
        OnPropertyChanged(nameof(InterruptedChipText));

        var parts = new List<string>();
        void Add(StatusGroup g, string word)
        {
            if (counts.GetValueOrDefault(g) is > 0 and var n)
                parts.Add($"{n} {word}");
        }

        Add(StatusGroup.Running, "running");
        Add(StatusGroup.Paused, "paused");
        Add(StatusGroup.Queued, "queued");
        Add(StatusGroup.Interrupted, "interrupted");
        Add(StatusGroup.Failed, "failed");
        Add(StatusGroup.Cancelled, "cancelled");
        Add(StatusGroup.Completed, "completed");
        SummaryTextBase = parts.Count == 0 ? "No downloads" : string.Join(" · ", parts);
    }

    private void RecomputeTotals()
    {
        double total = 0;
        foreach (var row in _allRows)
        {
            if (row.DisplayStatus == DownloadDisplayStatus.Running && row.SpeedBytesPerSecond is > 0)
                total += row.SpeedBytesPerSecond.Value;
        }

        TotalSpeedText = FormatHelpers.FormatBytes((long)total) + "/s";
    }

    // ----- total speed limit (status-bar chip and popover) -----

    private decimal _lastGlobalLimitMegabytes = 5m;
    private bool _syncingGlobalLimit;

    /// <summary>The popover's switch. Turning it on applies the MB/s value, off clears the limit - live, no Save.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LimitChipText))]
    private bool _globalLimitEnabled;

    /// <summary>The popover's MB/s field text (1 MB = 1,048,576 bytes; 0.1 to 10000).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GlobalLimitError))]
    [NotifyPropertyChangedFor(nameof(HasGlobalLimitError))]
    private string _globalLimitText = "5";

    public string LimitChipText => GlobalLimitEnabled && _downloadManager.GlobalSpeedLimitBytesPerSecond is { } bytes
        ? "Speed limit: " + FormatLimit(bytes)
        : "Speed limit: Off";

    /// <summary>"5 MB/s", "512 KB/s".</summary>
    public static string FormatLimit(long bytesPerSecond)
    {
        var mb = (decimal)bytesPerSecond / BytesPerMegabyte;
        return mb >= 1m
            ? mb.ToString("0.#", CultureInfo.InvariantCulture) + " MB/s"
            : Math.Round((decimal)bytesPerSecond / 1024m).ToString("0", CultureInfo.InvariantCulture) + " KB/s";
    }

    public string? GlobalLimitError => TryParseLimit(GlobalLimitText, out _)
        ? null
        : $"Enter a speed from {MinLimitMegabytes} to {MaxLimitMegabytes:0} MB/s.";

    public bool HasGlobalLimitError => GlobalLimitError is not null;

    private static bool TryParseLimit(string text, out decimal megabytes) =>
        decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out megabytes)
        && megabytes is >= MinLimitMegabytes and <= MaxLimitMegabytes;

    partial void OnGlobalLimitEnabledChanged(bool value)
    {
        _ = value;
        ApplyGlobalLimit();
    }

    partial void OnGlobalLimitTextChanged(string value)
    {
        if (GlobalLimitEnabled && TryParseLimit(value, out _))
            ApplyGlobalLimit();
    }

    /// <summary>Pushes the popover's state to the core (applies live to every running download) and persists it.
    /// An invalid MB/s value is shown inline and not applied.</summary>
    private void ApplyGlobalLimit()
    {
        if (_syncingGlobalLimit)
            return;

        long? limit = null;
        if (GlobalLimitEnabled)
        {
            if (!TryParseLimit(GlobalLimitText, out var megabytes))
                return;
            _lastGlobalLimitMegabytes = megabytes;
            limit = (long)Math.Round(megabytes * BytesPerMegabyte);
        }

        _downloadManager.SetGlobalSpeedLimit(limit);
        OnPropertyChanged(nameof(LimitChipText));
        _ = PersistSettingsAsync();
    }

    private async Task PersistSettingsAsync()
    {
        try
        {
            await DownloadSettingsStore.SaveAsync(_uiPreferences, _settings);
        }
        catch (Exception ex)
        {
            _showToast($"Could not save the speed limit: {ex.Message}");
        }
    }

    /// <summary>The core's limit changed (here, or from Settings): mirror it into the popover and the rows.</summary>
    private void OnGlobalSpeedLimitChanged(object? sender, long? limit) =>
        Dispatcher.UIThread.Post(() => SyncGlobalLimit(limit));

    private void SyncGlobalLimit(long? limit)
    {
        _syncingGlobalLimit = true;
        try
        {
            GlobalLimitEnabled = limit is not null;
            if (limit is { } bytes)
            {
                _lastGlobalLimitMegabytes = (decimal)bytes / BytesPerMegabyte;
                GlobalLimitText = _lastGlobalLimitMegabytes.ToString("0.##", CultureInfo.InvariantCulture);
            }
        }
        finally
        {
            _syncingGlobalLimit = false;
        }

        foreach (var row in _allRows)
            row.GlobalLimitBytesPerSecond = limit;
        OnPropertyChanged(nameof(LimitChipText));
    }

    // ----- construction -----

    public DownloadListViewModel(
        DownloadManager downloadManager,
        DownloadSettings settings,
        UiPreferencesRepository uiPreferences,
        LinkProbe probe,
        Action navigateToSettings,
        Func<DownloadDoubleClickAction> getDoubleClickAction,
        Action<string> showToast)
    {
        _downloadManager = downloadManager;
        _settings = settings;
        _uiPreferences = uiPreferences;
        _probe = probe;
        _navigateToSettings = navigateToSettings;
        _getDoubleClickAction = getDoubleClickAction;
        _showToast = showToast;

        Columns = new DownloadColumnsViewModel(uiPreferences);
        Columns.SortChanged += (_, _) =>
        {
            SyncSortOptions();
            ApplyFilter();
        };
        BuildFilterMenus();

        SelectedDownloads.CollectionChanged += (_, _) =>
        {
            SelectedCount = SelectedDownloads.Count;
            RecomputeSelectAllState();
            RecomputeSelectionActions();
            RecomputeMulti();
            OnPropertyChanged(nameof(DetailRow));
            OnPropertyChanged(nameof(IsDetailOpen));
            OnPropertyChanged(nameof(IsSingleDetail));
            OnPropertyChanged(nameof(IsMultiDetail));
        };

        _reconcileTimer = new DispatcherTimer { Interval = ReconcileInterval };
        _reconcileTimer.Tick += async (_, _) => await ReconcileAsync();
        _reconcileTimer.Start();

        _searchDebounceTimer = new DispatcherTimer { Interval = SearchDebounceInterval };
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            ApplyFilter();
        };

        downloadManager.GlobalSpeedLimitChanged += OnGlobalSpeedLimitChanged;
        SyncGlobalLimit(downloadManager.GlobalSpeedLimitBytesPerSecond);
        RecomputeCounts();

        _ = ReconcileAsync();
    }

    // ----- IDownloadRowHost -----

    public DownloadDoubleClickAction DoubleClickAction => _getDoubleClickAction();

    public void ShowToast(string message) => _showToast(message);

    [RelayCommand]
    private void OpenSettings() => _navigateToSettings();

    /// <summary>Status-bar chip "N interrupted · Resume all": bulk-resumes every row currently showing as Interrupted -
    /// the same DownloadManager method <see cref="DownloadSettings.AutoResumeDownloadsOnStartup"/> triggers at startup.</summary>
    [RelayCommand(CanExecute = nameof(HasInterruptedDownloads))]
    private Task ResumeAllInterrupted() => _downloadManager.ResumeAllInterruptedAsync();

    // ----- selection mode actions -----

    [ObservableProperty]
    private bool _canPauseSelection;

    [ObservableProperty]
    private bool _canResumeSelection;

    private void RecomputeSelectionActions()
    {
        CanPauseSelection = SelectedDownloads.Any(r => r.CanPause);
        CanResumeSelection = SelectedDownloads.Any(r => r.CanResume);
    }

    [RelayCommand]
    private async Task PauseSelection()
    {
        foreach (var row in SelectedDownloads.Where(r => r.CanPause).ToList())
            await row.PauseCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task ResumeSelection()
    {
        foreach (var row in SelectedDownloads.Where(r => r.CanResume).ToList())
            await row.ResumeCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void OpenFolderSelection()
    {
        foreach (var row in SelectedDownloads.Take(5).ToList())
            row.OpenContainingFolderCommand.Execute(null);
    }

    [RelayCommand]
    private void ClearSelection() => SelectedDownloads.Clear();

    /// <summary>Selection-mode Remove / Delete key: takes the selection out of the list, keeping files (confirmed).</summary>
    [RelayCommand]
    private void RemoveSelection()
    {
        if (SelectedDownloads.Count > 0)
            OpenRemove(SelectedDownloads.ToList(), deleteFiles: false);
    }

    /// <summary>Multi-select detail panel "Delete files": a separate, confirmed action.</summary>
    [RelayCommand]
    private void DeleteSelectionFiles()
    {
        if (SelectedDownloads.Count > 0)
            OpenRemove(SelectedDownloads.ToList(), deleteFiles: true);
    }

    public void RequestRemove(DownloadRowViewModel row) => OpenRemove(RowsFor(row), deleteFiles: false);

    public void RequestDeleteFiles(DownloadRowViewModel row) => OpenRemove(RowsFor(row), deleteFiles: true);

    /// <summary>A row's Remove / Delete files act on the whole selection when the row is part of a multi-selection.</summary>
    private List<DownloadRowViewModel> RowsFor(DownloadRowViewModel row) =>
        SelectedDownloads.Count > 1 && SelectedDownloads.Contains(row) ? SelectedDownloads.ToList() : [row];

    private void OpenRemove(List<DownloadRowViewModel> rows, bool deleteFiles)
    {
        if (ActiveRemoveConfirmation is not null || rows.Count == 0)
            return;

        ActiveRemoveConfirmation = new RemoveConfirmationViewModel(
            _downloadManager, rows, deleteFiles, OnRemoveOutcome, () => ActiveRemoveConfirmation = null);
    }

    private void OnRemoveOutcome(RemoveOutcome outcome)
    {
        RemoveRows(outcome.RemovedIds);

        // Fully successful: close. Partial failure: leave it open so its error text is visible.
        if (outcome.FailureCount == 0)
            ActiveRemoveConfirmation = null;
    }

    public void RequestCancel(DownloadRowViewModel row) =>
        ActiveCancelConfirmation = new CancelConfirmationViewModel(
            _downloadManager, row, () => ActiveCancelConfirmation = null, () => ActiveCancelConfirmation = null);

    // ----- detail panel -----

    private bool _detailDismissed;

    /// <summary>The single selected row the detail panel describes; null for none or several.</summary>
    public DownloadRowViewModel? DetailRow => SelectedDownloads.Count == 1 ? SelectedDownloads[0] : null;

    /// <summary>The panel shows for any selection and can be closed until the selection is cleared.</summary>
    public bool IsDetailOpen => SelectedDownloads.Count > 0 && !_detailDismissed;

    [RelayCommand]
    private void CloseDetail()
    {
        _detailDismissed = true;
        OnPropertyChanged(nameof(IsDetailOpen));
    }

    public bool IsSingleDetail => SelectedDownloads.Count == 1;

    public bool IsMultiDetail => SelectedDownloads.Count > 1;

    /// <summary>Which tab of the single-download detail panel is showing (0 General, 1 Progress, 2 Connections).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneralTab))]
    [NotifyPropertyChangedFor(nameof(IsProgressTab))]
    [NotifyPropertyChangedFor(nameof(IsConnectionsTab))]
    private int _detailTab;

    public bool IsGeneralTab => DetailTab == 0;
    public bool IsProgressTab => DetailTab == 1;
    public bool IsConnectionsTab => DetailTab == 2;

    [RelayCommand]
    private void SetDetailTab(string tab) => DetailTab = int.TryParse(tab, out var i) ? i : 0;

    // ----- multi-selection summary (detail panel for several downloads) -----

    [ObservableProperty] private string _multiTitle = string.Empty;
    [ObservableProperty] private string _multiNames = string.Empty;
    [ObservableProperty] private string _multiTotalSize = string.Empty;
    [ObservableProperty] private string _multiStatus = string.Empty;
    [ObservableProperty] private string _multiLocation = string.Empty;
    [ObservableProperty] private string _multiAdded = string.Empty;
    [ObservableProperty] private double _multiProgress;
    [ObservableProperty] private bool _multiAllCompleted;

    private void RecomputeMulti()
    {
        var rows = SelectedDownloads;
        if (rows.Count < 2)
            return;

        MultiTitle = $"{rows.Count} downloads selected";
        string first = rows[0].FileName, last = first;
        foreach (var row in rows)
        {
            if (StringComparer.OrdinalIgnoreCase.Compare(row.FileName, first) < 0) first = row.FileName;
            if (StringComparer.OrdinalIgnoreCase.Compare(row.FileName, last) > 0) last = row.FileName;
        }

        MultiNames = first + " – " + last;
        var total = rows.Sum(r => r.TotalBytes);
        MultiTotalSize = total > 0 ? FormatHelpers.FormatBytes(total) : "—";
        var done = rows.Sum(r => r.BytesDownloaded);
        MultiProgress = total > 0 ? done * 100.0 / total : 0;
        MultiAllCompleted = rows.All(r => r.DisplayStatus == DownloadDisplayStatus.Completed);

        MultiStatus = MultiAllCompleted
            ? "All completed"
            : string.Join(" · ", rows.GroupBy(r => r.Group).OrderBy(g => DownloadStatusMap.RankOf(g.First().DisplayStatus))
                .Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}"));

        var folders = rows.Select(r => Path.GetDirectoryName(r.DestinationPath)).Distinct().ToList();
        MultiLocation = folders.Count == 1 ? FormatHelpers.FormatFolder(folders[0]) : $"{folders.Count} folders";
        var added = rows.Max(r => r.CreatedAt).ToLocalTime();
        MultiAdded = FormatHelpers.FormatRelativeDate(added);
    }

    // ----- add / import -----

    /// <summary>Opens the Add Download dialog with a fresh view model wired to close itself (submitted or cancelled).</summary>
    [RelayCommand]
    private void AddDownload() => OpenAdd(null);

    private void OpenAdd(string? url)
    {
        if (ActiveAddDownload is not null)
            return;

        ActiveAddDownload = new AddDownloadViewModel(
            _downloadManager, _settings, _probe, OnAddDownloadSubmitted, OnAddDownloadCancelled, OnImportRequested, ManageQueues)
        {
            Url = url ?? string.Empty,
        };
    }

    /// <summary>Top bar clipboard button / dropped text: one link opens Add download prefilled, several open
    /// Import downloads. Nothing starts without confirmation.</summary>
    public void AddFromText(string? text)
    {
        var links = BulkImportParser.Parse(text);
        if (links.Count == 0)
        {
            _showToast("No download link found.");
            return;
        }

        if (links.Count == 1)
            OpenAdd(links[0].AbsoluteUri);
        else
            OnImportRequested(links, null, "clipboard");
    }

    /// <summary>"Manage queues…" in the queue picker: opens the Scheduler window (set up by the host).</summary>
    public Action? OpenScheduler { get; set; }

    private void ManageQueues() => OpenScheduler?.Invoke();

    [RelayCommand]
    private void OpenSchedulerWindow() => OpenScheduler?.Invoke();

    private void OnAddDownloadSubmitted(DownloadRecord record, DownloadHandle? handle)
    {
        AddOrUpdateRow(record, handle);
        ActiveAddDownload = null;
    }

    private void OnAddDownloadCancelled() => ActiveAddDownload = null;

    /// <summary>The import buttons found links: swap the Add dialog for the bulk-import dialog.</summary>
    private void OnImportRequested(IReadOnlyList<Uri> links, string? saveDirectory, string sourceName)
    {
        ActiveAddDownload = null;
        ActiveBulkImport = new BulkImportViewModel(
            _downloadManager,
            _settings,
            _probe,
            links,
            sourceName,
            saveDirectory ?? _settings.DefaultDownloadDirectory,
            (record, handle) => AddOrUpdateRow(record, handle),
            () => ActiveBulkImport = null,
            ManageQueues);
    }

    // ----- rows -----

    /// <summary>Inserts a freshly-started download's row immediately (Add Download flow), or
    /// refreshes an existing row in place if one with the same id is already present.</summary>
    public DownloadRowViewModel AddOrUpdateRow(DownloadRecord record, DownloadHandle? handle)
    {
        _changesOutsideRefresh++;
        if (_rowsById.TryGetValue(record.Id, out var existing))
        {
            if (handle is not null)
            {
                // AddDownloadAsync's Resume/Overwrite paths hand back a brand-new handle for this same id,
                // so any handle this row was wired to is now stale - swap it rather than leaving the row
                // frozen on the old handle's terminal state while the new download runs invisibly.
                if (existing.HasActiveHandle)
                    existing.Detach();
                existing.AttachHandle(handle);
            }
            else
            {
                existing.UpdateFromRecord(record);
            }

            return existing;
        }

        var row = AddRow(record, handle);
        ApplyFilter();
        RaiseDownloadsChanged();
        return row;
    }

    private DownloadRowViewModel AddRow(DownloadRecord record, DownloadHandle? handle)
    {
        var row = new DownloadRowViewModel(_downloadManager, Columns, record, handle, this)
        {
            GlobalLimitBytesPerSecond = _downloadManager.GlobalSpeedLimitBytesPerSecond,
        };
        row.ApplyQueue(_queues.GetValueOrDefault(record.QueueId));
        _allRows.Add(row);
        _rowsById.Add(row.Id, row);
        TrackRow(row);
        return row;
    }

    /// <summary>Snapshot of rows that are actively downloading right now (Running only), independent of the
    /// UI's current filter/search - the tray menu's per-download entries.</summary>
    public IReadOnlyList<DownloadRowViewModel> GetDownloadingDownloads() =>
        _allRows.Where(r => r.DisplayStatus == DownloadDisplayStatus.Running).ToList();

    /// <summary>Ids of the downloads transferring or starting right now; the when-finished countdown compares two
    /// snapshots to notice that a download started or resumed.</summary>
    public HashSet<Guid> GetActiveTransferIds() =>
        _allRows.Where(r => r.DisplayStatus is DownloadDisplayStatus.Running or DownloadDisplayStatus.Starting)
            .Select(r => r.Id).ToHashSet();

    /// <summary>The when-finished countdown that is running, or null; drives the status-bar chip.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCountdown))]
    private CountdownViewModel? _countdown;

    public bool HasCountdown => Countdown is not null;

    /// <summary>Drops rows from the list and unhooks their handle events.</summary>
    private void RemoveRows(IReadOnlyCollection<Guid> ids)
    {
        _changesOutsideRefresh++;
        var gone = new HashSet<DownloadRowViewModel>();
        foreach (var id in ids)
        {
            if (!_rowsById.Remove(id, out var row))
                continue;

            row.PropertyChanged -= OnRowPropertyChanged;
            row.Detach();
            row.Release();
            gone.Add(row);
        }

        if (gone.Count == 0)
            return;

        _allRows.RemoveAll(gone.Contains);
        ApplyFilter(); // takes them out of the visible rows and the selection
        RaiseDownloadsChanged();
    }

    private bool _reconcileFailed;

    /// <summary>Merges a fresh repository snapshot into <see cref="_allRows"/>: adds rows for records not
    /// yet seen, refreshes handle-less rows from their record, drops rows whose record no longer exists.
    /// Rows already driven by a live handle are left to their own events - the snapshot lags behind those.
    /// The snapshot is read in the background, because SQLite has no real async reads.</summary>
    /// <returns>The refresh that is already running, if there is one.</returns>
    internal Task ReconcileAsync() => _refresh.IsCompleted ? _refresh = RefreshAsync() : _refresh;

    private async Task RefreshAsync()
    {
        try
        {
            var changesBefore = _changesOutsideRefresh;
            var liveBefore = _allRows.Where(r => _downloadManager.GetActiveHandle(r.Id) is not null).Select(r => r.Id).ToHashSet();
            var (records, queues) = await Task.Run(async () =>
                (await _downloadManager.GetAllDownloadsAsync(), await _downloadManager.GetQueuesAsync()));

            // Something was added, removed or changed status while the snapshot was being read: merging it could
            // undo that until the next refresh, so leave it to the next one.
            if (_disposed || changesBefore != _changesOutsideRefresh)
                return;

            _queues = queues.ToDictionary(q => q.Id);
            Batch(() => MergeSnapshot(records, liveBefore));
            RecomputeTotals();
            _reconcileFailed = false;
        }
        catch (Exception ex) when (RecoverableErrors.Matches(ex))
        {
            // This runs every second, so a lasting problem is logged and shown once, not on every tick.
            if (!_reconcileFailed)
            {
                Log.Error(ex, "Refreshing the download list failed; trying again every second");
                _showToast($"Couldn't refresh the list: {ex.GetBaseException().Message}");
            }
            _reconcileFailed = true;
        }
    }

    private void MergeSnapshot(IReadOnlyList<DownloadRecord> records, HashSet<Guid> liveBefore)
    {
        var recordIds = records.Select(r => r.Id).ToHashSet();
        var removed = _allRows.Where(r => !recordIds.Contains(r.Id)).Select(r => r.Id).ToList();
        if (removed.Count > 0)
            RemoveRows(removed);

        foreach (var record in records)
        {
            var handle = _downloadManager.GetActiveHandle(record.Id);
            if (!_rowsById.TryGetValue(record.Id, out var existing))
            {
                AddRow(record, handle);
                _filterChangedInBatch = _downloadsChangedInBatch = true;
                continue;
            }

            existing.ApplyQueue(_queues.GetValueOrDefault(record.QueueId));
            existing.ApplyAutoRetry(_downloadManager.GetTimeUntilAutoRetry(record.Id));
            if (!existing.HasActiveHandle && handle is not null)
                existing.AttachHandle(handle);
            else if (existing.HasActiveHandle || !liveBefore.Contains(record.Id))
                existing.UpdateFromRecord(record);
            // else: the transfer ended while the snapshot was being read, so the record may still say Running.
        }
    }

    // ----- filtering and ordering -----

    private void ApplyFilter()
    {
        if (_batching)
        {
            _filterChangedInBatch = true;
            return;
        }

        var search = SearchText.Trim();
        var matches = _allRows.Where(r => MatchesFilters(r, search)).ToList();
        SortMatches(matches);

        // Selection only ever covers what's on screen - a row filtered out drops out of the selection too,
        // so Delete and the bulk actions never act on hidden rows. Done before the rows go and in one change:
        // otherwise the list control deselects them one by one, each time re-running the selection summary.
        var visible = new HashSet<DownloadRowViewModel>(matches);
        if (SelectedDownloads.Any(r => !visible.Contains(r)))
            SelectedDownloads.ReplaceAll(SelectedDownloads.Where(visible.Contains).ToList());

        var staying = FilteredDownloads.Where(visible.Contains).ToList();
        if (FilteredDownloads.Count - staying.Count + CountRowChanges(staying, matches) > MaxRowChanges)
            ReplaceVisibleRows(matches);
        else
            UpdateVisibleRows(matches, visible);

        FilterNote = IsFiltering ? $"Showing {FilteredDownloads.Count} of {_allRows.Count}" : string.Empty;
        RecomputeSelectAllState();
        NotifyEmptyStates();
    }

    /// <summary>Above this many removals, inserts and moves (a new sort order, a search, the first load), one Reset is much cheaper than
    /// a change event for each: with rows selected the list control goes through the whole list per event, and
    /// sorting 3,000 rows froze the window for more than half a minute (#138).</summary>
    private const int MaxRowChanges = 20;

    /// <summary>How many inserts and moves <see cref="UpdateVisibleRows"/> would make to turn <paramref name="shown"/>
    /// into <paramref name="wanted"/>. Every shown row is also a wanted one.</summary>
    internal static int CountRowChanges<T>(IReadOnlyList<T> shown, IReadOnlyList<T> wanted) where T : class
    {
        var placed = new HashSet<T>();
        var changes = 0;
        var next = 0;
        foreach (var row in wanted)
        {
            while (next < shown.Count && placed.Contains(shown[next]))
                next++;

            if (next < shown.Count && shown[next] == row)
            {
                next++;
            }
            else
            {
                changes++;
                placed.Add(row);
            }
        }

        return changes;
    }

    private void UpdateVisibleRows(List<DownloadRowViewModel> matches, HashSet<DownloadRowViewModel> visible)
    {
        for (var i = FilteredDownloads.Count - 1; i >= 0; i--)
        {
            if (!visible.Contains(FilteredDownloads[i]))
                FilteredDownloads.RemoveAt(i);
        }

        var shown = new HashSet<DownloadRowViewModel>(FilteredDownloads);
        for (var i = 0; i < matches.Count; i++)
        {
            if (i < FilteredDownloads.Count && FilteredDownloads[i] == matches[i])
                continue;

            if (shown.Contains(matches[i]))
                FilteredDownloads.Move(FilteredDownloads.IndexOf(matches[i]), i);
            else
                FilteredDownloads.Insert(i, matches[i]);
        }
    }

    /// <summary>The list control drops its selection on a Reset, so it is put back afterwards.</summary>
    private void ReplaceVisibleRows(List<DownloadRowViewModel> matches)
    {
        var selected = SelectedDownloads.ToList();
        var detailDismissed = _detailDismissed;

        FilteredDownloads.ReplaceAll(matches);

        if (selected.Count > 0 && SelectedDownloads.Count != selected.Count)
        {
            SelectedDownloads.ReplaceAll(selected);
            _detailDismissed = detailDismissed;
            OnPropertyChanged(nameof(IsDetailOpen));
        }
    }

    private void NotifyEmptyStates()
    {
        OnPropertyChanged(nameof(IsListEmpty));
        OnPropertyChanged(nameof(IsFilterEmpty));
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(SummaryText));
    }

    private bool MatchesFilters(DownloadRowViewModel row, string search) =>
        (StatusFilter == StatusGroup.All || row.Group == StatusFilter)
        && (TypeFilter == TypeCategory.All || row.TypeCategory == TypeFilter)
        && MatchesSearch(row, search);

    partial void OnSelectAllStateChanged(bool? value)
    {
        if (_syncingSelectAll)
            return;

        if (value == true)
        {
            // One Reset instead of a change event per row (see SelectionCollection).
            SelectedDownloads.ReplaceAll(FilteredDownloads);
        }
        else
        {
            SelectedDownloads.Clear();
        }
    }

    private void RecomputeSelectAllState()
    {
        _syncingSelectAll = true;
        try
        {
            var selectedVisible = 0;
            if (SelectedDownloads.Count > 0)
            {
                var selected = new HashSet<DownloadRowViewModel>(SelectedDownloads);
                foreach (var row in FilteredDownloads)
                    if (selected.Contains(row))
                        selectedVisible++;
            }

            SelectAllState = selectedVisible == 0
                ? false
                : selectedVisible == FilteredDownloads.Count ? true : null;
            if (SelectedDownloads.Count == 0)
                _detailDismissed = false;
        }
        finally
        {
            _syncingSelectAll = false;
        }
    }

    /// <summary>Orders <paramref name="rows"/> by the active sort column + direction. File name then id are the
    /// tie-breakers so the order is stable across ticks. Status sorts Running, Paused, Queued, Failed, Completed.</summary>
    private void SortMatches(List<DownloadRowViewModel> rows)
    {
        Comparison<DownloadRowViewModel> primary = Columns.SortColumnId switch
        {
            DownloadColumnId.Name => (a, b) => NameCompare(a, b),
            DownloadColumnId.Type => (a, b) => string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase),
            DownloadColumnId.Size => (a, b) => a.TotalBytes.CompareTo(b.TotalBytes),
            DownloadColumnId.Created => (a, b) => a.CreatedAt.CompareTo(b.CreatedAt),
            DownloadColumnId.Speed => (a, b) => Nullable.Compare(a.SpeedBytesPerSecond, b.SpeedBytesPerSecond),
            DownloadColumnId.ProgressSize => (a, b) => a.BytesDownloaded.CompareTo(b.BytesDownloaded),
            DownloadColumnId.Status => (a, b) => DownloadStatusMap.RankOf(a.DisplayStatus).CompareTo(DownloadStatusMap.RankOf(b.DisplayStatus)),
            _ => (a, b) => a.CreatedAt.CompareTo(b.CreatedAt),
        };

        var sign = Columns.SortAscending ? 1 : -1;
        rows.Sort((a, b) =>
        {
            var result = primary(a, b);
            if (result != 0)
                return sign * result;

            var tie = NameCompare(a, b);
            return tie != 0 ? tie : a.Id.CompareTo(b.Id);
        });
    }

    private static int NameCompare(DownloadRowViewModel a, DownloadRowViewModel b) =>
        string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesSearch(DownloadRowViewModel row, string search) =>
        string.IsNullOrEmpty(search)
        || row.FileName.Contains(search, StringComparison.OrdinalIgnoreCase)
        || row.SourceUrl.Contains(search, StringComparison.OrdinalIgnoreCase);

    private bool _disposed;

    public void Dispose()
    {
        _disposed = true;
        _reconcileTimer.Stop();
        _searchDebounceTimer.Stop();
        _downloadManager.GlobalSpeedLimitChanged -= OnGlobalSpeedLimitChanged;
        foreach (var row in _allRows)
        {
            row.Detach();
            row.Release();
        }
    }
}
