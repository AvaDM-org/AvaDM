using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaDM.Core;
using AvaDM.Core.Diagnostics;
using AvaDM.UI.Services;
using AvaDM.UI.Theming;
using AvaDM.UI.ViewModels;
using AvaDM.UI.Views;
using Serilog;

namespace AvaDM.UI;

public partial class App : Application
{
    /// <summary>Made by <see cref="AppProxy.CreateClient"/>, so everything it sends follows Settings > Network.
    /// Shared for the process lifetime, exactly like AvaDM.Console/Program.cs's single
    /// <c>HttpClient</c> - one client backs every concurrent chunk task across every download.
    /// No explicit Dispose: this lives as long as the app process does, and disposing an
    /// `HttpClient` mid-shutdown buys nothing a desktop app needs.</summary>
    private HttpClient? _httpClient;

    /// <summary>Kept as a field purely for explicit lifetime rooting - its own event
    /// subscriptions on the long-lived <see cref="TrayIcon"/>/<see cref="Window"/> instances
    /// keep it alive for the process lifetime regardless, but an unrooted local would be an easy
    /// target for "why is this here" confusion later.</summary>
    private TrayIconService? _trayIconService;
    private CountdownWindowHost? _countdownWindowHost;

    /// <summary>Applies themes from JSON at runtime (instant switching, Glass / solid fallback).</summary>
    public ThemeManager ThemeManager { get; private set; } = null!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private MainWindowViewModel? _mainWindowViewModel;

