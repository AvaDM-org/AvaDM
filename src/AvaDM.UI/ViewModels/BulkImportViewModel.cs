using System.Collections.ObjectModel;
using System.IO;
using AvaDM.Core;
using AvaDM.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace AvaDM.UI.ViewModels;

/// <summary>One link in the bulk-import list: a checkbox plus, after a failed start, why.</summary>
public sealed partial class BulkImportItemViewModel : ObservableObject
{
    public Uri Uri { get; }

    public string Url => Uri.AbsoluteUri;

    /// <summary>The name the file will get, shown middle-truncated: guessed from the link, then replaced by the
    /// server's own name (Content-Disposition or a redirect) once the probe finds one.</summary>
    [ObservableProperty]
    private string _fileName;

    public string Host => Uri.Host;

    [ObservableProperty]
    private bool _isSelected = true;

    /// <summary>False for a link the probe found unusable: unticked, disabled and marked in Bad.</summary>
    [ObservableProperty]
    private bool _isAvailable = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    /// <summary>"365.5 MB" once probed, "Checking…" while it runs.</summary>
    [ObservableProperty]
    private string _sizeText = "Checking…";

    public BulkImportItemViewModel(Uri uri)
    {
        Uri = uri;
        _fileName = Downloader.SuggestFileName(uri);
    }
}

/// <summary>
/// Overlay for importing many links at once (issue #32), opened from the advanced-add dialog's
/// "import from clipboard / file" buttons. Lists the parsed links with a checkbox each, plus one
/// editable destination folder shared by the batch, the same Start block as Add download (now, a queue, or Run once)
/// and, under Advanced options, one connection count for every link. Starting adds every selected link through
/// <see cref="DownloadManager.AddDownloadAsync"/> - or, for Run once, one
/// <see cref="DownloadManager.ScheduleDownloadsAsync"/> call that puts them all in a single one-time queue - so the
/// concurrency limit decides which start now and which queue.
///
/// Links that were added leave the list; ones that couldn't be (typically an existing
/// <c>(URL, destination)</c> download) stay with an error so the user can untick them or change the
/// folder and try again. The dialog closes once every ticked link has been added; unticked links
/// are simply dropped.
/// </summary>
public sealed partial class BulkImportViewModel : ViewModelBase, IDisposable
{
    private readonly DownloadManager _downloadManager;
    private readonly DownloadSettings _settings;
    private readonly LinkProbe _probe;
    private readonly Action<DownloadRecord, DownloadHandle?> _onAdded;
    private readonly Action _onClosed;
    private readonly CancellationTokenSource _probeCts = new();

    /// <summary>"Found 12 links in your clipboard".</summary>
    public string Header { get; }

    public ObservableCollection<BulkImportItemViewModel> Items { get; }

    [ObservableProperty]
    private string _saveDirectory;

    /// <summary>Start now / Add to queue and the queue picker, shared with Add download.</summary>
    public StartOptionsViewModel StartOptions { get; }

    [ObservableProperty]
    private bool _isAdvancedExpanded;

    /// <summary>Connections per download, for every ticked link.</summary>
    [ObservableProperty]
    private double _connections;

