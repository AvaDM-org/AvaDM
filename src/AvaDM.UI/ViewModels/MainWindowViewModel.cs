using System.Collections.ObjectModel;
using AvaDM.Core;
using AvaDM.UI.Services;
using AvaDM.UI.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaDM.UI.ViewModels;

/// <summary>
/// Shell view model: owns which page is on screen and is the composition root for the two page
/// view models (constructed here, not passed in, so each can be handed a navigate-back callback
/// that closes over this instance's own command methods). Per docs/DESIGN.md this is
/// a single window with no persistent app-chrome nav bar - the Downloads page's own toolbar
/// carries a "Settings" entry point, and the Settings page carries its own way back, both wired
/// through the callbacks below. MainWindow.axaml just swaps <see cref="CurrentPageViewModel"/>
/// through a ContentControl + DataTemplates - no navigation framework, per the plan.
///
/// Toasts also live here rather than on <see cref="DownloadListViewModel"/>: an update-available
/// toast (see <see cref="ShowUpdateAvailableToast"/>) can fire from a startup check while either
/// page is on screen, and MainWindow.axaml renders the overlay above whichever page is current.
/// </summary>
public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly DownloadListViewModel _downloadListViewModel;
    private readonly SettingsViewModel _settingsViewModel;

    [ObservableProperty]
    private ViewModelBase _currentPageViewModel;

    // ----- drag and drop overlay (docs/DESIGN.md section 4) -----

    /// <summary>A drag is over the window: the content is blurred and the dashed overlay shows.</summary>
    [ObservableProperty]
    private bool _isDropActive;

    /// <summary>The dragged item holds nothing usable: the overlay turns amber ("No link found in this item").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DropTitle))]
    [NotifyPropertyChangedFor(nameof(DropHint))]
    [NotifyPropertyChangedFor(nameof(DropPill))]
    [NotifyPropertyChangedFor(nameof(HasDropPill))]
    private bool _dropIsWarning;

    /// <summary>Number of links found while dragging; null when it can't be read during the drag.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DropPill))]
    [NotifyPropertyChangedFor(nameof(HasDropPill))]
    private int? _dropLinkCount;

    public string DropTitle => DropIsWarning ? "No link found in this item" : "Drop to add download";

    public string DropHint => DropIsWarning ? "Drag a link, text with links, or a .txt or .metalink file." : "Release to review them before anything starts";

    public string DropPill => DropLinkCount is { } n ? $"{n} link{(n == 1 ? string.Empty : "s")} found" : string.Empty;

    public bool HasDropPill => !DropIsWarning && DropLinkCount is > 0;

    /// <summary>The when-finished countdown of a queue, or null.</summary>
    [ObservableProperty]
    private CountdownViewModel? _countdown;

    partial void OnCountdownChanged(CountdownViewModel? value) => _downloadListViewModel.Countdown = value;

    private readonly DownloadManager _downloadManager;
    private readonly DownloadSettings _downloadSettings;

    /// <summary>When each queue last finished (or the launch time), so "N downloads completed" counts only this run.</summary>
    private readonly Dictionary<Guid, DateTime> _lastQueueFinishedUtc = new();
    private readonly DateTime _launchedUtc = DateTime.UtcNow;

    private readonly Action _requestAppExit;

    /// <summary>Transient toast/snackbar notifications - see <see cref="ToastViewModel"/>.</summary>
    public ObservableCollection<ToastViewModel> Toasts { get; } = new();

    public MainWindowViewModel(
        DownloadManager downloadManager,
        DownloadSettings settings,
        UiPreferencesRepository uiPreferences,
        ThemeManager themes,
        bool closeToTray,
        DownloadDoubleClickAction doubleClickAction,
        bool autoUpdateEnabled,
        bool includePrereleases,
        bool autoResumeDownloadsOnStartup,
        UpdateService updateService,
        LinkProbe linkProbe,
        Action requestAppExit)
    {
        _settingsViewModel = new SettingsViewModel(
            settings, downloadManager, uiPreferences, themes, NavigateToDownloads, closeToTray, doubleClickAction,
            autoUpdateEnabled, includePrereleases, autoResumeDownloadsOnStartup, updateService, ShowUpdateAvailableToast, requestAppExit);
        _downloadListViewModel = new DownloadListViewModel(
            downloadManager, settings, uiPreferences, linkProbe, NavigateToSettings, () => _settingsViewModel.DoubleClickAction, ShowToast);
        _currentPageViewModel = _downloadListViewModel;
        _requestAppExit = requestAppExit;
        _downloadManager = downloadManager;
        _downloadSettings = settings;
        downloadManager.QueueFinished += (_, e) =>
        {
            var since = _lastQueueFinishedUtc.GetValueOrDefault(e.Queue.Id, _launchedUtc);
            _lastQueueFinishedUtc[e.Queue.Id] = DateTime.UtcNow;

            // "Do nothing" never shows a countdown.
            if (e.Queue.WhenFinished == QueueFinishedAction.DoNothing)
                return;

            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = StartCountdownAsync(e.Queue, since));
        };
    }

