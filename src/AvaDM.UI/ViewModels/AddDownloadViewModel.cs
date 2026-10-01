using System.Collections.ObjectModel;
using System.Globalization;
using AvaDM.Core;
using AvaDM.UI.Converters;
using AvaDM.UI.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaDM.UI.ViewModels;

/// <summary>What a row of the queue picker stands for.</summary>
public enum QueueChoiceKind
{
    /// <summary>An existing named queue (Main queue or a user queue).</summary>
    Queue,

    /// <summary>A run-once preset: creates a one-time queue for this download (ScheduleDownloadAsync).</summary>
    RunOnce,

    /// <summary>"Pick date and time…".</summary>
    Custom,
}

/// <summary>One entry of the queue picker: a named queue, or a Run once preset with its date and time.</summary>
public sealed partial class QueueChoiceViewModel : ObservableObject
{
    /// <summary>Called when the row is picked; set by the dialog that owns the picker.</summary>
    public Action<QueueChoiceViewModel>? OnChosen { get; init; }

    [RelayCommand]
    private void Select() => OnChosen?.Invoke(this);

    public QueueChoiceKind Kind { get; init; }
    public Guid? QueueId { get; init; }
    public required string Name { get; init; }

    /// <summary>The grey text after the name: the schedule of a queue, or the date and time of a preset.</summary>
    public string Detail { get; init; } = string.Empty;

    public bool HasDetail => Detail.Length > 0;

    /// <summary>Local start time of a Run once preset.</summary>
    public DateTime? StartLocal { get; init; }

    /// <summary>The queue record, for the "Next run" line.</summary>
    public QueueRecord? Queue { get; init; }

    /// <summary>Label of the closed picker: "Night queue · Mon–Fri, 01:00".</summary>
    public string Summary => HasDetail ? $"{Name} · {Detail}" : Name;
}

/// <summary>
/// The Add download dialog (docs/DESIGN.md section 5). Link (probed: "name · size · Supports resume"), Save as, Save to
/// (with the free space), Start (now, or into a queue / Run once preset), collapsed Advanced options (connections,
/// "Limit this download") and an inline conflict panel. Conflict handling mirrors the console's
/// --resume/--overwrite/--rename flags.
///
/// The destination is entered as a directory plus a file name: the name is seeded from the URL
/// (<see cref="Downloader.SuggestFileName"/>) as soon as a URL is typed and stays editable. They are combined into the
/// single path the engine expects only at submit time.
/// </summary>
public sealed partial class AddDownloadViewModel : ViewModelBase, IDisposable
{
    private static readonly TimeSpan ProbeDelay = TimeSpan.FromMilliseconds(500);
    private const decimal BytesPerMegabyte = 1024 * 1024;

    private readonly DownloadManager _downloadManager;
    private readonly DownloadSettings _settings;
    private readonly LinkProbe _probe;
    private readonly Action<DownloadRecord, DownloadHandle?> _onSubmitted;
    private readonly Action _onCancelled;
    private readonly Action<IReadOnlyList<Uri>, string?, string> _onImportRequested;
    private readonly Action? _onManageQueues;
    private readonly DispatcherTimer _probeTimer;
    private CancellationTokenSource? _probeCts;
    private long? _probedSize;

    /// <summary>The file name last auto-derived from the URL. While <see cref="FileName"/> still equals this
    /// (or is empty), a URL edit is free to replace it; once the user types their own name it diverges.</summary>
    private string _autoFilledName = string.Empty;

    private Uri? _pendingUri;
    private string? _pendingDestination;
    private DownloadOptions? _pendingOptions;

    [ObservableProperty]
    private string _url = string.Empty;

    [ObservableProperty]
    private string _saveDirectory = string.Empty;

    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private bool _isAdvancedExpanded;

    // ----- Start: now / queue -----

    /// <summary>0 = Start now, 1 = Add to queue (the segmented control's selected index).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQueueMode))]
    [NotifyPropertyChangedFor(nameof(SubmitButtonText))]
    [NotifyPropertyChangedFor(nameof(NextRunText))]
    private int _startModeIndex;

    public bool IsQueueMode => StartModeIndex == 1;

    public string SubmitButtonText => IsQueueMode ? "Add to queue" : "Start download";

    public ObservableCollection<QueueChoiceViewModel> Queues { get; } = new();

