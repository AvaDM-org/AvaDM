using System.Collections.ObjectModel;
using System.Globalization;
using AvaDM.Core;
using AvaDM.UI.Converters;
using AvaDM.UI.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace AvaDM.UI.ViewModels;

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

    // ----- Start: now / queue (shared with Import downloads) -----

    public StartOptionsViewModel StartOptions { get; }

    public string SubmitButtonText => StartOptions.IsQueueMode ? "Add to queue" : "Start download";

    // ----- Advanced -----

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

    /// <summary>Resume is offered only when the same link is already in the list.</summary>
    [ObservableProperty]
    private bool _canResumeConflict;

    /// <summary>Overwrite is not offered while another download is still saving to the file.</summary>
    [ObservableProperty]
    private bool _canOverwriteConflict;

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
        StartOptions = new StartOptionsViewModel(downloadManager, onManageQueues);
        StartOptions.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StartOptionsViewModel.IsQueueMode))
                OnPropertyChanged(nameof(SubmitButtonText));
        };
        _connections = settings.DefaultChunkCount;
        _saveDirectory = settings.DefaultDownloadDirectory;

        _probeTimer = new DispatcherTimer { Interval = ProbeDelay };
        _probeTimer.Tick += (_, _) =>
        {
            _probeTimer.Stop();
            _ = RunProbeAsync();
        };

        UpdateFreeSpace();
    }

    public void Dispose()
    {
        _probeTimer.Stop();
        _probeCts?.Cancel();
        _probeCts?.Dispose();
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

            // The server's own name (Content-Disposition or a redirect) beats the one guessed from the link, but
            // only while the user hasn't taken the field over.
            if (result.FileName is { } serverName && (string.IsNullOrEmpty(FileName) || FileName == _autoFilledName))
            {
                _autoFilledName = serverName;
                FileName = serverName;
            }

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

        if (StartOptions.ValidateRunOnceTime() is { } timeError)
        {
            ErrorMessage = timeError;
            return;
        }

        var chunkCount = (int)Connections;
        _pendingUri = uri;
        _pendingDestination = destination;
        _pendingOptions = new DownloadOptions
        {
            ChunkCount = chunkCount == _settings.DefaultChunkCount ? null : chunkCount,
            InitialSpeedLimitBytesPerSecond = limit,
        };

        await RunGuardedAsync(async () =>
        {
            var conflict = await _downloadManager.CheckConflictAsync(uri, destination);
            if (conflict.HasConflict)
                await ShowConflictAsync(conflict, destination);
            else
                await CompleteAddAsync(resolution: null);
        });
    }

    [RelayCommand(CanExecute = nameof(CanResolveConflict))]
    private async Task ResolveResume() => await RunGuardedAsync(() => CompleteAddAsync(new ConflictResolution.Resume()));

    [RelayCommand(CanExecute = nameof(CanResolveConflict))]
    private async Task ResolveOverwrite() => await RunGuardedAsync(() => CompleteAddAsync(new ConflictResolution.Overwrite()));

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

            // The name wasn't edited: use the free one the conflict message offered.
            destination = rebuilt == _pendingDestination ? _freeDestination ?? rebuilt : rebuilt;
        }

        _pendingDestination = destination;
        await RunGuardedAsync(() => CompleteAddAsync(new ConflictResolution.RenameDestination(destination)));
    }

    private string? _freeDestination;

    /// <summary>Fills the conflict panel: what is in the way, which choices make sense, and the name Rename will use
    /// unless the user types another one.</summary>
    private async Task ShowConflictAsync(ConflictCheckResult conflict, string destination)
    {
        _freeDestination = await _downloadManager.FindFreeDestinationAsync(_pendingUri!, destination);
        CanResumeConflict = conflict.CanResume;
        CanOverwriteConflict = conflict.CanOverwrite;
        ConflictMessage = DescribeConflict(conflict, destination)
            + $" Rename saves this one as \"{Path.GetFileName(_freeDestination)}\", or the name you type above.";
        HasConflict = true;
    }

    internal static string DescribeConflict(ConflictCheckResult conflict, string destination)
    {
        var existing = conflict.ExistingRecord;
        if (conflict.DestinationTaken || existing is null)
            return conflict.CanOverwrite
                ? $"The file \"{destination}\" already exists."
                : $"Another download is already saving to \"{destination}\".";

        var total = existing.TotalBytes > 0 ? FormatHelpers.FormatBytes(existing.TotalBytes) : "unknown size";
        return $"A download to \"{existing.DestinationPath}\" already exists ({existing.State}, {FormatHelpers.FormatBytes(existing.BytesDownloaded)} of {total} downloaded).";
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

    /// <summary>Keeps the dialog busy while <paramref name="action"/> runs. A disk or database error is shown in the
    /// dialog, which stays open and usable, instead of ending the app.</summary>
    private async Task RunGuardedAsync(Func<Task> action)
    {
        IsBusy = true;
        try
        {
            await action();
        }
        catch (Exception ex) when (RecoverableErrors.Matches(ex))
        {
            Log.Error(ex, "Adding a download failed");
            ErrorMessage = $"Couldn't add the download: {ex.GetBaseException().Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CompleteAddAsync(ConflictResolution? resolution)
    {
        HasConflict = false;
        AddDownloadResult result;
        if (StartOptions.RunOnceStartLocal is { } start)
        {
            // Run once: a one-time queue named after the file holds this download until its start time.
            result = await _downloadManager.ScheduleDownloadAsync(
                _pendingUri!, _pendingDestination, start.ToUniversalTime(), _pendingOptions, resolution);
        }
        else
        {
            var queueId = StartOptions.QueueId;
            result = await _downloadManager.AddDownloadAsync(_pendingUri!, _pendingDestination, _pendingOptions, resolution, queueId);
        }

        if (!result.Success)
        {
            if (result.Conflict?.HasConflict == true)
            {
                // Rename landed on another existing destination - surface it as a fresh conflict rather than a plain error.
                await ShowConflictAsync(result.Conflict, _pendingDestination!);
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