    public override void OnFrameworkInitializationCompleted()
    {
        // Registered before anything else runs, per Avalonia's documented strategy - covers
        // exceptions that escape the UI thread's message loop that AppDomain.UnhandledException
        // and TaskScheduler.UnobservedTaskException (installed in Program.Main) don't catch.
        // e.Handled is deliberately left false: this is a download manager mid-transfer, and
        // Avalonia's own docs warn that continuing after an unknown UI exception can leave the
        // app in an inconsistent state - safer to log, offer to report, and let it terminate.
        // The exception is a disk or database error: its cause is known and outside the app.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            // A cancellation is never a crash. Known source: Avalonia's Linux tray icon cancels its
            // DBus watcher task when disposed on quit and rethrows that onto the UI thread (#85);
            // an `async void` handler whose awaited work was cancelled would land here too.
            if (AppLogging.IsCancellation(e.Exception))
            {
                Log.Information(e.Exception, "Ignored a task cancellation on the UI thread");
                e.Handled = true;
                return;
            }

            // Closing would also stop every running download. Before the main view model exists there
            // is nowhere to show it and no app worth keeping, so a startup failure still ends here.
            if (RecoverableErrors.Matches(e.Exception) && _mainWindowViewModel is { } main)
            {
                Log.Error(e.Exception, "Disk or database error on the UI thread");
                main.ShowErrorToast(e.Exception.GetBaseException().Message);
                e.Handled = true;
                return;
            }

            Log.Fatal(e.Exception, "Unhandled UI thread exception");
            Log.CloseAndFlush();
            CrashReporter.Report(e.Exception);
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
#if DEBUG
            if (AvaDM.UI.Debug.DebugHarness.IsHarnessRun(desktop.Args ?? []) && desktop.Args!.Contains("--gallery"))
            {
                ThemeManager = new ThemeManager(this, null);
                AvaDM.UI.Debug.DebugHarness.ApplyLook(ThemeManager, desktop.Args!);
                var gallery = new AvaDM.UI.Debug.GalleryWindow(ThemeManager);
                AvaDM.UI.Debug.DebugHarness.ApplySize(gallery, desktop.Args!);
                desktop.MainWindow = gallery;
                if (double.TryParse(AvaDM.UI.Debug.DebugHarness.Arg(desktop.Args!, "--scroll"), out var scrollY))
                    gallery.Opened += (_, _) => Avalonia.Threading.DispatcherTimer.RunOnce(() => gallery.ScrollTo(scrollY), TimeSpan.FromMilliseconds(500));
                AvaDM.UI.Debug.DebugHarness.ScheduleShot(gallery, desktop.Args!, desktop, null);
                base.OnFrameworkInitializationCompleted();
                return;
            }
#endif
            // No DI container, per the plan - build the small object graph by hand and pass
            // instances through constructors, mirroring AvaDM.Console/Program.cs's wiring.
            var settings = new DownloadSettings();
#if DEBUG
            // Developer harness runs keep their data in a scratch folder (--data), never the real database.
            if (AvaDM.UI.Debug.DebugHarness.Arg(desktop.Args ?? [], "--data") is { } dataDir)
            {
                Directory.CreateDirectory(dataDir);
                settings.RepositoryPath = Path.Combine(dataDir, "avadm.db");
            }
#endif
            var uiPreferences = new UiPreferencesRepository(settings.GetResolvedRepositoryPath());

            var (closeToTray, doubleClickAction, autoUpdateEnabled, includePrereleases, autoResumeDownloadsOnStartup) =
                LoadStoredPreferences(uiPreferences);
            ThemeManager = CreateThemeManager(settings, uiPreferences);
            DownloadSettingsStore.LoadInto(uiPreferences, settings);

            // Must be applied before DownloadManager is constructed below: it reads this off the
            // same DownloadSettings instance the first time it initializes (see
            // DownloadManager.EnsureInitializedAsync), which can happen as early as the downloads
            // list's first load.
            settings.AutoResumeDownloadsOnStartup = autoResumeDownloadsOnStartup;

#if DEBUG
            if (desktop.Args?.Contains("--demo") == true && desktop.Args?.Contains("--empty") != true)
            {
                if (int.TryParse(AvaDM.UI.Debug.DebugHarness.Arg(desktop.Args!, "--many"), out var many))
                    AvaDM.UI.Debug.DemoData.Many = many;
                AvaDM.UI.Debug.DemoData.SeedAsync(settings).GetAwaiter().GetResult();
            }
#endif
            var proxyStore = new ProxySettingsStore(uiPreferences, new SecretsRepository(settings.GetResolvedRepositoryPath()));
            var proxy = new AppProxy(SystemProxy.Create()) { Settings = proxyStore.LoadAsync().GetAwaiter().GetResult() };
            Log.Information("Proxy setting: {Proxy}", proxy.Settings.ToString());
            _httpClient = proxy.CreateClient();
            var downloadManager = new DownloadManager(_httpClient, settings);
            // Queue schedules only act while this runs, so it starts with the app, not on first use.
            downloadManager.StartScheduling();
            var updateService = new UpdateService(_httpClient);

            var mainWindowViewModel = new MainWindowViewModel(
                downloadManager, settings, uiPreferences, ThemeManager, closeToTray, doubleClickAction,
                autoUpdateEnabled, includePrereleases, autoResumeDownloadsOnStartup, updateService, new LinkProbe(_httpClient, proxy.GetProxy),
                new ProxyViewModel(proxy, proxyStore), () =>
                {
                    Log.Information("Quitting: requested by the app itself (a queue's when-finished Quit, or a restart to apply an update)");
                    desktop.Shutdown();
                });
            _mainWindowViewModel = mainWindowViewModel;
            var window = new MainWindow { DataContext = mainWindowViewModel };
#if DEBUG
            if (AvaDM.UI.Debug.DebugHarness.IsHarnessRun(desktop.Args ?? []))
            {
                var args = desktop.Args!;
                AvaDM.UI.Debug.DebugHarness.ApplyLook(ThemeManager, args);
                AvaDM.UI.Debug.DebugHarness.ApplySize(window, args);
                if (args.Contains("--demo") && !args.Contains("--empty"))
                    _ = AvaDM.UI.Debug.DemoData.StartLiveDownloadsAsync(downloadManager, settings);
                window.Opened += (_, _) => AvaDM.UI.Debug.DebugHarness.AfterOpened(window, mainWindowViewModel, args);
                AvaDM.UI.Debug.DebugHarness.ScheduleShot(window, args, desktop);
            }
#endif

            // AvaDM lives in the tray, so the process has to outlive its last window: a
            // close-to-tray hide, the tray icon's show/hide toggle, and a --minimized login
            // start that never shows a window at all would all otherwise trip Avalonia's
            // default OnLastWindowClose and quit the app. Every genuine exit now goes through
            // desktop.Shutdown() explicitly - TrayIconService's Exit item, the in-app quit,
            // a window close while close-to-tray is disabled (TrayIconService.OnWindowClosing),
            // or the OS session manager on logout/reboot.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // The shutdown trail (#91): with the reasons logged where each quit starts, a log that
            // stops before Program.Main's "exited cleanly" line means the process died on the way out.
            // AvaDM never calls TryShutdown, so ShutdownRequested here is the OS session ending.
            desktop.ShutdownRequested += (_, e) =>
                Log.Information("Shutdown requested by the OS session (logout, reboot or power off); cancel={Cancel}", e.Cancel);
            desktop.Exit += (_, e) =>
                Log.Information("Application lifetime ended with exit code {ExitCode}", e.ApplicationExitCode);

            // "Manage queues…" in the queue picker opens the Scheduler window over the main window.
            mainWindowViewModel.DownloadListViewModel.OpenScheduler = () =>
            {
                SchedulerWindow? scheduler = null;
                var vm = new SchedulerViewModel(downloadManager, settings, () => scheduler?.Close());
                scheduler = new SchedulerWindow { DataContext = vm };
                _ = scheduler.ShowDialog(window);
            };
#if DEBUG
            if (desktop.Args?.Contains("--scheduler") == true)
                window.Opened += (_, _) => Avalonia.Threading.DispatcherTimer.RunOnce(
                    () => mainWindowViewModel.DownloadListViewModel.OpenScheduler?.Invoke(), TimeSpan.FromMilliseconds(1200));
#endif

            // AutoStartService registers its login command with --minimized so a launch at
            // login starts hidden in the tray. Earlier builds assigned the window as MainWindow
            // (which Avalonia's classic desktop lifetime shows unconditionally) and then hid it
            // again from Window.Opened. On Linux that leaves the window permanently unrendered:
            // a bare titlebar-and-frame shell with the desktop showing straight through it,
            // whose close button - and the session manager's close request on logout, which is
            // why a reboot then fails with "Logout canceled" - both go unanswered
            // (AvaloniaUI/Avalonia#2994, #18148). The ShowInTaskbar toggle only rescues a window
            // that rendered once before being hidden, not one hidden before it ever drew.
            //
            // So a --minimized launch simply never shows the window: it isn't assigned as
            // MainWindow, and its first Show() - when the user opens it from the tray - is a
            // genuine first map that paints normally. A normal launch is assigned as MainWindow
            // and shown the usual way.
            var startMinimized = desktop.Args?.Contains("--minimized") == true;
            if (!startMinimized)
            {
                desktop.MainWindow = window;
            }
            else
            {
                // Once it is really shown it can be the MainWindow like after a normal start. The row
                // commands Copy link and Copy folder path find the clipboard through it (#126).
                window.Opened += (_, _) => desktop.MainWindow ??= window;
            }

            var trayIcon = TrayIcon.GetIcons(this)![0];
            _trayIconService = new TrayIconService(desktop, window, mainWindowViewModel, trayIcon);
            _countdownWindowHost = new CountdownWindowHost(window, mainWindowViewModel);

            // Instance is null here only if SingleInstanceService.TryAcquire() itself is
            // somehow bypassed (e.g. a future test/design-time path that doesn't go through
            // Program.Main) - Program.Main already exits before reaching this method otherwise.
            // The service has been listening since before this method even started, so this call
            // also replays any activation request that arrived during startup (see
            // SingleInstanceService.SetActivationHandler).
            SingleInstanceService.Instance?.SetActivationHandler(() => Dispatcher.UIThread.Post(() =>
            {
                _trayIconService.RestoreWindow();
                mainWindowViewModel.ShowToast("AvaDM is already running.");
            }));

            // A login-autostart entry or applications-menu shortcut written by an earlier run can
            // point at an executable that isn't there any more - an AppImage's /tmp mount path is
            // gone the moment the process that wrote it exits, and a portable build can simply be
            // moved. Repairing them here means the next login works, instead of the desktop
            // reporting "Could not find the program ..." and AvaDM silently not starting.
            AutoStartService.RefreshIfStale();
            DesktopShortcutService.RefreshIfStale();

            // Fire-and-forget: CheckForUpdatesAsync swallows its own failures (silent: true means
            // "don't surface an error/"you're up to date" message", not "don't check"), so there's
            // nothing here to await or observe. An available update still updates
            // SettingsViewModel's state, which both the Settings page and the tray menu pick up.
            var harnessRun = false;
#if DEBUG
            harnessRun = AvaDM.UI.Debug.DebugHarness.IsHarnessRun(desktop.Args ?? []);
#endif
            if (mainWindowViewModel.SettingsViewModel.AutoUpdateEnabled && !harnessRun)
            {
                _ = mainWindowViewModel.SettingsViewModel.CheckForUpdatesAsync(silent: true);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Stored glass strength as 0-1. Falls back to the legacy on/off pref (on = 1, off = 0), then to full glass.</summary>
    private static double ReadGlassStrength(UiPreferencesRepository uiPreferences)
    {
        var strength = uiPreferences.GetValueAsync(UiPreferencesRepository.GlassStrengthKey).GetAwaiter().GetResult();
        if (int.TryParse(strength, out var percent))
            return Math.Clamp(percent, 0, 100) / 100.0;

        var legacy = uiPreferences.GetValueAsync(UiPreferencesRepository.GlassEnabledKey).GetAwaiter().GetResult();
        return !bool.TryParse(legacy, out var enabled) || enabled ? 1 : 0;
    }

    /// <summary>Builds the <see cref="Theming.ThemeManager"/> and applies the theme the user last chose
    /// (Settings > Appearance), read synchronously before the window is created so there's no flash of
    /// the wrong theme. Falls back to Dark glass; an old stored <c>ThemeVariant</c> of "Light" maps to Frost.</summary>
    private ThemeManager CreateThemeManager(DownloadSettings settings, UiPreferencesRepository uiPreferences)
    {
        var themesDir = Path.Combine(Path.GetDirectoryName(settings.GetResolvedRepositoryPath()) ?? AppPaths.GetDataHome(), "themes");
        var manager = new ThemeManager(this, themesDir);
        try
        {
            var id = uiPreferences.GetValueAsync(UiPreferencesRepository.ThemeIdKey).GetAwaiter().GetResult();
            if (id is null)
            {
                var legacy = uiPreferences.GetValueAsync(UiPreferencesRepository.ThemeVariantKey).GetAwaiter().GetResult();
                id = legacy == "Light" ? "frost" : ThemeManager.DefaultThemeId;
            }

            manager.SetGlass(ReadGlassStrength(uiPreferences), osTransparency: true);
            manager.Apply(manager.Find(id) ?? manager.Find(ThemeManager.DefaultThemeId)!);
        }
        catch
        {
            manager.Apply(manager.Find(ThemeManager.DefaultThemeId)!);
        }
        return manager;
    }

    /// <summary>Reads the close-to-tray and downloaded-item double-click
    /// preferences the same way so <see cref="TrayIconService"/> and the downloads list have them
    /// from the first frame. All reads share one best-effort try/catch, matching this method's
    /// original theme-only fallback style - a store that can't be read (e.g. permissions issue)
    /// shouldn't block startup, it should just fall back to defaults (static Dark, minimize-to-
    /// tray, double-click opens the file).</summary>
    private static (bool CloseToTray, DownloadDoubleClickAction DoubleClickAction, bool AutoUpdateEnabled, bool IncludePrereleases, bool AutoResumeDownloadsOnStartup) LoadStoredPreferences(
        UiPreferencesRepository uiPreferences)
    {
        try
        {
            uiPreferences.InitializeAsync().GetAwaiter().GetResult();

            var storedCloseToTray = uiPreferences.GetValueAsync(UiPreferencesRepository.CloseToTrayKey).GetAwaiter().GetResult();
            var closeToTray = bool.TryParse(storedCloseToTray, out var parsedCloseToTray) ? parsedCloseToTray : true;

            var storedDoubleClickAction = uiPreferences.GetValueAsync(UiPreferencesRepository.DoubleClickActionKey).GetAwaiter().GetResult();
            var doubleClickAction = storedDoubleClickAction == "OpenContainingFolder"
                ? DownloadDoubleClickAction.OpenContainingFolder
                : DownloadDoubleClickAction.OpenFile;

            var storedAutoUpdateEnabled = uiPreferences.GetValueAsync(UiPreferencesRepository.AutoUpdateEnabledKey).GetAwaiter().GetResult();
            var autoUpdateEnabled = bool.TryParse(storedAutoUpdateEnabled, out var parsedAutoUpdateEnabled) ? parsedAutoUpdateEnabled : true;

            var includePrereleases =
                bool.TryParse(uiPreferences.GetValueAsync(UiPreferencesRepository.IncludePrereleasesKey).GetAwaiter().GetResult(), out var parsedIncludePrereleases)
                && parsedIncludePrereleases;

            var storedAutoResumeDownloadsOnStartup =
                uiPreferences.GetValueAsync(UiPreferencesRepository.AutoResumeDownloadsOnStartupKey).GetAwaiter().GetResult();
            var autoResumeDownloadsOnStartup =
                bool.TryParse(storedAutoResumeDownloadsOnStartup, out var parsedAutoResumeDownloadsOnStartup) && parsedAutoResumeDownloadsOnStartup;

            return (closeToTray, doubleClickAction, autoUpdateEnabled, includePrereleases, autoResumeDownloadsOnStartup);
        }
        catch
        {
            // Best-effort: keep the static Dark theme default and fall back to minimize-to-tray,
            // open-file-on-double-click, auto-update-on, and auto-resume-on-startup-off if the
            // preferences store can't be read, rather than blocking startup on it.
            return (true, DownloadDoubleClickAction.OpenFile, true, false, false);
        }
    }
}