#if DEBUG
    /// <summary>Debug harness (<c>--countdown shutdown|sleep|quit</c>): a countdown of a made-up "Night queue" that never runs its action.</summary>
    public void ShowDebugCountdown(QueueFinishedAction action)
    {
        var queue = new QueueRecord(Guid.NewGuid(), "Night queue", true, false, QueueDays.None, null, null, null, action, 1);
        Countdown = new CountdownViewModel(queue, 3, Math.Max(1, _downloadSettings.QueueFinishedCountdownSeconds), () => false, _ => Countdown = null, _ => { });
    }
#endif

    private async Task StartCountdownAsync(QueueRecord queue, DateTime sinceUtc)
    {
        // One countdown at a time; the first finished queue's action wins.
        if (Countdown is not null)
            return;

        var completed = 0;
        try
        {
            completed = (await _downloadManager.GetAllDownloadsAsync())
                .Count(r => r.QueueId == queue.Id && r.State == DownloadState.Completed && r.CompletedAtUtc >= sinceUtc);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Could not count the downloads a queue completed");
        }

        if (Countdown is not null)
            return;

        // A download that starts or resumes while the countdown runs means the user is not done: cancel, do nothing.
        var running = _downloadListViewModel.GetActiveTransferIds();
        Countdown = new CountdownViewModel(
            queue, completed, Math.Max(1, _downloadSettings.QueueFinishedCountdownSeconds),
            () => _downloadListViewModel.GetActiveTransferIds().Any(id => !running.Contains(id)),
            _ => Countdown = null, RunQueueFinishedAction);
    }

    private void RunQueueFinishedAction(QueueFinishedAction action)
    {
        if (action != QueueFinishedAction.QuitApp)
            PowerActions.Run(action);
        _requestAppExit();
    }

    /// <summary>Exposed so <see cref="Services.TrayIconService"/> can reach the live downloads
    /// list (for the tray menu's per-download entries) without new plumbing.</summary>
    public DownloadListViewModel DownloadListViewModel => _downloadListViewModel;

    /// <summary>Exposed so <see cref="Services.TrayIconService"/> can read the current
    /// close-to-tray setting at window-close time.</summary>
    public SettingsViewModel SettingsViewModel => _settingsViewModel;

    [RelayCommand]
    private void NavigateToDownloads() => CurrentPageViewModel = _downloadListViewModel;

    [RelayCommand]
    private void NavigateToSettings() => CurrentPageViewModel = _settingsViewModel;

    /// <summary>Public so callers outside this view model - currently just
    /// <see cref="App.OnFrameworkInitializationCompleted"/>, notifying that a second launch was
    /// redirected here - can post a toast without duplicating <see cref="ToastViewModel"/>'s
    /// wiring.</summary>
    public void ShowToast(string message) => Toasts.Add(new ToastViewModel(message, RemoveToast));

    /// <summary>Passed into <see cref="SettingsViewModel"/> as the callback for a silent startup
    /// update check that finds a new version - see that class's <c>CheckForUpdatesAsync</c>.
    /// Doesn't auto-dismiss (the user may not be looking at the moment it appears) and its
    /// "Update now" action jumps to the Settings page, where the actual download/pause/resume/
    /// cancel progress is shown, then starts the install exactly as clicking Settings' own
    /// Install Update button would.</summary>
    private void ShowUpdateAvailableToast(UpdateCheckResult update) =>
        Toasts.Add(new ToastViewModel(
            $"AvaDM {update.DisplayVersion} is ready to download",
            RemoveToast,
            actionLabel: "Update now",
            onAction: () =>
            {
                NavigateToSettings();
                _settingsViewModel.ShowAbout();
                _settingsViewModel.InstallUpdateCommand.Execute(null);
            },
            autoDismiss: false,
            title: "Update available",
            glyph: "Download"));

    private void RemoveToast(ToastViewModel toast)
    {
        toast.Dispose();
        Toasts.Remove(toast);
    }
}
