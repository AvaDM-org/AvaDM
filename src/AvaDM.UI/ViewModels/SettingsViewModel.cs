using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using AvaDM.Core;
using AvaDM.Core.Diagnostics;
using AvaDM.UI.Converters;
using AvaDM.UI.Services;
using AvaDM.UI.Theming;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace AvaDM.UI.ViewModels;

/// <summary>The app updater's single state (docs/DESIGN.md section 6, "Update flow"). Each state is drawn by the same card.</summary>
public enum UpdateState
{
    Idle,
    Checking,
    UpToDate,
    Available,
    CheckFailed,
    Downloading,
    Paused,
    Verifying,
    Installing,
    Restarting,
    FinishManually,
    Failed,
}

/// <summary>A theme card: the theme and brushes made from its own tokens, so the live preview shows that theme whichever one is active.</summary>
public sealed class ThemeCardViewModel(ThemeDefinition theme, bool isSelected)
{
    public ThemeDefinition Theme { get; } = theme;
    public string Name => Theme.Name;
    public string Kind => Theme.IsBuiltIn ? (Theme.IsDark ? "Dark" : "Light") : "Your theme";
    public bool IsUserTheme => !Theme.IsBuiltIn;
    /// <summary>Built-in themes never change: editing one edits a copy.</summary>
    public string EditText => Theme.IsBuiltIn ? "Edit a copy…" : "Edit…";
    public string MenuName => $"{Name}: edit, duplicate, export";
    public bool IsSelected { get; set; } = isSelected;

    private IBrush B(string token) => new SolidColorBrush(Theme.Colors[token]);

    public IBrush WindowBrush => new SolidColorBrush(Theme.SolidGlass);
    public IBrush BarBrush => B("Bar");
    public IBrush PanelBrush => B("Panel");
    public IBrush SurfaceBrush => B("Surface");
    public IBrush SelBrush => B("Sel");
    public IBrush AccentBrush => B("Accent");
    public IBrush FgBrush => B("Fg");
    public IBrush Fg2Brush => B("Fg2");
    public IBrush Fg3Brush => B("Fg3");
    public IBrush OkBrush => B("Ok");
    public IBrush LineBrush => B("Line");
}

