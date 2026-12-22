using System.Collections.ObjectModel;
using System.ComponentModel;
using AvaDM.Core;
using AvaDM.UI.Converters;
using AvaDM.UI.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaDM.UI.ViewModels;

/// <summary>
/// One row in the downloads list: a persisted download identity (id/URL/destination) plus,
/// while this download is active in the current process, the live <see cref="DownloadHandle"/>
/// driving its progress and chunk events. A row can exist without a handle (persisted-only, not
/// yet resumed this process - see <see cref="DownloadListViewModel"/>'s reconciliation) or gain
/// one later via <see cref="AttachHandle"/>.
///
/// Every handle event handler marshals back to the UI thread via
/// <see cref="Dispatcher.UIThread"/>: <see cref="DownloadHandle"/> raises its events from
/// background chunk tasks, and Avalonia bindings must only be touched from the UI thread.
///
/// The status cell (docs/DESIGN.md section 4) is described by a handful of plain properties
/// (<see cref="StatusWord"/>, <see cref="StatusDetail"/>, <see cref="ShowBar"/>, ...) so the view
/// stays free of logic; the row actions by the <c>Show...</c> booleans.
/// </summary>
public sealed partial class DownloadRowViewModel : ViewModelBase
{
    /// <summary>Trailing-cell properties (one per column type) whose value comes from this row.
    /// A change to any of them refreshes <see cref="Cells"/>.</summary>
    private static readonly HashSet<string> CellSourceProperties =
    [
        nameof(Extension), nameof(SizeText), nameof(AddedText), nameof(SpeedText), nameof(BytesText),
    ];

    private const decimal BytesPerMegabyte = 1024 * 1024;

    private readonly DownloadManager _downloadManager;
    private readonly DownloadColumnsViewModel _columns;

    /// <summary>The shared column layout; the row grid binds the Name column's width from it.</summary>
    public DownloadColumnsViewModel ColumnLayout => _columns;
    private readonly IDownloadRowHost _host;
    private DownloadHandle? _handle;
    private QueueRecord? _queue;

    public Guid Id { get; }