    [RelayCommand]
    private void ToggleAdvanced() => IsAdvancedExpanded = !IsAdvancedExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedCount))]
    [NotifyPropertyChangedFor(nameof(SelectionSummary))]
    [NotifyPropertyChangedFor(nameof(StartButtonText))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private int _selectionRevision;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public int SelectedCount => Items.Count(i => i.IsSelected);

    public string SelectionSummary => $"{SelectedCount} of {Items.Count} selected";

    public string StartButtonText => StartOptions.IsQueueMode
        ? (SelectedCount == 1 ? "Add 1 to queue" : $"Add {SelectedCount} to queue")
        : (SelectedCount == 1 ? "Start 1 download" : $"Start {SelectedCount} downloads");

    public BulkImportViewModel(
        DownloadManager downloadManager,
        DownloadSettings settings,
        LinkProbe probe,
        IEnumerable<Uri> links,
        string sourceName,
        string saveDirectory,
        Action<DownloadRecord, DownloadHandle?> onAdded,
        Action onClosed,
        Action? onManageQueues = null)
    {
        _downloadManager = downloadManager;
        _settings = settings;
        _probe = probe;
        _onAdded = onAdded;
        _onClosed = onClosed;
        _saveDirectory = saveDirectory;
        _connections = settings.DefaultChunkCount;
        StartOptions = new StartOptionsViewModel(downloadManager, onManageQueues);
        StartOptions.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StartOptionsViewModel.IsQueueMode))
                OnPropertyChanged(nameof(StartButtonText));
        };

        Items = new ObservableCollection<BulkImportItemViewModel>(links.Select(l => new BulkImportItemViewModel(l)));
        foreach (var item in Items)
            item.PropertyChanged += OnItemPropertyChanged;

        Header = $"Found {Items.Count} link{(Items.Count == 1 ? string.Empty : "s")} in your {sourceName}";
        _ = ProbeAllAsync();
    }

    /// <summary>Checks every link (four at a time): host answered, size, or why it's unusable ("Link expired (404)").
    /// Unusable links are unticked and disabled. A probe that fails for a transient reason just leaves the link as is.</summary>
    private async Task ProbeAllAsync()
    {
        using var gate = new SemaphoreSlim(4);
        var tasks = Items.Select(async item =>
        {
            await gate.WaitAsync(_probeCts.Token);
            try
            {
                var result = await _probe.ProbeAsync(item.Uri, _probeCts.Token);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (result.Ok)
                    {
                        item.SizeText = result.Size is { } size ? Converters.FormatHelpers.FormatBytes(size) : "Unknown size";
                        if (result.FileName is { } serverName)
                            item.FileName = serverName;
                    }
                    else if (result.StatusCode is not null)
                    {
                        item.IsAvailable = false;
                        item.IsSelected = false;
                        item.Error = result.Summary;
                        item.SizeText = string.Empty;
                    }
                    else
                    {
                        item.SizeText = string.Empty;
                    }
                });
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                gate.Release();
            }
        });

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose() => _probeCts.Cancel();

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BulkImportItemViewModel.IsSelected))
            SelectionRevision++;
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var item in Items.Where(i => i.IsAvailable))
            item.IsSelected = true;
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var item in Items)
            item.IsSelected = false;
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        ErrorMessage = null;

        var directory = SaveDirectory.Trim();
        if (directory.Length == 0)
        {
            ErrorMessage = "Choose a folder to save the downloads to.";
            return;
        }

        if (directory.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            ErrorMessage = "The download folder contains characters that aren't allowed in a path.";
            return;
        }

        if (StartOptions.ValidateRunOnceTime() is { } timeError)
        {
            ErrorMessage = timeError;
            return;
        }

        IsBusy = true;
        try
        {
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var failures = 0;

            var chunkCount = (int)Connections;
            var options = chunkCount == _settings.DefaultChunkCount ? null : new DownloadOptions { ChunkCount = chunkCount };

            var batch = Items.Where(i => i.IsSelected).ToList();
            var destinations = new List<string>(batch.Count);
            foreach (var item in batch)
            {
                item.Error = null;
                destinations.Add(await FreeDestinationAsync(_downloadManager, item.Uri, directory, item.FileName, usedNames));
            }

            // Run once: one one-time queue holds the whole batch. Otherwise each link is added on its own, to the chosen queue or straight away.
            IReadOnlyList<AddDownloadResult> results;
            if (StartOptions.RunOnceStartLocal is { } startLocal)
            {
                results = await _downloadManager.ScheduleDownloadsAsync(
                    batch.Select((item, n) => new ScheduledDownload(item.Uri, destinations[n], options)).ToList(),
                    startLocal.ToUniversalTime());
            }
            else
            {
                var added = new List<AddDownloadResult>(batch.Count);
                for (var n = 0; n < batch.Count; n++)
                    added.Add(await _downloadManager.AddDownloadAsync(batch[n].Uri, destinations[n], options, null, StartOptions.QueueId));
                results = added;
            }

            for (var n = 0; n < batch.Count; n++)
            {
                var item = batch[n];
                var result = results[n];
                if (!result.Success)
                {
                    failures++;
                    item.Error = result.Conflict?.HasConflict == true
                        ? "Already in your downloads for this folder."
                        : result.Error ?? "Could not start the download.";
                    continue;
                }

                var record = await _downloadManager.GetDownloadAsync(result.Id!.Value);
                if (record is not null)
                    _onAdded(record, result.Handle);

                item.PropertyChanged -= OnItemPropertyChanged;
                Items.Remove(item);
            }

            SelectionRevision++;

            if (failures == 0)
            {
                Dispose();
                _onClosed();
            }
            else if (failures > 0)
                ErrorMessage = $"{failures} link{(failures == 1 ? " was" : "s were")} not added. Untick {(failures == 1 ? "it" : "them")} or change the folder and try again.";
        }
        catch (Exception ex) when (RecoverableErrors.Matches(ex))
        {
            Log.Error(ex, "Importing downloads failed");
            ErrorMessage = $"Couldn't add the downloads: {ex.GetBaseException().Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        Dispose();
        _onClosed();
    }

    private bool CanStart() => !IsBusy && SelectedCount > 0;

    /// <summary>Where to save one link of the batch: its file name, numbered when an earlier link of the batch, another
    /// download or a file on disk already has it. The same link already saved there keeps its name, so adding it is
    /// refused as a duplicate instead of downloading it twice.</summary>
    internal static async Task<string> FreeDestinationAsync(
        DownloadManager downloadManager, Uri uri, string directory, string fileName, HashSet<string> usedNames)
    {
        while (true)
        {
            var destination = Path.Combine(directory, UniqueFileName(fileName, usedNames));
            if (!(await downloadManager.CheckConflictAsync(uri, destination)).DestinationTaken)
                return destination;
        }
    }

    /// <summary>The link's file name, with a <c>" (2)"</c>-style suffix when an earlier link in this batch
    /// already took it - two links that both end in <c>download.zip</c> would otherwise write to the same file.</summary>
    private static string UniqueFileName(string name, HashSet<string> usedNames)
    {
        if (usedNames.Add(name))
            return name;

        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var n = 2; ; n++)
        {
            var candidate = $"{stem} ({n}){extension}";
            if (usedNames.Add(candidate))
                return candidate;
        }
    }
}