/// <summary>
/// Settings (docs/DESIGN.md section 6): General, Downloads, Network, Appearance, Storage and About &amp; updates. <b>Settings apply
/// immediately</b>; there is no Save button. The Downloads fields are validated per field: an invalid value is shown inline
/// and not applied, and a change to the concurrency limit re-admits queued downloads
/// (<c>EnforceConcurrencyLimitAsync</c> / <c>AdmitQueuedDownloadsAsync</c>). UI preferences persist through
/// <see cref="UiPreferencesRepository"/>; download settings through <see cref="DownloadSettingsStore"/>.
/// </summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private static readonly TimeSpan ApplyDelay = TimeSpan.FromMilliseconds(400);
    private static readonly DownloadSettings s_factoryDefaults = new();

    private readonly DownloadSettings _settings;
    private readonly DownloadManager _downloadManager;
    private readonly UiPreferencesRepository _uiPreferences;
    private readonly ThemeManager _themes;
    private readonly Action _navigateToDownloads;
    private readonly UpdateService _updateService;
    private readonly Action<UpdateCheckResult> _onUpdateAvailable;
    private readonly Action _requestAppExit;
    private readonly DispatcherTimer _applyTimer;
    private bool _loading;
    private bool _syncingLimit;

    private CancellationTokenSource? _updateCts;
    private PauseTokenSource? _updatePauseTokenSource;

    public SettingsViewModel(
        DownloadSettings settings,
        DownloadManager downloadManager,
        UiPreferencesRepository uiPreferences,
        ThemeManager themes,
        Action navigateToDownloads,
        bool closeToTray,
        DownloadDoubleClickAction doubleClickAction,
        bool autoUpdateEnabled,
        bool includePrereleases,
        bool autoResumeDownloadsOnStartup,
        UpdateService updateService,
        ProxyViewModel proxy,
        Action<UpdateCheckResult> onUpdateAvailable,
        Action requestAppExit)
    {
        _settings = settings;
        _downloadManager = downloadManager;
        _uiPreferences = uiPreferences;
        _themes = themes;
        _navigateToDownloads = navigateToDownloads;
        _updateService = updateService;
        Proxy = proxy;
        _onUpdateAvailable = onUpdateAvailable;
        _requestAppExit = requestAppExit;

        _loading = true;
        _downloadDirectory = settings.DefaultDownloadDirectory;
        _chunkCount = settings.DefaultChunkCount;
        _maxConcurrent = settings.DefaultMaxConcurrentDownloads;
        _retryAttempts = settings.DefaultMaxRetryAttempts;
        _retryDelaySeconds = settings.DefaultRetryBaseDelay.TotalSeconds;
        _timeoutSeconds = settings.DefaultInactivityTimeout.TotalSeconds;
        _autoRetryAttempts = settings.DefaultAutoRetryAttempts;
        _queueFinishedCountdownSeconds = settings.QueueFinishedCountdownSeconds;
        _autoResumeDownloadsOnStartup = autoResumeDownloadsOnStartup;
        _closeToTray = closeToTray;
        _doubleClickAction = doubleClickAction;
        _startWithSystem = AutoStartService.IsEnabled();
        _hasDesktopShortcut = DesktopShortcutService.IsCreated();
        _autoUpdateEnabled = autoUpdateEnabled;
        _includePrereleases = includePrereleases;
        _glassStrength = Math.Round(themes.GlassStrength * 100);
        _loading = false;

        _applyTimer = new DispatcherTimer { Interval = ApplyDelay };
        _applyTimer.Tick += async (_, _) =>
        {
            _applyTimer.Stop();
            await ApplyDownloadSettingsAsync();
        };

        downloadManager.GlobalSpeedLimitChanged += (_, limit) => Dispatcher.UIThread.Post(() => SyncLimit(limit));
        SyncLimit(downloadManager.GlobalSpeedLimitBytesPerSecond);
        RebuildThemeCards();
        themes.Changed += RebuildThemeCards;
    }

    // ===== navigation =====

    public IReadOnlyList<string> PageNames { get; } = ["General", "Downloads", "Network", "Appearance", "Storage", "About & updates"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneralPage))]
    [NotifyPropertyChangedFor(nameof(IsDownloadsPage))]
    [NotifyPropertyChangedFor(nameof(IsNetworkPage))]
    [NotifyPropertyChangedFor(nameof(IsAppearancePage))]
    [NotifyPropertyChangedFor(nameof(IsStoragePage))]
    [NotifyPropertyChangedFor(nameof(IsAboutPage))]
    private int _pageIndex;

    public bool IsGeneralPage => PageIndex == 0;
    public bool IsDownloadsPage => PageIndex == 1;
    public bool IsNetworkPage => PageIndex == 2;
    public bool IsAppearancePage => PageIndex == 3;
    public bool IsStoragePage => PageIndex == 4;
    public bool IsAboutPage => PageIndex == 5;

    [RelayCommand]
    private void ShowPage(string index) => PageIndex = int.TryParse(index, out var i) ? i : 0;

    /// <summary>Opens Settings > About &amp; updates (the update notice's "Update now" lands here).</summary>
    public void ShowAbout() => PageIndex = 5;

    /// <summary>Opens Settings > Appearance (a dropped theme file lands here).</summary>
    public void ShowAppearance() => PageIndex = 3;

    /// <summary>The Network page.</summary>
    public ProxyViewModel Proxy { get; }

    [RelayCommand]
    private void CloseSettings() => _navigateToDownloads();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    // ===== General =====

    [ObservableProperty] private bool _startWithSystem;
    [ObservableProperty] private bool _autoResumeDownloadsOnStartup;
    [ObservableProperty] private bool _hasDesktopShortcut;

    /// <summary>Close the window: true = minimize to tray (default), false = quit. Read by <see cref="Services.TrayIconService"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CloseIndex))]
    private bool _closeToTray;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DoubleClickIndex))]
    private DownloadDoubleClickAction _doubleClickAction;

    public bool ShowDesktopShortcutSection => OperatingSystem.IsLinux();

    /// <summary>Segmented control index: 0 = Minimize to tray, 1 = Quit AvaDM.</summary>
    public int CloseIndex
    {
        get => CloseToTray ? 0 : 1;
        set
        {
            if (value < 0) return;
            CloseToTray = value == 0;
        }
    }

    /// <summary>Segmented control index: 0 = Open file, 1 = Open folder.</summary>
    public int DoubleClickIndex
    {
        get => DoubleClickAction == DownloadDoubleClickAction.OpenFile ? 0 : 1;
        set
        {
            if (value < 0) return;
            DoubleClickAction = value == 0 ? DownloadDoubleClickAction.OpenFile : DownloadDoubleClickAction.OpenContainingFolder;
        }
    }

    partial void OnCloseToTrayChanged(bool value) =>
        _ = SavePreferenceAsync(UiPreferencesRepository.CloseToTrayKey, value ? "true" : "false");

    partial void OnDoubleClickActionChanged(DownloadDoubleClickAction value) =>
        _ = SavePreferenceAsync(UiPreferencesRepository.DoubleClickActionKey, value == DownloadDoubleClickAction.OpenFile ? "OpenFile" : "OpenContainingFolder");

    partial void OnAutoResumeDownloadsOnStartupChanged(bool value) =>
        _ = SavePreferenceAsync(UiPreferencesRepository.AutoResumeDownloadsOnStartupKey, value ? "true" : "false");

    partial void OnAutoUpdateEnabledChanged(bool value) =>
        _ = SavePreferenceAsync(UiPreferencesRepository.AutoUpdateEnabledKey, value ? "true" : "false");

    /// <summary>Saves the choice and, unless an update is already being downloaded or applied, checks again straight away so the
    /// update card and status text reflect the new setting instead of the result of the old one.</summary>
    partial void OnIncludePrereleasesChanged(bool value)
    {
        _ = SavePreferenceAsync(UiPreferencesRepository.IncludePrereleasesKey, value ? "true" : "false");
        if (!_loading && CanCheckNow)
            _ = CheckForUpdatesAsync(silent: false);
    }

    /// <summary>Start with the system is the OS's own autostart entry (not stored by us): flipping the switch writes it, and a
    /// failure puts the switch back with a message.</summary>
    partial void OnStartWithSystemChanged(bool value)
    {
        if (_loading) return;
        ErrorMessage = null;
        if (AutoStartService.SetEnabled(value)) return;

        ErrorMessage = value ? "Couldn't enable starting AvaDM at login." : "Couldn't disable starting AvaDM at login.";
        _loading = true;
        StartWithSystem = !value;
        _loading = false;
    }

    [RelayCommand]
    private void ToggleDesktopShortcut()
    {
        ErrorMessage = null;
        var target = !HasDesktopShortcut;
        if (DesktopShortcutService.SetCreated(target))
            HasDesktopShortcut = target;
        else
            ErrorMessage = target ? "Couldn't add AvaDM to the applications menu." : "Couldn't remove AvaDM from the applications menu.";
    }

    public string DesktopShortcutButtonText => HasDesktopShortcut ? "Remove from applications menu" : "Add to applications menu";

    partial void OnHasDesktopShortcutChanged(bool value)
    {
        _ = value;
        OnPropertyChanged(nameof(DesktopShortcutButtonText));
    }

    private async Task SavePreferenceAsync(string key, string value)
    {
        if (_loading) return;
        try
        {
            await _uiPreferences.SetValueAsync(key, value);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not save preference {Key}", key);
            ErrorMessage = $"Couldn't save this setting for next launch: {ex.Message}";
        }
    }

    // ===== Downloads (applied immediately, validated per field) =====

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DirectoryError))] [NotifyPropertyChangedFor(nameof(HasDirectoryError))]
    private string _downloadDirectory;

    [ObservableProperty] private double _chunkCount;
    [ObservableProperty] private double _maxConcurrent;
    [ObservableProperty] private double _retryAttempts;
    [ObservableProperty] private double _retryDelaySeconds;
    [ObservableProperty] private double _timeoutSeconds;
    [ObservableProperty] private double _autoRetryAttempts;
    [ObservableProperty] private double _queueFinishedCountdownSeconds;

    public string? DirectoryError => string.IsNullOrWhiteSpace(DownloadDirectory) ? "A download folder is required." : null;
    public bool HasDirectoryError => DirectoryError is not null;

    partial void OnDownloadDirectoryChanged(string value) { _ = value; QueueApply(); }
    partial void OnChunkCountChanged(double value) { _ = value; QueueApply(); }
    partial void OnMaxConcurrentChanged(double value) { _ = value; QueueApply(); }
    partial void OnRetryAttemptsChanged(double value) { _ = value; QueueApply(); }
    partial void OnRetryDelaySecondsChanged(double value) { _ = value; QueueApply(); }
    partial void OnTimeoutSecondsChanged(double value) { _ = value; QueueApply(); }
    partial void OnAutoRetryAttemptsChanged(double value) { _ = value; QueueApply(); }
    partial void OnQueueFinishedCountdownSecondsChanged(double value) { _ = value; QueueApply(); }

    private void QueueApply()
    {
        if (_loading) return;
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    /// <summary>Writes every valid Downloads field to the shared <see cref="DownloadSettings"/> (an invalid one is skipped and
    /// shown inline), re-admits queued downloads when the concurrency limit changed, and persists for the next launch.</summary>
    private async Task ApplyDownloadSettingsAsync()
    {
        var previousConcurrency = _settings.DefaultMaxConcurrentDownloads;

        if (!HasDirectoryError)
            _settings.DefaultDownloadDirectory = DownloadDirectory.Trim();
        _settings.DefaultChunkCount = Math.Max(1, (int)ChunkCount);
        _settings.DefaultMaxConcurrentDownloads = Math.Max(1, (int)MaxConcurrent);
        _settings.DefaultMaxRetryAttempts = Math.Max(0, (int)RetryAttempts);
        if (RetryDelaySeconds > 0)
            _settings.DefaultRetryBaseDelay = TimeSpan.FromSeconds(RetryDelaySeconds);
        if (TimeoutSeconds > 0)
            _settings.DefaultInactivityTimeout = TimeSpan.FromSeconds(TimeoutSeconds);
        _settings.DefaultAutoRetryAttempts = Math.Max(0, (int)AutoRetryAttempts);
        if (QueueFinishedCountdownSeconds >= 1)
            _settings.QueueFinishedCountdownSeconds = (int)QueueFinishedCountdownSeconds;

        if (_settings.DefaultMaxConcurrentDownloads != previousConcurrency)
        {
            // A lowered limit re-queues however many running downloads are over it; a raised one lets waiting downloads start now.
            await _downloadManager.EnforceConcurrencyLimitAsync();
            await _downloadManager.AdmitQueuedDownloadsAsync();
        }

        try
        {
            await DownloadSettingsStore.SaveAsync(_uiPreferences, _settings);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Applied, but couldn't be saved for next launch: {ex.Message}";
        }
    }

    // ----- total speed limit (shared with the status-bar chip) -----

    [ObservableProperty] private bool _limitEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LimitError))]
    [NotifyPropertyChangedFor(nameof(HasLimitError))]
    private string _limitText = "5";

    public string? LimitError => SpeedLimitInput.TryParse(LimitText, out _) ? null : SpeedLimitInput.Message;
    public bool HasLimitError => LimitEnabled && LimitError is not null;

    partial void OnLimitEnabledChanged(bool value) { _ = value; OnPropertyChanged(nameof(HasLimitError)); ApplyLimit(); }

    partial void OnLimitTextChanged(string value)
    {
        _ = value;
        if (LimitEnabled && LimitError is null)
            ApplyLimit();
    }

    private void ApplyLimit()
    {
        if (_syncingLimit) return;

        long? limit = null;
        if (LimitEnabled)
        {
            if (!SpeedLimitInput.TryParse(LimitText, out var bytes))
                return; // invalid: shown inline, not applied
            limit = bytes;
        }

        _downloadManager.SetGlobalSpeedLimit(limit);
        _ = ApplyDownloadSettingsAsync();
    }

    private void SyncLimit(long? limit)
    {
        _syncingLimit = true;
        try
        {
            LimitEnabled = limit is not null;
            if (limit is { } bytes)
                LimitText = SpeedLimitInput.Format(bytes);
        }
        finally
        {
            _syncingLimit = false;
        }
    }

    // ===== Appearance =====

    /// <summary>Glass strength in percent, 0 (solid) to 100 (the theme's full glass).</summary>
    [ObservableProperty]
    private double _glassStrength;

    public ObservableCollection<ThemeCardViewModel> ThemeCards { get; } = new();

    [ObservableProperty]
    private string? _themeNotice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasThemeError))]
    private string? _themeError;

    public bool HasThemeError => !string.IsNullOrEmpty(ThemeError);

    public bool HasThemeNotice => !string.IsNullOrEmpty(ThemeNotice);

    partial void OnThemeNoticeChanged(string? value) { _ = value; OnPropertyChanged(nameof(HasThemeNotice)); }

    private void RebuildThemeCards()
    {
        ThemeCards.Clear();
        foreach (var theme in _themes.Themes)
            ThemeCards.Add(new ThemeCardViewModel(theme, theme.Id == _themes.Current.Id));

        // Warn when the current theme's secondary text falls below 4.5:1 on its own window colour.
        var failures = ContrastReport.WindowFailures(_themes.Current);
        ThemeNotice = failures.Count == 0
            ? null
            : $"Some secondary text in this theme is hard to read (contrast {failures.Min(f => f.Ratio):0.0}:1 on its window colour, 4.5:1 is the minimum).";
    }

    [RelayCommand]
    private Task SelectTheme(ThemeCardViewModel card) => UseThemeAsync(card.Theme);

    private async Task UseThemeAsync(ThemeDefinition theme)
    {
        _themes.Apply(theme);
        await SavePreferenceAsync(UiPreferencesRepository.ThemeIdKey, theme.Id);
        await SavePreferenceAsync(UiPreferencesRepository.ThemeVariantKey, theme.IsDark ? "Dark" : "Light");
    }

    /// <summary>Imports a theme file (from the file picker, or dropped on the page): validated, copied into the themes folder and applied.</summary>
    public async Task ImportThemeAsync(string path)
    {
        ThemeError = null;
        try
        {
            var theme = _themes.Import(path);
            await UseThemeAsync(theme);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            ThemeError = $"Couldn't import that theme: {ex.Message}";
        }
    }

    partial void OnGlassStrengthChanged(double value)
    {
        if (_loading) return;
        var percent = (int)Math.Round(Math.Clamp(value, 0, 100));
        _themes.SetGlass(percent / 100.0, _themes.OsTransparency);
        _ = SavePreferenceAsync(UiPreferencesRepository.GlassStrengthKey, percent.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // ===== Storage =====

    /// <summary>Where the database lives (read-only: it locates the database itself, so it can't be stored in it).</summary>
    public string RepositoryPath => _settings.GetResolvedRepositoryPath();

    public string LogDirectoryHint => AppLogging.LogDirectory;

    public string ThemesDirectory => _themes.UserThemesDirectory ?? string.Empty;

    [RelayCommand]
    private void OpenRepositoryFolder() => OpenFolder(Path.GetDirectoryName(RepositoryPath));

    [RelayCommand]
    private void OpenLogFolder() => CrashReporter.OpenLogFolder();

    [RelayCommand]
    private void OpenThemesFolder()
    {
        if (_themes.UserThemesDirectory is { } dir)
        {
            Directory.CreateDirectory(dir);
            OpenFolder(dir);
        }
    }

    private static void OpenFolder(string? directory)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return;

        try
        {
            if (OperatingSystem.IsWindows()) Process.Start("explorer.exe", $"\"{directory}\"");
            else if (OperatingSystem.IsMacOS()) Process.Start("open", $"\"{directory}\"");
            else Process.Start("xdg-open", $"\"{directory}\"");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not open {Directory}", directory);
        }
    }

    // ===== About & updates =====

    [ObservableProperty] private bool _autoUpdateEnabled;

    /// <summary>Also offer pre-release versions (the check then picks the newest release, stable or pre-release).</summary>
    [ObservableProperty] private bool _includePrereleases;

    /// <summary>The version of the build that's actually running.</summary>
    public string CurrentVersion => UpdateService.CurrentVersionDisplay;

    /// <summary>Sidebar footer text: the product name and the running version.</summary>
    public string CurrentVersionLabel => $"AvaDM {CurrentVersion}";

    private const string ProjectUrl = "https://github.com/AvaDM-org/AvaDM";
    private const string DonateUrl = ProjectUrl; // placeholder until a donation page exists
    private const string WebsiteUrl = "https://mazdakparnian.com";

    [RelayCommand]
    private void OpenGitHub() => OpenLink(ProjectUrl);

    [RelayCommand]
    private void OpenDonate() => OpenLink(DonateUrl);

    [RelayCommand]
    private void OpenWebsite() => OpenLink(WebsiteUrl);

    private static void OpenLink(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not open {Url}", url);
        }
    }

    /// <summary>Null until the first check completes. <see cref="IsUpdateAvailable"/> and <see cref="AvailableUpdateVersion"/>
    /// derive from it, so the card, the toast and the tray menu agree.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdateAvailable))]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateVersion))]
    private UpdateCheckResult? _latestUpdateCheck;

    /// <summary>Raised whenever a check completes, so <see cref="Services.TrayIconService"/> can rebuild its menu.</summary>
    public event EventHandler? UpdateAvailabilityChanged;

    public bool IsUpdateAvailable => LatestUpdateCheck?.IsAvailable == true;

    public string? AvailableUpdateVersion => LatestUpdateCheck?.DisplayVersion;

    partial void OnLatestUpdateCheckChanged(UpdateCheckResult? value)
    {
        UpdateAvailabilityChanged?.Invoke(this, EventArgs.Empty);
        InstallUpdateCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty]
    private UpdateState _updateState;

    [ObservableProperty] private long _updateBytes;
    [ObservableProperty] private long? _updateTotalBytes;
    [ObservableProperty] private string _updateSpeedText = string.Empty;
    [ObservableProperty] private string _updateEtaText = string.Empty;
    [ObservableProperty] private string? _updateError;
    [ObservableProperty] private string? _finishMessage;
    [ObservableProperty] private string? _checkMessage;

    private (DateTime At, long Bytes)? _speedSample;
    private double _speed;

    partial void OnUpdateStateChanged(UpdateState value)
    {
        _ = value;
        foreach (var name in UpdateCardProperties)
            OnPropertyChanged(name);
        PauseUpdateCommand.NotifyCanExecuteChanged();
        ResumeUpdateCommand.NotifyCanExecuteChanged();
        CancelUpdateCommand.NotifyCanExecuteChanged();
        InstallUpdateCommand.NotifyCanExecuteChanged();
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
    }

    partial void OnUpdateBytesChanged(long value) { _ = value; NotifyUpdateLine(); }
    partial void OnUpdateTotalBytesChanged(long? value) { _ = value; NotifyUpdateLine(); }
    partial void OnUpdateSpeedTextChanged(string value) { _ = value; NotifyUpdateLine(); }
    partial void OnUpdateEtaTextChanged(string value) { _ = value; NotifyUpdateLine(); }
    partial void OnUpdateErrorChanged(string? value) { _ = value; NotifyUpdateLine(); }
    partial void OnFinishMessageChanged(string? value) { _ = value; NotifyUpdateLine(); }

    private static readonly string[] UpdateCardProperties =
    [
        nameof(ShowUpdateCard), nameof(UpdateTitle), nameof(UpdateLine), nameof(UpdateTileGlyph), nameof(UpdateTileClass),
        nameof(ShowUpdateBar), nameof(UpdateBarIndeterminate), nameof(UpdateBarPaused), nameof(ShowUpdateNow), nameof(UpdateNowText),
        nameof(ShowPauseUpdate), nameof(ShowResumeUpdate), nameof(ShowCancelUpdate), nameof(CanCancelUpdateButton), nameof(ShowDoneUpdate),
        nameof(ShowTryAgain), nameof(ShowDismissUpdate), nameof(CheckStatusText), nameof(CheckStatusClass), nameof(HasCheckStatus),
        nameof(CanCheckNow), nameof(UpdatePercentText), nameof(UpdateBarPercent),
    ];

    private void NotifyUpdateLine()
    {
        OnPropertyChanged(nameof(UpdateLine));
        OnPropertyChanged(nameof(UpdateBarPercent));
        OnPropertyChanged(nameof(UpdateBarIndeterminate));
        OnPropertyChanged(nameof(UpdatePercentText));
    }

    private UpdateChannel Channel => LatestUpdateCheck?.Channel ?? UpdateChannel.Unknown;
    private bool OpensReleasePage => Channel is UpdateChannel.LinuxDeb or UpdateChannel.Unknown;
    private bool CanPauseChannel => Channel is not (UpdateChannel.MacOsDmg or UpdateChannel.LinuxDeb or UpdateChannel.Unknown);
    private static string Mb(long bytes) => FormatHelpers.FormatBytes(bytes);

    /// <summary>The card exists only while there is an update to show (Idle, Checking, Up to date and Check failed have none).</summary>
    public bool ShowUpdateCard => UpdateState is UpdateState.Available or UpdateState.Downloading or UpdateState.Paused or UpdateState.Verifying
        or UpdateState.Installing or UpdateState.Restarting or UpdateState.FinishManually or UpdateState.Failed;

    public string UpdateTitle => UpdateState switch
    {
        UpdateState.Available => $"AvaDM {AvailableUpdateVersion} is available",
        UpdateState.Downloading => UpdateTotalBytes is null ? "Downloading…" : $"Downloading AvaDM {AvailableUpdateVersion}",
        UpdateState.Paused => "Download paused",
        UpdateState.Verifying => "Verifying download…",
        UpdateState.Installing => $"Installing AvaDM {AvailableUpdateVersion}…",
        UpdateState.Restarting => "Restarting AvaDM…",
        UpdateState.FinishManually => "Finish updating",
        UpdateState.Failed => "Update failed",
        _ => string.Empty,
    };

    public string UpdateLine => UpdateState switch
    {
        UpdateState.Available => $"You have {CurrentVersion}" + (LatestUpdateCheck?.Asset is { Size: > 0 } a ? $" · {Mb(a.Size)}" : string.Empty),
        UpdateState.Downloading when UpdateTotalBytes is { } total =>
            string.Join(" · ", new[] { $"{Mb(UpdateBytes)} of {Mb(total)}", UpdateSpeedText, UpdateEtaText }.Where(s => s.Length > 0)),
        UpdateState.Downloading => Channel == UpdateChannel.MacOsDmg ? "The disk image will open when it is ready" : Mb(UpdateBytes),
        UpdateState.Paused => UpdateTotalBytes is { } t ? $"{Mb(UpdateBytes)} of {Mb(t)}" : Mb(UpdateBytes),
        UpdateState.Verifying => "Checking the checksum",
        UpdateState.Installing => "AvaDM will restart in a moment",
        UpdateState.Restarting => "AvaDM closes and opens again",
        UpdateState.FinishManually => FinishMessage ?? string.Empty,
        UpdateState.Failed => UpdateError ?? string.Empty,
        _ => string.Empty,
    };

    public string UpdateTileGlyph => UpdateState switch
    {
        UpdateState.Failed => "Alert",
        UpdateState.FinishManually => "Check",
        UpdateState.Verifying => "Check",
        _ => "Download",
    };

    public string UpdateTileClass => UpdateState switch
    {
        UpdateState.Failed => "bad",
        UpdateState.FinishManually => "ok",
        _ => "accent",
    };

    public bool ShowUpdateBar => UpdateState is UpdateState.Downloading or UpdateState.Paused or UpdateState.Verifying or UpdateState.Installing or UpdateState.Restarting;

    public bool UpdateBarIndeterminate => UpdateState switch
    {
        UpdateState.Verifying => true,
        UpdateState.Downloading => UpdateTotalBytes is null,
        _ => false,
    };

    public bool UpdateBarPaused => UpdateState == UpdateState.Paused;

    public double UpdateBarPercent => UpdateState is UpdateState.Installing or UpdateState.Restarting
        ? 100
        : UpdateTotalBytes is > 0 ? UpdateBytes * 100.0 / UpdateTotalBytes.Value : 0;

    public string UpdatePercentText => UpdateState is UpdateState.Downloading or UpdateState.Paused && UpdateTotalBytes is > 0
        ? $"{UpdateBarPercent:0}%"
        : string.Empty;

    public bool ShowUpdateNow => UpdateState == UpdateState.Available;

    public string UpdateNowText => OpensReleasePage ? "Open release page" : "Update now";

    public bool ShowPauseUpdate => UpdateState == UpdateState.Downloading && CanPauseChannel;

    public bool ShowResumeUpdate => UpdateState == UpdateState.Paused;

    public bool ShowCancelUpdate => UpdateState is UpdateState.Downloading or UpdateState.Paused or UpdateState.Verifying or UpdateState.Installing;

    /// <summary>Cancel is honoured until the file swap starts, so it is disabled while installing.</summary>
    public bool CanCancelUpdateButton => UpdateState is UpdateState.Downloading or UpdateState.Paused or UpdateState.Verifying;

    public bool ShowDoneUpdate => UpdateState == UpdateState.FinishManually;

    public bool ShowTryAgain => UpdateState == UpdateState.Failed;

    public bool ShowDismissUpdate => UpdateState == UpdateState.Failed;

    /// <summary>The line next to "Check now": a manual check's result (a failure is Bad text, not a card).</summary>
    public string CheckStatusText => UpdateState switch
    {
        UpdateState.Checking => "Checking for updates…",
        UpdateState.UpToDate => "You're up to date.",
        UpdateState.CheckFailed => CheckMessage ?? "Couldn't check for updates.",
        _ => string.Empty,
    };

    public string CheckStatusClass => UpdateState == UpdateState.CheckFailed ? "bad" : "fg3";

    public bool HasCheckStatus => CheckStatusText.Length > 0;

    public bool CanCheckNow => UpdateState is not (UpdateState.Checking or UpdateState.Downloading or UpdateState.Paused or UpdateState.Verifying
        or UpdateState.Installing or UpdateState.Restarting);

    /// <summary>Runs a check. <paramref name="silent"/> (the startup check) only skips the "up to date" and error text; an available
    /// update is always surfaced, and only a silent check raises the in-app toast.</summary>
    public async Task CheckForUpdatesAsync(bool silent)
    {
        if (!CanCheckNow)
            return;

        if (!silent)
            UpdateState = UpdateState.Checking;

        try
        {
            var result = await _updateService.CheckForUpdateAsync(IncludePrereleases);
            LatestUpdateCheck = result;
            UpdateState = result.IsAvailable ? UpdateState.Available : silent ? UpdateState.Idle : UpdateState.UpToDate;

            if (silent && result.IsAvailable)
                _onUpdateAvailable(result);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Update check failed");
            if (!silent)
            {
                CheckMessage = $"Couldn't check for updates: {ex.Message}";
                UpdateState = UpdateState.CheckFailed;
            }
            else if (UpdateState == UpdateState.Checking)
            {
                UpdateState = UpdateState.Idle;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheckNow))]
    private Task CheckForUpdates() => CheckForUpdatesAsync(silent: false);

    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private async Task InstallUpdate()
    {
        if (LatestUpdateCheck is not { IsAvailable: true } update)
            return;

        UpdateError = null;
        FinishMessage = null;
        UpdateBytes = 0;
        UpdateTotalBytes = update.Asset is { Size: > 0 } asset ? asset.Size : null;
        UpdateSpeedText = string.Empty;
        UpdateEtaText = string.Empty;
        _speedSample = null;
        UpdateState = UpdateState.Downloading;

        _updateCts = new CancellationTokenSource();
        _updatePauseTokenSource = new PauseTokenSource();

        try
        {
            var progress = new Progress<string>(message =>
            {
                UpdateState = message switch
                {
                    "Downloading update..." => UpdateState.Downloading,
                    "Verifying download..." => UpdateState.Verifying,
                    "Installing update..." => UpdateState.Installing,
                    "Restarting AvaDM..." => UpdateState.Restarting,
                    _ => UpdateState,
                };
            });
            var downloadProgress = new Progress<UpdateDownloadProgress>(OnDownloadProgress);

            var result = await _updateService.ApplyUpdateAsync(update, progress, downloadProgress, _updatePauseTokenSource, _updateCts.Token);

            if (result.Succeeded && result.ShouldExitApp)
            {
                UpdateState = UpdateState.Restarting;
                Log.Information("Quitting so the update to {Version} can be applied", update.LatestVersion);
                _requestAppExit();
            }
            else if (result.Succeeded)
            {
                FinishMessage = result.Message;
                UpdateState = UpdateState.FinishManually;
            }
            else if (result.Message?.StartsWith("Update cancelled", StringComparison.OrdinalIgnoreCase) == true)
            {
                UpdateState = UpdateState.Available; // back to Available, no message
            }
            else
            {
                UpdateError = (result.Message ?? "Update failed.").Replace("Update failed: ", string.Empty);
                UpdateState = UpdateState.Failed;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Update install failed");
            UpdateError = ex.Message;
            UpdateState = UpdateState.Failed;
        }
        finally
        {
            _updateCts?.Dispose();
            _updateCts = null;
            _updatePauseTokenSource = null;
        }
    }

    private bool CanInstallUpdate() => IsUpdateAvailable && UpdateState is UpdateState.Available or UpdateState.Failed or UpdateState.Idle;

    private void OnDownloadProgress(UpdateDownloadProgress p)
    {
        UpdateBytes = p.BytesDownloaded;
        UpdateTotalBytes = p.TotalBytes ?? UpdateTotalBytes;

        // Speed over a sliding ~1 s window, then time left from it.
        var now = DateTime.UtcNow;
        if (_speedSample is not { } sample)
        {
            _speedSample = (now, p.BytesDownloaded);
            return;
        }

        var elapsed = (now - sample.At).TotalSeconds;
        if (elapsed < 1)
            return;

        var instant = (p.BytesDownloaded - sample.Bytes) / elapsed;
        _speed = _speed == 0 ? instant : _speed * 0.6 + instant * 0.4;
        _speedSample = (now, p.BytesDownloaded);
        UpdateSpeedText = _speed > 0 ? FormatHelpers.FormatSpeed(_speed) : string.Empty;
        UpdateEtaText = UpdateTotalBytes is { } total && _speed > 0
            ? "about " + FormatHelpers.FormatEta(total - p.BytesDownloaded, _speed) + " left"
            : string.Empty;
    }

    [RelayCommand(CanExecute = nameof(ShowPauseUpdate))]
    private void PauseUpdate()
    {
        _updatePauseTokenSource?.Pause();
        UpdateState = UpdateState.Paused;
    }

    [RelayCommand(CanExecute = nameof(ShowResumeUpdate))]
    private void ResumeUpdate()
    {
        _updatePauseTokenSource?.Resume();
        UpdateState = UpdateState.Downloading;
    }

    /// <summary>No confirmation, unlike a download row's Cancel - the update asset is a throwaway staging file.</summary>
    [RelayCommand(CanExecute = nameof(CanCancelUpdateButton))]
    private void CancelUpdate() => _updateCts?.Cancel();

    [RelayCommand]
    private void DismissUpdate() =>
        UpdateState = IsUpdateAvailable ? UpdateState.Available : UpdateState.Idle;

    [RelayCommand]
    private void DoneUpdate() => UpdateState = UpdateState.Idle;
}