    /// <summary>When this download was first added, straight from its persisted record.</summary>
    public DateTime CreatedAt { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Extension))]
    [NotifyPropertyChangedFor(nameof(TypeCategory))]
    private string _fileName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderText))]
    [NotifyPropertyChangedFor(nameof(FolderPath))]
    private string _destinationPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceHost))]
    private string _sourceUrl;

    [ObservableProperty]
    private Guid _queueId;

    [ObservableProperty]
    private DateTime? _startedAtUtc;

    [ObservableProperty]
    private DateTime? _completedAtUtc;

    [ObservableProperty]
    private int? _connectionCount;

    [ObservableProperty]
    private TimeSpan _activeTime;

    [ObservableProperty]
    private DownloadState _state;

    [ObservableProperty]
    private bool _hasActiveHandle;

    [ObservableProperty]
    private long _bytesDownloaded;

    [ObservableProperty]
    private long _totalBytes;

    [ObservableProperty]
    private double? _speedBytesPerSecond;

    /// <summary>The total (global) speed limit currently in force, set by the list; used only for the
    /// "limited" tooltip on a running row.</summary>
    [ObservableProperty]
    private long? _globalLimitBytesPerSecond;

    /// <summary>Last error text for a Failed row; shown as the second status line.</summary>
    [ObservableProperty]
    private string? _lastError;

    /// <summary>Per-connection snapshots feeding the progress bars (detail panel).</summary>
    public ObservableCollection<ChunkRowViewModel> Chunks { get; } = new();

    /// <summary>Trailing-column cells for this row, in the current column order.</summary>
    public ObservableCollection<DownloadCellViewModel> Cells { get; } = new();

    public DownloadRowViewModel(
        DownloadManager downloadManager,
        DownloadColumnsViewModel columns,
        DownloadRecord record,
        DownloadHandle? handle,
        IDownloadRowHost host)
    {
        _downloadManager = downloadManager;
        _columns = columns;
        _host = host;
        Id = record.Id;
        CreatedAt = record.CreatedAt;
        _fileName = Path.GetFileName(record.DestinationPath);
        _destinationPath = record.DestinationPath;
        _sourceUrl = record.Uri;
        _state = record.State;
        _bytesDownloaded = record.BytesDownloaded;
        _totalBytes = record.TotalBytes;
        _speedLimitBytesPerSecond = record.SpeedLimitBytesPerSecond;
        _queueId = record.QueueId;
        ApplyStats(record);

        if (handle is not null)
            AttachHandle(handle);

        RebuildCells();
        _columns.LayoutChanged += OnColumnLayoutChanged;
        PropertyChanged += OnSelfPropertyChanged;
    }

    /// <summary>Detaches this row's shared-state subscriptions. Called by the list when the row leaves it,
    /// alongside <see cref="Detach"/>.</summary>
    public void Release()
    {
        _columns.LayoutChanged -= OnColumnLayoutChanged;
        PropertyChanged -= OnSelfPropertyChanged;
    }

    private void OnColumnLayoutChanged(object? sender, EventArgs e) => RebuildCells();

    private void OnSelfPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(State) or nameof(HasActiveHandle) or nameof(QueueId) or nameof(LastError):
                NotifyStatusChanged();
                break;
            case nameof(BytesDownloaded) or nameof(TotalBytes) or nameof(SpeedBytesPerSecond):
                NotifyProgressChanged();
                break;
            case nameof(GlobalLimitBytesPerSecond) or nameof(SpeedLimitBytesPerSecond):
                OnPropertyChanged(nameof(SpeedLimitTip));
                OnPropertyChanged(nameof(IsSpeedLimited));
                OnPropertyChanged(nameof(SpeedLimitText));
                break;
        }

        if (e.PropertyName is not null && CellSourceProperties.Contains(e.PropertyName))
        {
            foreach (var cell in Cells)
                cell.Refresh();
        }
    }

    private void RebuildCells()
    {
        Cells.Clear();
        foreach (var column in _columns.VisibleTrailingColumns)
            Cells.Add(new DownloadCellViewModel(column, this));
    }

    // ----- identity and plain cells -----

    /// <summary>File extension without the leading dot (e.g. "mkv"), or empty when the name has none.</summary>
    public string Extension => Path.GetExtension(FileName).TrimStart('.');

    /// <summary>Text on the file tile: the extension in uppercase, capped at four characters.</summary>
    public string TileText
    {
        get
        {
            var ext = Extension.ToUpperInvariant();
            return ext.Length == 0 ? "FILE" : ext.Length > 4 ? ext[..4] : ext;
        }
    }

    public TypeCategory TypeCategory => DownloadStatusMap.CategoryOf(Extension);

    /// <summary>The folder under the name; the user's home is shown as "~".</summary>
    public string FolderText => FormatHelpers.FormatFolder(Path.GetDirectoryName(DestinationPath));

    /// <summary>The folder's full path (no "~" shortening), for tooltips on the truncated <see cref="FolderText"/>.</summary>
    public string FolderPath => Path.GetDirectoryName(DestinationPath) ?? string.Empty;

    /// <summary>Host of the source link, for the detail panel.</summary>
    public string SourceHost
    {
        get
        {
            if (!Uri.TryCreate(SourceUrl, UriKind.Absolute, out var uri))
                return SourceUrl;
            var rest = uri.AbsolutePath.Trim('/');
            var dir = rest.Contains('/') ? rest[..rest.LastIndexOf('/')] : string.Empty;
            return dir.Length == 0 ? uri.Host : uri.Host + "/" + dir;
        }
    }

    public string SizeText => TotalBytes > 0 ? FormatHelpers.FormatBytes(TotalBytes) : "—";

    /// <summary>"Today, 22:59" (docs/DESIGN.md section 10), local time.</summary>
    public string AddedText => FormatHelpers.FormatRelativeDate(CreatedAt.ToLocalTime());

    // Clamped: a size that turns out wrong must never show as e.g. 8,705,688,857% (#94).
    public double ProgressPercent => TotalBytes > 0 ? Math.Min(100.0, BytesDownloaded * 100.0 / TotalBytes) : 0.0;

    public string PercentText => IsSizeUnknown ? string.Empty : $"{ProgressPercent:N0}%";

    public string BytesText => TotalBytes > 0
        ? $"{FormatHelpers.FormatBytes(BytesDownloaded)} / {FormatHelpers.FormatBytes(TotalBytes)}"
        : $"{FormatHelpers.FormatBytes(BytesDownloaded)} / ???";

    /// <summary>Current speed for a running download, otherwise an em dash.</summary>
    public string SpeedText => HasActiveHandle && State == DownloadState.Running && SpeedBytesPerSecond is > 0
        ? FormatHelpers.FormatSpeed(SpeedBytesPerSecond)
        : "—";

    public string TimeLeftText =>
        HasActiveHandle && State == DownloadState.Running && TotalBytes > 0
            ? FormatHelpers.FormatTimeLeft(TotalBytes - BytesDownloaded, SpeedBytesPerSecond)
            : string.Empty;

    /// <summary>"139 MB of 365.5 MB" for the detail panel.</summary>
    public string DownloadedText => TotalBytes > 0
        ? $"{FormatHelpers.FormatBytes(BytesDownloaded)} of {FormatHelpers.FormatBytes(TotalBytes)}"
        : $"{FormatHelpers.FormatBytes(BytesDownloaded)} of unknown size";

    /// <summary>"1m 12s" remaining, or an em dash.</summary>
    public string RemainingText => TimeLeftText.Length > 0 ? TimeLeftText.Replace(" left", string.Empty) : "—";

    /// <summary>The per-connection bars of the detail panel: only while a live handle drives them.</summary>
    public System.Collections.IEnumerable? DetailChunks => HasActiveHandle ? Chunks : null;

    /// <summary>Colour class of the detail bar: green when finished, grey when paused.</summary>
    public string DetailBarClass => DisplayStatus switch
    {
        DownloadDisplayStatus.Completed => "ok",
        DownloadDisplayStatus.Paused or DownloadDisplayStatus.OnHold or DownloadDisplayStatus.Interrupted => "paused",
        _ => string.Empty,
    };

    /// <summary>True while a download is running but its total size isn't known yet (no Content-Length).</summary>
    public bool IsSizeUnknown => HasActiveHandle && State == DownloadState.Running && TotalBytes <= 0;

    // ----- status -----

    public DownloadDisplayStatus DisplayStatus
    {
        get
        {
            // Queued/QueuedPaused have no live handle by design; that is not "interrupted".
            if (!HasActiveHandle && State is DownloadState.Pending or DownloadState.Running or DownloadState.Paused)
                return DownloadDisplayStatus.Interrupted;

            return State switch
            {
                DownloadState.Pending => DownloadDisplayStatus.Starting,
                DownloadState.Queued => DownloadDisplayStatus.Queued,
                DownloadState.QueuedPaused => DownloadDisplayStatus.OnHold,
                DownloadState.Running => DownloadDisplayStatus.Running,
                DownloadState.Paused => DownloadDisplayStatus.Paused,
                DownloadState.Completed => DownloadDisplayStatus.Completed,
                DownloadState.Failed => DownloadDisplayStatus.Failed,
                DownloadState.Cancelled => DownloadDisplayStatus.Cancelled,
                _ => DownloadDisplayStatus.Starting,
            };
        }
    }

    public StatusGroup Group => DownloadStatusMap.GroupOf(DisplayStatus);

    public bool IsActive => HasActiveHandle && State is DownloadState.Running or DownloadState.Paused or DownloadState.Pending;

    /// <summary>The coloured word on the status cell's first/second line.</summary>
    public string StatusWord => DisplayStatus switch
    {
        DownloadDisplayStatus.Starting => "Starting…",
        DownloadDisplayStatus.Queued => "Queued",
        DownloadDisplayStatus.OnHold => "Paused",
        DownloadDisplayStatus.Interrupted => "Interrupted",
        var other => other.ToString(),
    };

    /// <summary>Style class (Text.axaml) colouring <see cref="StatusWord"/>.</summary>
    public string StatusWordClass => DisplayStatus switch
    {
        DownloadDisplayStatus.Running or DownloadDisplayStatus.Starting => "accent",
        DownloadDisplayStatus.Paused or DownloadDisplayStatus.OnHold or DownloadDisplayStatus.Interrupted => "warn",
        DownloadDisplayStatus.Failed => "bad",
        DownloadDisplayStatus.Completed => "ok",
        DownloadDisplayStatus.Cancelled => "fg3",
        _ => "fg2",
    };

    /// <summary>Icon (key without the "Icon" prefix) before the word, when the status has one.</summary>
    public string? StatusGlyph => DisplayStatus switch
    {
        DownloadDisplayStatus.Queued when HasStartTime => "Clock",
        DownloadDisplayStatus.Interrupted => "Alert",
        DownloadDisplayStatus.Failed => "Alert",
        DownloadDisplayStatus.Cancelled => "Close",
        DownloadDisplayStatus.Completed => "Check",
        _ => null,
    };

    /// <summary>Whether a 6px bar sits on the first status line (Running, Starting, Paused).</summary>
    public bool ShowBar => DisplayStatus is DownloadDisplayStatus.Running or DownloadDisplayStatus.Starting or DownloadDisplayStatus.Paused;

    public bool BarIsIndeterminate => DisplayStatus == DownloadDisplayStatus.Starting || IsSizeUnknown;

    public bool BarIsPaused => DisplayStatus == DownloadDisplayStatus.Paused;

    /// <summary>The status cell has a bar line, and the word goes on line 2; otherwise word is line 1.</summary>
    public bool WordOnSecondLine => ShowBar;

    /// <summary>The second line next to/under the word.</summary>
    public string StatusDetail => DisplayStatus switch
    {
        DownloadDisplayStatus.Running => TimeLeftText.Length > 0 ? "· " + TimeLeftText : string.Empty,
        DownloadDisplayStatus.OnHold => "On hold in " + (_queue?.Name ?? "Main queue"),
        DownloadDisplayStatus.Queued => HasStartTime ? "Starts " + FormatStart() : "Waiting for a free slot",
        DownloadDisplayStatus.Interrupted => "Not running in this session",
        DownloadDisplayStatus.Failed when _retryText is not null => _retryText,
        DownloadDisplayStatus.Failed => string.IsNullOrEmpty(LastError) ? "Download failed" : LastError!,
        DownloadDisplayStatus.Cancelled => "Progress discarded",
        _ => string.Empty,
    };

    public bool HasStatusDetail => StatusDetail.Length > 0;

    /// <summary>For a Queued row in a run-once or timed queue: the queue's next start.</summary>
    private DateTimeOffset? NextStart =>
        _queue is { IsDefault: false } q && QueueSchedule.HasSchedule(q)
            ? QueueSchedule.NextStart(q, DateTimeOffset.UtcNow, TimeZoneInfo.Local)
            : null;

    public bool HasStartTime => NextStart is not null;

    private string FormatStart() =>
        NextStart is { } start ? FormatHelpers.FormatRelativeDate(start.LocalDateTime) : string.Empty;

    // ----- queue -----

    /// <summary>Called by the list after reading the queues, so a queued row can show its start time
    /// and the name of the queue it's held in.</summary>
    public void ApplyQueue(QueueRecord? queue)
    {
        if (Equals(_queue, queue))
            return;

        _queue = queue;
        NotifyStatusChanged();
    }

    public string QueueName => _queue?.Name ?? "Main queue";

    private string? _retryText;

    /// <summary>Called by the list's once-a-second refresh: while a failed download waits for its automatic retry,
    /// the row counts down to it.</summary>
    public void ApplyAutoRetry(TimeSpan? timeLeft)
    {
        var text = timeLeft is { } left ? FormatRetry(left) : null;
        if (text == _retryText)
            return;

        _retryText = text;
        NotifyStatusChanged();
    }

    internal static string FormatRetry(TimeSpan left)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(left.TotalSeconds));
        return seconds < 60 ? $"Retrying in {seconds} s" : $"Retrying in {seconds / 60} min {seconds % 60} s";
    }

    // ----- actions (section 4 table) -----

    public bool ShowPause => DisplayStatus is DownloadDisplayStatus.Running or DownloadDisplayStatus.Starting && CanPause;

    public bool ShowResume => DisplayStatus is DownloadDisplayStatus.Paused or DownloadDisplayStatus.OnHold
        or DownloadDisplayStatus.Interrupted or DownloadDisplayStatus.Failed or DownloadDisplayStatus.Cancelled;

    public bool ShowStartNow => DisplayStatus == DownloadDisplayStatus.Queued;

    public bool ShowCancel => DisplayStatus is DownloadDisplayStatus.Running or DownloadDisplayStatus.Starting
        or DownloadDisplayStatus.Paused or DownloadDisplayStatus.OnHold or DownloadDisplayStatus.Queued;

    public bool ShowOpenFolder => DisplayStatus is DownloadDisplayStatus.Running or DownloadDisplayStatus.Starting
        or DownloadDisplayStatus.Paused or DownloadDisplayStatus.Completed;

    public bool ShowRemove => DisplayStatus is DownloadDisplayStatus.Failed or DownloadDisplayStatus.Cancelled or DownloadDisplayStatus.Completed;

    /// <summary>Failed rows offer "Retry" (a Resume), cancelled ones "Restart" (the core deletes the
    /// working file on cancel, so it starts over), others "Resume".</summary>
    public string ResumeTip => DisplayStatus switch
    {
        DownloadDisplayStatus.Failed => "Retry",
        DownloadDisplayStatus.Cancelled => "Restart",
        _ => "Resume",
    };

    public string ResumeGlyph => DisplayStatus == DownloadDisplayStatus.Failed ? "Retry" : "Play";

    // Pause also covers a Queued row (held back from admission), which is a context-menu action.
    public bool CanPause => (HasActiveHandle && State == DownloadState.Running) || State == DownloadState.Queued;

    public bool CanResume => (HasActiveHandle && State == DownloadState.Paused)
        || State == DownloadState.QueuedPaused
        || DisplayStatus is DownloadDisplayStatus.Interrupted or DownloadDisplayStatus.Failed or DownloadDisplayStatus.Cancelled;

    public bool CanCancel => State is DownloadState.Queued or DownloadState.QueuedPaused
        || (HasActiveHandle && State is DownloadState.Running or DownloadState.Paused or DownloadState.Pending);

    public bool CanStartNow => State is DownloadState.Queued or DownloadState.QueuedPaused;

    /// <summary>Context menu "Move up/down in queue" - only for a queued row.</summary>
    public bool CanReorderInQueue => State == DownloadState.Queued;

    /// <summary>Context menu "Cancel schedule": a queued row waiting for a start time.</summary>
    public bool CanCancelSchedule => State == DownloadState.Queued && HasStartTime;

    public bool CanOpenDownload => DisplayStatus == DownloadDisplayStatus.Completed;

    /// <summary>Whether the per-download speed limit can be edited: a live download, or one waiting to start.</summary>
    public bool CanEditSpeedLimit => HasActiveHandle || State is DownloadState.Queued or DownloadState.QueuedPaused;

    private void NotifyStatusChanged()
    {
        foreach (var name in StatusProperties)
            OnPropertyChanged(name);

        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        StartNowCommand.NotifyCanExecuteChanged();
        OpenDownloadCommand.NotifyCanExecuteChanged();
        OpenFileCommand.NotifyCanExecuteChanged();
        MoveUpInQueueCommand.NotifyCanExecuteChanged();
        MoveDownInQueueCommand.NotifyCanExecuteChanged();
        CancelScheduleCommand.NotifyCanExecuteChanged();
    }

    private void NotifyProgressChanged()
    {
        foreach (var name in ProgressProperties)
            OnPropertyChanged(name);
    }

    private static readonly string[] StatusProperties =
    [
        nameof(DisplayStatus), nameof(Group), nameof(IsActive), nameof(StatusWord), nameof(StatusWordClass),
        nameof(StatusGlyph), nameof(ShowBar), nameof(BarIsIndeterminate), nameof(BarIsPaused), nameof(WordOnSecondLine),
        nameof(StatusDetail), nameof(HasStatusDetail), nameof(HasStartTime), nameof(QueueName),
        nameof(ShowPause), nameof(ShowResume), nameof(ShowStartNow), nameof(ShowCancel), nameof(ShowOpenFolder), nameof(ShowRemove),
        nameof(ResumeTip), nameof(ResumeGlyph), nameof(CanPause), nameof(CanResume), nameof(CanCancel), nameof(CanStartNow),
        nameof(CanReorderInQueue), nameof(CanCancelSchedule), nameof(CanOpenDownload), nameof(CanEditSpeedLimit),
        nameof(SpeedText), nameof(TimeLeftText), nameof(PercentText), nameof(IsSizeUnknown), nameof(SizeText),
        nameof(IsSpeedLimited), nameof(SpeedLimitTip), nameof(DownloadedText), nameof(RemainingText), nameof(DetailChunks),
        nameof(DetailBarClass), nameof(ActiveConnectionsText),
    ];

    private static readonly string[] ProgressProperties =
    [
        nameof(ProgressPercent), nameof(PercentText), nameof(BytesText), nameof(SizeText), nameof(SpeedText),
        nameof(TimeLeftText), nameof(StatusDetail), nameof(HasStatusDetail), nameof(IsSizeUnknown), nameof(BarIsIndeterminate),
        nameof(DownloadedText), nameof(RemainingText),
        nameof(IsSpeedLimited), nameof(SpeedLimitTip),
    ];

    // ----- finished-download stats (detail panel) -----

    private void ApplyStats(DownloadRecord record)
    {
        StartedAtUtc = record.StartedAtUtc;
        CompletedAtUtc = record.CompletedAtUtc;
        ConnectionCount = record.ConnectionCount;
        ActiveTime = record.ActiveTime;
        _record = record;
    }

    private DownloadRecord _record = null!;

    public string TookText => _record.Took is { } took ? FormatDuration(took) : "—";

    public string AverageSpeedText => _record.AverageSpeedBytesPerSecond is { } avg ? FormatHelpers.FormatSpeed(avg) : "—";

    private static string FormatDuration(TimeSpan span) =>
        span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m"
        : span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes}m {span.Seconds}s"
        : $"{Math.Max(1, (int)span.TotalSeconds)}s";

    // ----- handle wiring -----

    /// <summary>Wires this row to a live handle - either at construction or later, when reconciliation
    /// discovers this process now owns a handle for a previously handle-less (persisted-only) row.</summary>
    public void AttachHandle(DownloadHandle handle)
    {
        _handle = handle;
        HasActiveHandle = true;
        State = handle.State;
        LoadSpeedLimit(handle.SpeedLimitBytesPerSecond);

        // A freshly started handle is "hot" and returned before its HEAD request / .avadm-footer read
        // populated TotalBytes/Chunks. Applying that not-yet-seeded zero state would wipe what this row
        // was already showing (the "jump to empty and back" from #10), so wait for real data (Chunks
        // is populated right after HEAD regardless of whether the size is known).
        if (handle.Chunks.Count > 0)
        {
            BytesDownloaded = handle.BytesDownloaded;
            TotalBytes = handle.TotalBytes;
            SyncChunksFrom(handle.Chunks);
        }

        handle.ProgressChanged += OnProgressChanged;
        handle.ChunksChanged += OnChunksChanged;
        handle.LogMessage += OnLogMessage;
    }

    /// <summary>Unhooks any live handle's events (row dropped, or the handle finished).</summary>
    public void Detach()
    {
        if (_handle is null)
            return;

        _handle.ProgressChanged -= OnProgressChanged;
        _handle.ChunksChanged -= OnChunksChanged;
        _handle.LogMessage -= OnLogMessage;
        _handle = null;
        HasActiveHandle = false;
    }

    /// <summary>Refreshes the persisted-only fields from a fresh repository snapshot. Skipped for rows
    /// with an active handle - the handle's own events are the authoritative source while it's live.</summary>
    public void UpdateFromRecord(DownloadRecord record)
    {
        QueueId = record.QueueId;
        ApplyStats(record);
        OnPropertyChanged(nameof(TookText));
        OnPropertyChanged(nameof(AverageSpeedText));
        if (HasActiveHandle)
            return;

        State = record.State;
        BytesDownloaded = record.BytesDownloaded;
        TotalBytes = record.TotalBytes;
    }

    private void OnProgressChanged(object? sender, DownloadProgress progress)
    {
        Dispatcher.UIThread.Post(() =>
        {
            State = progress.State;
            BytesDownloaded = progress.BytesDownloaded;
            TotalBytes = progress.TotalBytes;
            SpeedBytesPerSecond = progress.SpeedBytesPerSecond;

            if (progress.State == DownloadState.Failed)
                LastError ??= "Download failed - see log for details.";

            // This handle is done. Detaching (rather than only on an explicit user action) clears
            // HasActiveHandle so the next reconciliation either picks up a replacement handle created
            // by DownloadManager's auto-retry, or falls back to the persisted record.
            if (progress.State is DownloadState.Completed or DownloadState.Failed or DownloadState.Cancelled)
                Detach();
        });
    }

    private void OnChunksChanged(object? sender, IReadOnlyList<ChunkProgress> chunks) =>
        Dispatcher.UIThread.Post(() => SyncChunksFrom(chunks));

    private void OnLogMessage(object? sender, string message) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (State == DownloadState.Failed)
                LastError = message;
            else
                _host.ShowToast(message);
        });

    /// <summary>Updates <see cref="Chunks"/> in place (matched by index) so each connection's fill animates
    /// instead of the bar rebuilding its segments on every tick.</summary>
    private void SyncChunksFrom(IReadOnlyList<ChunkProgress> snapshot)
    {
        for (var i = 0; i < snapshot.Count; i++)
        {
            if (i < Chunks.Count)
                Chunks[i].UpdateFrom(snapshot[i]);
            else
                Chunks.Add(new ChunkRowViewModel(snapshot[i]));
        }

        while (Chunks.Count > snapshot.Count)
            Chunks.RemoveAt(Chunks.Count - 1);

        OnPropertyChanged(nameof(ActiveConnectionsText));
    }

    /// <summary>"5 of 5 active" while running; the stored connection count once finished.</summary>
    public string ActiveConnectionsText
    {
        get
        {
            if (Chunks.Count > 0 && HasActiveHandle)
                return $"{Chunks.Count(c => c.IsActive)} of {Chunks.Count} active";
            return ConnectionCount is { } n ? n.ToString() : "—";
        }
    }

    // ----- commands -----

    [RelayCommand(CanExecute = nameof(CanPause))]
    private async Task Pause()
    {
        if (_handle is not null)
        {
            _handle.Pause();
            return;
        }

        // Queued, no handle yet - hold it back from admission until explicitly resumed.
        if (await _downloadManager.PauseQueuedDownloadAsync(Id))
            State = DownloadState.QueuedPaused;
    }

    [RelayCommand(CanExecute = nameof(CanResume))]
    private async Task Resume()
    {
        // Deliberately never calls _handle.Resume() directly: pausing frees this download's concurrency
        // slot, so resuming has to compete for a slot again through DownloadManager's admission gate
        // (see #25) - otherwise a paused-then-resumed download and whatever queued download took its
        // freed slot end up running together, over the configured limit. Interrupted (no handle),
        // Failed or Cancelled go through the same path: re-adding falls through to Downloader's
        // .avadm-footer resume logic and picks up from whatever was already written.
        if (_handle is not null)
            Detach();
        LastError = null;

        var result = await _downloadManager.ResumeDownloadAsync(Id);
        if (result is { Success: true, Handle: not null })
            AttachHandle(result.Handle);
        else if (result.Success)
            State = DownloadState.Queued; // admission gate had no free slot - queued instead
        else
        {
            LastError = result.Error ?? "Resume failed.";
            // Only a Failed row shows LastError; a Cancelled or Interrupted one would refuse silently.
            _host.ShowToast(LastError);
        }
    }

    /// <summary>"Start now" on a queued row: bypasses the queue's open/enabled state and cap, never the global cap.</summary>
    [RelayCommand(CanExecute = nameof(CanStartNow))]
    private async Task StartNow()
    {
        if (!await _downloadManager.StartNowAsync(Id))
            _host.ShowToast("Couldn't start this download right now.");
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _host.RequestCancel(this);

    [RelayCommand(CanExecute = nameof(CanReorderInQueue))]
    private Task MoveUpInQueue() => _downloadManager.MoveQueuedDownloadUpAsync(Id);

    [RelayCommand(CanExecute = nameof(CanReorderInQueue))]
    private Task MoveDownInQueue() => _downloadManager.MoveQueuedDownloadDownAsync(Id);

    /// <summary>Cancel schedule: puts the download back in the Main queue so it no longer waits for a start time.</summary>
    [RelayCommand(CanExecute = nameof(CanCancelSchedule))]
    private async Task CancelSchedule()
    {
        if (!await _downloadManager.MoveToQueueAsync(Id, QueueRecord.MainQueueId))
            _host.ShowToast("Couldn't cancel the schedule.");
    }

    /// <summary>Remove from the list, keeping files (confirmed by the host; acts on the selection).</summary>
    [RelayCommand]
    private void Remove() => _host.RequestRemove(this);

    /// <summary>Delete the files from disk (a separate, confirmed action).</summary>
    [RelayCommand]
    private void DeleteFiles() => _host.RequestDeleteFiles(this);

    [RelayCommand(CanExecute = nameof(CanOpenDownload))]
    private void OpenFile()
    {
        if (!FileLauncher.OpenFile(DestinationPath))
            _host.ShowToast($"Couldn't open \"{FileName}\" - it may have been moved or deleted.");
    }

    /// <summary>Double-click on a completed row, per Settings > General: open the file or its folder.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenDownload))]
    private void OpenDownload()
    {
        var opened = _host.DoubleClickAction == DownloadDoubleClickAction.OpenContainingFolder
            ? FileLauncher.OpenContainingFolder(DestinationPath)
            : FileLauncher.OpenFile(DestinationPath);

        if (!opened)
            _host.ShowToast($"Couldn't open \"{FileName}\" - it may have been moved or deleted.");
    }

    [RelayCommand]
    private void OpenContainingFolder()
    {
        if (!FileLauncher.OpenContainingFolder(DestinationPath))
            _host.ShowToast($"Couldn't open the folder for \"{FileName}\" - it may have been moved or deleted.");
    }

    [RelayCommand]
    private async Task CopyPath()
    {
        var clipboard = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime
        { MainWindow: { } window }
            ? Avalonia.Controls.TopLevel.GetTopLevel(window)?.Clipboard
            : null;
        if (clipboard is not null)
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, Path.GetDirectoryName(DestinationPath) ?? DestinationPath);
    }

    [RelayCommand]
    private async Task CopyLink()
    {
        var clipboard = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime
        { MainWindow: { } window }
            ? Avalonia.Controls.TopLevel.GetTopLevel(window)?.Clipboard
            : null;
        if (clipboard is not null)
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, SourceUrl);
    }

    // ----- per-download speed limit -----

    /// <summary>Last non-null limit the user set, in MB/s - so toggling "Limit this download" back on
    /// restores it rather than jumping to a default.</summary>
    private decimal _lastLimitMegabytes = 1m;

    /// <summary>Speed limit for this download, in bytes/sec (<c>null</c> = unlimited), saved through
    /// <see cref="DownloadManager.SetDownloadSpeedLimitAsync"/> on change, which persists it and applies it to a live handle.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedLimitUnlimited))]
    [NotifyPropertyChangedFor(nameof(SpeedLimitEnabled))]
    [NotifyPropertyChangedFor(nameof(SpeedLimitMegabytes))]
    private long? _speedLimitBytesPerSecond;

    /// <summary>"Limit: 2 MB/s" or "No limit" (detail panel stat).</summary>
    public string SpeedLimitText => SpeedLimitBytesPerSecond is { } b ? $"Limit: {FormatHelpers.FormatBytes(b)}/s" : "No limit";

    public bool SpeedLimitUnlimited => SpeedLimitBytesPerSecond is null;

    /// <summary>The "Limit this download" switch. Off clears the limit, on restores the last MB/s value.</summary>
    public bool SpeedLimitEnabled
    {
        get => SpeedLimitBytesPerSecond is not null;
        set => SpeedLimitBytesPerSecond = value
            ? (long)Math.Max(1m, Math.Round(_lastLimitMegabytes * BytesPerMegabyte))
            : null;
    }

    /// <summary>The MB/s value. Setting it while a limit is active applies immediately.</summary>
    public decimal? SpeedLimitMegabytes
    {
        get => SpeedLimitBytesPerSecond is { } bytes ? (decimal)bytes / BytesPerMegabyte : _lastLimitMegabytes;
        set
        {
            _lastLimitMegabytes = value is { } v && v > 0m ? v : 0.1m;
            if (SpeedLimitBytesPerSecond is not null)
                SpeedLimitBytesPerSecond = (long)Math.Max(1m, Math.Round(_lastLimitMegabytes * BytesPerMegabyte));
        }
    }

    /// <summary>A limit is holding this running download back (its own or the total one).</summary>
    public bool IsSpeedLimited => HasActiveHandle && State == DownloadState.Running
        && (SpeedLimitBytesPerSecond is not null || GlobalLimitBytesPerSecond is not null);

    public string SpeedLimitTip
    {
        get
        {
            var own = SpeedLimitBytesPerSecond;
            var global = GlobalLimitBytesPerSecond;
            if (own is { } o && (global is null || o <= global))
                return $"Limited to {FormatHelpers.FormatBytes(o)}/s (this download)";
            return global is not null ? "Limited by the total speed limit" : string.Empty;
        }
    }

    /// <summary>Set while the limit is being loaded from the model (record/handle) rather than edited
    /// by the user, so that load isn't written straight back.</summary>
    private bool _loadingSpeedLimit;

    /// <summary>Saves run one after another so rapid edits can't land in the database out of order.</summary>
    private Task _speedLimitSaves = Task.CompletedTask;

    private void LoadSpeedLimit(long? value)
    {
        _loadingSpeedLimit = true;
        try { SpeedLimitBytesPerSecond = value; }
        finally { _loadingSpeedLimit = false; }
    }

    partial void OnSpeedLimitBytesPerSecondChanged(long? value)
    {
        if (value is { } bytes)
            _lastLimitMegabytes = (decimal)bytes / BytesPerMegabyte;

        if (_loadingSpeedLimit)
            return;

        _speedLimitSaves = _speedLimitSaves.ContinueWith(
            async _ =>
            {
                try
                {
                    await _downloadManager.SetDownloadSpeedLimitAsync(Id, value);
                }
                catch (Exception ex)
                {
                    Dispatcher.UIThread.Post(() => _host.ShowToast($"Could not save the speed limit: {ex.Message}"));
                }
            },
            TaskScheduler.Default).Unwrap();
    }
}