    public ObservableCollection<QueueChoiceViewModel> RunOncePresets { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NextRunText))]
    [NotifyPropertyChangedFor(nameof(PickerSummary))]
    private QueueChoiceViewModel? _selectedChoice;

    public string PickerSummary => SelectedChoice?.Summary ?? "Main queue";

    /// <summary>Local date picked with "Pick date and time…" (the popover's calendar).</summary>
    [ObservableProperty]
    private DateTimeOffset? _pickedDate = DateTimeOffset.Now.AddHours(1);

    /// <summary>Hours and minutes of the picked time, edited with steppers.</summary>
    [ObservableProperty]
    private double _pickedHour = DateTime.Now.AddHours(1).Hour;

    [ObservableProperty]
    private double _pickedMinute = 0;

    /// <summary>"Next run: Wed, Sep 30 at 01:00 · AvaDM has to be running", or when it starts.</summary>
    public string NextRunText
    {
        get
        {
            if (!IsQueueMode || SelectedChoice is not { } choice)
                return string.Empty;

            const string Running = "AvaDM has to be running";
            if (choice.Kind != QueueChoiceKind.Queue)
                return choice.StartLocal is { } start ? $"Starts {FormatWhen(start)} · {Running}" : string.Empty;

            if (choice.Queue is { IsDefault: true } or null)
                return "Starts as soon as a download slot is free";

            if (choice.Queue is { } q && QueueSchedule.HasSchedule(q) && QueueSchedule.NextStart(q, DateTimeOffset.UtcNow, TimeZoneInfo.Local) is { } next)
                return $"Next run: {FormatWhen(next.LocalDateTime)} · {Running}";

            return "This queue has no schedule yet. Downloads wait until it is set up.";
        }
    }

    private static string FormatWhen(DateTime local)
    {
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return local.Date == DateTime.Today ? $"today at {time}"
            : local.Date == DateTime.Today.AddDays(1) ? $"tomorrow at {time}"
            : $"{local.ToString("ddd, MMM d", CultureInfo.InvariantCulture)} at {time}";
    }

    // ----- Advanced -----

    /// <summary>The queue picker flyout is showing its date and time page ("Pick date and time…").</summary>
    [ObservableProperty]
    private bool _isPickingDate;

    [RelayCommand]
    private void StartPickingDate() => IsPickingDate = true;

    [RelayCommand]
    private void BackToQueues() => IsPickingDate = false;

    [ObservableProperty]
    private double _connections;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLimitError))]
    private bool _limitEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLimitError))]
    private string _limitText = "1";

    public bool HasLimitError => LimitEnabled && !TryParseLimit(out _);

    private bool TryParseLimit(out long bytes)
    {
        bytes = 0;
        if (!decimal.TryParse(LimitText.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var mb) || mb is < 0.1m or > 10000m)
            return false;
        bytes = (long)Math.Round(mb * BytesPerMegabyte);
        return true;
    }

    // ----- Probe and free space -----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProbe))]
    private string _probeText = string.Empty;

    /// <summary>"Checking", "Ok", "Warn", "Error" - picks the icon and colour of the probe line.</summary>
    [ObservableProperty]
    private string _probeState = "None";

    public bool HasProbe => ProbeText.Length > 0;

    [ObservableProperty]
    private string _freeSpaceText = string.Empty;

    // ----- state -----

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResolveResumeCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResolveOverwriteCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResolveRenameCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResolveResumeCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResolveOverwriteCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResolveRenameCommand))]
    private bool _hasConflict;

    [ObservableProperty]
    private string? _conflictMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public AddDownloadViewModel(
        DownloadManager downloadManager,
        DownloadSettings settings,
        LinkProbe probe,
        Action<DownloadRecord, DownloadHandle?> onSubmitted,
        Action onCancelled,
        Action<IReadOnlyList<Uri>, string?, string> onImportRequested,
        Action? onManageQueues = null)
    {
        _downloadManager = downloadManager;
        _settings = settings;
        _probe = probe;
        _onSubmitted = onSubmitted;
        _onCancelled = onCancelled;
        _onImportRequested = onImportRequested;
        _onManageQueues = onManageQueues;
        _connections = settings.DefaultChunkCount;
        _saveDirectory = settings.DefaultDownloadDirectory;

        _probeTimer = new DispatcherTimer { Interval = ProbeDelay };
        _probeTimer.Tick += (_, _) =>
        {
            _probeTimer.Stop();
            _ = RunProbeAsync();
        };

        BuildPresets();
        UpdateFreeSpace();
        _ = LoadQueuesAsync();
    }

    public void Dispose()
    {
        _probeTimer.Stop();
        _probeCts?.Cancel();
        _probeCts?.Dispose();
    }

    // ----- queue picker -----

    private async Task LoadQueuesAsync()
    {
        try
        {
            var queues = await _downloadManager.GetQueuesAsync();
            Dispatcher.UIThread.Post(() =>
            {
                Queues.Clear();
                foreach (var q in queues.Where(q => !q.IsRunOnce).OrderByDescending(q => q.IsDefault).ThenBy(q => q.SortOrder))
                {
                    Queues.Add(new QueueChoiceViewModel
                    {
                        Kind = QueueChoiceKind.Queue,
                        QueueId = q.Id,
                        Name = q.Name,
                        Detail = QueueText.Describe(q),
                        Queue = q,
                        OnChosen = ChooseQueue,
                    });
                }

                // Adding to a queue defaults to the first user queue (the Main queue starts straight away anyway).
                SelectedChoice ??= Queues.FirstOrDefault(c => c.Queue is { IsDefault: false }) ?? Queues.FirstOrDefault();
            });
        }
        catch (Exception)
        {
            // No queue list: the picker just offers the presets.
        }
    }

    private void BuildPresets()
    {
        var now = DateTime.Now;
        var inOneHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0).AddHours(1);
        var tonight = now.Date.AddHours(1);
        if (tonight <= now) tonight = tonight.AddDays(1);
        var morning = now.Date.AddDays(1).AddHours(8);

        RunOncePresets.Add(Preset("In 1 hour", inOneHour));
        RunOncePresets.Add(Preset("Tonight", tonight));
        RunOncePresets.Add(Preset("Tomorrow morning", morning));

        QueueChoiceViewModel Preset(string name, DateTime start) => new()
        {
            Kind = QueueChoiceKind.RunOnce,
            Name = name,
            Detail = start.Date == DateTime.Today
                ? $"Today, {start:HH:mm}"
                : $"{start.ToString("ddd", CultureInfo.InvariantCulture)}, {start:HH:mm}",
            StartLocal = start,
            OnChosen = ChooseQueue,
        };
    }

    private void ChooseQueue(QueueChoiceViewModel choice)
    {
        SelectedChoice = choice;
        StartModeIndex = 1;
    }

    /// <summary>"Pick date and time…" confirmed in its popover.</summary>
    [RelayCommand]
    private void ApplyPickedDateTime()
    {
        if (PickedDate is not { } date)
            return;

        var start = new DateTime(date.Year, date.Month, date.Day, (int)PickedHour, (int)PickedMinute, 0, DateTimeKind.Local);
        IsPickingDate = false;
        SelectedChoice = new QueueChoiceViewModel
        {
            Kind = QueueChoiceKind.Custom,
            Name = "Run once",
            Detail = FormatHelpers.FormatRelativeDate(start),
            StartLocal = start,
        };
        StartModeIndex = 1;
    }

    [RelayCommand]
    private void ManageQueues() => _onManageQueues?.Invoke();

    partial void OnStartModeIndexChanged(int value)
    {
        if (value == 1)
            SelectedChoice ??= Queues.FirstOrDefault(c => c.Queue is { IsDefault: false }) ?? Queues.FirstOrDefault() ?? RunOncePresets.FirstOrDefault();
    }

    // ----- link, probe, free space -----

    /// <summary>Called by the view with the text of the clipboard or a chosen file (only the view has the
    /// <c>TopLevel</c> for either). Hands the links found in it, plus the folder typed in "Save to", to the
    /// Import downloads dialog; with no links, stays here and says so.</summary>
    public void ImportLinks(string? text, string sourceName)
    {
        var links = BulkImportParser.Parse(text);
        if (links.Count == 0)
        {
            ErrorMessage = $"No download links found in the {sourceName}. Expected one http(s) link per line.";
            return;
        }

        ErrorMessage = null;
        _onImportRequested(links, string.IsNullOrWhiteSpace(SaveDirectory) ? null : SaveDirectory.Trim(), sourceName);
    }

    partial void OnUrlChanged(string value)
    {
        _probeTimer.Stop();
        _probeCts?.Cancel();
        ProbeText = string.Empty;
        ProbeState = "None";
        _probedSize = null;

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        // Only seed the name while the user hasn't taken it over.
        if (string.IsNullOrEmpty(FileName) || FileName == _autoFilledName)
        {
            _autoFilledName = Downloader.SuggestFileName(uri);
            FileName = _autoFilledName;
        }

        ProbeState = "Checking";
        ProbeText = "Checking the link…";
        _probeTimer.Start();
    }

    partial void OnSaveDirectoryChanged(string value)
    {
        _ = value;
        UpdateFreeSpace();
        UpdateSpaceWarning();
    }

    private void UpdateFreeSpace()
    {
        var directory = string.IsNullOrWhiteSpace(SaveDirectory) ? _settings.DefaultDownloadDirectory : SaveDirectory.Trim();
        FreeSpaceText = DiskSpace.GetFreeBytes(directory) is { } free ? FormatHelpers.FormatBytes(free) + " free" : string.Empty;
    }

    private async Task RunProbeAsync()
    {
        if (!Uri.TryCreate(Url.Trim(), UriKind.Absolute, out var uri))
            return;

        _probeCts?.Cancel();
        var cts = _probeCts = new CancellationTokenSource();
        ProbeResult result;
        try
        {
            result = await _probe.ProbeAsync(uri, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cts.IsCancellationRequested)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!result.Ok)
            {
                ProbeState = "Error";
                ProbeText = result.Summary;
                return;
            }

            _probedSize = result.Size;
            var name = string.IsNullOrWhiteSpace(FileName) ? Downloader.SuggestFileName(uri) : FileName.Trim();
            var parts = new List<string> { name };
            if (result.Size is { } size)
                parts.Add(FormatHelpers.FormatBytes(size));
            parts.Add(result.AcceptsRanges ? "Supports resume" : "Can't be resumed");
            ProbeText = string.Join(" · ", parts);
            ProbeState = result.AcceptsRanges ? "Ok" : "Warn";
            UpdateSpaceWarning();
        });
    }

    /// <summary>A probed size bigger than the free space turns the probe line into a warning.</summary>
    private void UpdateSpaceWarning()
    {
        if (ProbeState is not ("Ok" or "Warn") || _probedSize is not { } size)
            return;

        var directory = string.IsNullOrWhiteSpace(SaveDirectory) ? _settings.DefaultDownloadDirectory : SaveDirectory.Trim();
        if (DiskSpace.GetFreeBytes(directory) is { } free && size > free)
        {
            ProbeState = "Error";
            ProbeText = $"Not enough free space: needs {FormatHelpers.FormatBytes(size)}, {FormatHelpers.FormatBytes(free)} free";
        }
    }

    [RelayCommand]
    private void ToggleAdvanced() => IsAdvancedExpanded = !IsAdvancedExpanded;

    // ----- submit -----

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task Submit()
    {
        ErrorMessage = null;
        HasConflict = false;
        ConflictMessage = null;

        var trimmedUrl = Url.Trim();
        if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var uri))
        {
            ErrorMessage = "Enter a valid absolute URL (e.g. https://example.com/file.zip).";
            return;
        }

        var destination = BuildDestination(uri, out var destinationError);
        if (destinationError is not null)
        {
            ErrorMessage = destinationError;
            return;
        }

        long? limit = null;
        if (LimitEnabled)
        {
            if (!TryParseLimit(out var bytes))
            {
                ErrorMessage = "Enter a speed limit from 0.1 to 10000 MB/s, or switch the limit off.";
                IsAdvancedExpanded = true;
                return;
            }

            limit = bytes;
        }

        if (IsQueueMode && SelectedChoice is { Kind: not QueueChoiceKind.Queue, StartLocal: { } start } && start <= DateTime.Now)
        {
            ErrorMessage = "That time has already passed. Pick a later time.";
            return;
        }

        var chunkCount = (int)Connections;
        IsBusy = true;
        var conflict = await _downloadManager.CheckConflictAsync(uri, destination);

        _pendingUri = uri;
        _pendingDestination = destination;
        _pendingOptions = new DownloadOptions
        {
            ChunkCount = chunkCount == _settings.DefaultChunkCount ? null : chunkCount,
            InitialSpeedLimitBytesPerSecond = limit,
        };

        if (conflict.HasConflict && conflict.ExistingRecord is not null)
        {
            ConflictMessage = $"A download to \"{conflict.ExistingRecord.DestinationPath}\" already exists ({conflict.ExistingRecord.State}, {FormatHelpers.FormatBytes(conflict.ExistingRecord.BytesDownloaded)} of {(conflict.ExistingRecord.TotalBytes > 0 ? FormatHelpers.FormatBytes(conflict.ExistingRecord.TotalBytes) : "unknown size")} downloaded).";
            HasConflict = true;
            IsBusy = false;
            return;
        }

        await CompleteAddAsync(resolution: null);
    }

    [RelayCommand(CanExecute = nameof(CanResolveConflict))]
    private async Task ResolveResume() => await CompleteAddAsync(new ConflictResolution.Resume());

    [RelayCommand(CanExecute = nameof(CanResolveConflict))]
    private async Task ResolveOverwrite() => await CompleteAddAsync(new ConflictResolution.Overwrite());

    [RelayCommand(CanExecute = nameof(CanResolveConflict))]
    private async Task ResolveRename()
    {
        var destination = _pendingDestination ?? string.Empty;
        if (_pendingUri is not null)
        {
            var rebuilt = BuildDestination(_pendingUri, out var error);
            if (error is not null)
            {
                ErrorMessage = error;
                return;
            }

            destination = rebuilt;
        }

        _pendingDestination = destination;
        await CompleteAddAsync(new ConflictResolution.RenameDestination(destination));
    }

    [RelayCommand]
    private void Cancel() => _onCancelled();

    private bool CanSubmit() => !IsBusy;

    private bool CanResolveConflict() => HasConflict && !IsBusy;

    /// <summary>Combines <see cref="SaveDirectory"/> (falling back to the configured default download directory) and
    /// <see cref="FileName"/> (falling back to the URL-derived name) into the single filesystem path the engine takes.
    /// Returns <c>null</c> and sets <paramref name="error"/> when the file name isn't a plain name.</summary>
    private string BuildDestination(Uri uri, out string? error)
    {
        error = null;

        var directory = string.IsNullOrWhiteSpace(SaveDirectory)
            ? _settings.DefaultDownloadDirectory
            : SaveDirectory.Trim();

        var name = string.IsNullOrWhiteSpace(FileName)
            ? Downloader.SuggestFileName(uri)
            : FileName.Trim();

        if (name != Path.GetFileName(name))
        {
            error = "File name can't contain a folder path - set the folder in \"Save to\".";
            return null!;
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            error = "File name contains characters that aren't allowed in a file name.";
            return null!;
        }

        return Path.Combine(directory, name);
    }

    private async Task CompleteAddAsync(ConflictResolution? resolution)
    {
        IsBusy = true;
        HasConflict = false;
        AddDownloadResult result;
        if (IsQueueMode && SelectedChoice is { Kind: not QueueChoiceKind.Queue, StartLocal: { } start })
        {
            // Run once: a one-time queue named after the file holds this download until its start time.
            result = await _downloadManager.ScheduleDownloadAsync(
                _pendingUri!, _pendingDestination, start.ToUniversalTime(), _pendingOptions, resolution);
        }
        else
        {
            var queueId = IsQueueMode ? SelectedChoice?.QueueId : null;
            result = await _downloadManager.AddDownloadAsync(_pendingUri!, _pendingDestination, _pendingOptions, resolution, queueId);
        }

        IsBusy = false;

        if (!result.Success)
        {
            if (result.Conflict?.HasConflict == true)
            {
                // Rename landed on another existing destination - surface it as a fresh conflict rather than a plain error.
                HasConflict = true;
                var existing = result.Conflict.ExistingRecord;
                ConflictMessage = existing is null
                    ? "That destination is also already in use."
                    : $"\"{existing.DestinationPath}\" is also already in use ({existing.State}).";
            }
            else
            {
                ErrorMessage = result.Error ?? "Could not start the download.";
            }

            return;
        }

        var record = await _downloadManager.GetDownloadAsync(result.Id!.Value);
        if (record is null)
        {
            ErrorMessage = "Download started but its record could not be loaded.";
            return;
        }

        // result.Handle is null when the download queued instead of starting immediately - still a successful
        // add, not an error; the row shows up as Queued and gets a handle once admission starts it.
        _onSubmitted(record, result.Handle);
    }
}
