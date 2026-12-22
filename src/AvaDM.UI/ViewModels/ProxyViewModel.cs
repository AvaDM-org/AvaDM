using AvaDM.Core;
using AvaDM.UI.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;

namespace AvaDM.UI.ViewModels;

/// <summary>Settings > Network: which proxy AvaDM uses. Like the other pages it applies by itself, to
/// <see cref="AppProxy.Settings"/>. The HTTP and SOCKS choices take effect once their address is valid; until then the
/// previous choice stays in use, so a half-typed address never sends traffic somewhere else.</summary>
public sealed partial class ProxyViewModel : ViewModelBase
{
    private static readonly TimeSpan ApplyDelay = TimeSpan.FromMilliseconds(600);

    private readonly AppProxy _proxy;
    private readonly ProxySettingsStore _store;
    private readonly DispatcherTimer _applyTimer;

    public ProxyViewModel(AppProxy proxy, ProxySettingsStore store)
    {
        _proxy = proxy;
        _store = store;
        var settings = proxy.Settings;
        _modeIndex = (int)settings.Mode;
        _host = settings.Host;
        _port = settings.Port;
        _userName = settings.UserName;
        _password = settings.Password;

        _applyTimer = new DispatcherTimer { Interval = ApplyDelay };
        _applyTimer.Tick += async (_, _) => await ApplyAsync();
    }

    /// <summary>Segmented control index, in the order of <see cref="ProxyMode"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeHelp), nameof(ShowServer), nameof(HostError), nameof(HasHostError))]
    private int _modeIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HostError), nameof(HasHostError))]
    private string _host;

    [ObservableProperty] private double _port;
    [ObservableProperty] private string _userName;
    [ObservableProperty] private string _password;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveError))]
    private string? _saveError;

    public bool HasSaveError => SaveError is not null;

    private ProxyMode Mode => (ProxyMode)ModeIndex;

    public bool ShowServer => Mode is ProxyMode.Http or ProxyMode.Socks;

    public string ModeHelp => Mode switch
    {
        ProxyMode.System => "Uses your system's proxy. If it has none, AvaDM connects directly.",
        ProxyMode.None => "Connects directly and bypasses your system's proxy, if it has one.",
        _ => "Uses the proxy below instead of your system's. If it can't be reached, downloads fail; AvaDM doesn't connect directly.",
    };

    public string? HostError =>
        !ShowServer || ProxySettings.IsValidHost(Host.Trim()) ? null
        : Host.Trim().Length == 0 ? "Enter the proxy's address. Until then your previous choice stays in use."
        : "Enter only the name or IP address, without http:// or the port.";

    public bool HasHostError => HostError is not null;

    partial void OnModeIndexChanged(int value)
    {
        if (value >= 0) // a list clears its selection for a moment while it is rebuilt
            _ = ApplyAsync();
    }

    partial void OnHostChanged(string value) => QueueApply();
    partial void OnPortChanged(double value) => QueueApply();
    partial void OnUserNameChanged(string value) => QueueApply();
    partial void OnPasswordChanged(string value) => QueueApply();

    private void QueueApply()
    {
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    internal async Task ApplyAsync()
    {
        _applyTimer.Stop();
        if (HasHostError)
            return;

        var port = (int)Port;
        var host = Host.Trim();
        var settings = new ProxySettings(
            Mode,
            ProxySettings.IsValidHost(host) ? host : "",
            ProxySettings.IsValidPort(port) ? port : ProxySettings.DefaultPort,
            UserName.Trim(),
            Password);
        if (settings == _proxy.Settings)
            return;

        _proxy.Settings = settings;
        Log.Information("Proxy setting changed to {Proxy}", settings.ToString());
        try
        {
            await _store.SaveAsync(settings);
            SaveError = null;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not save the proxy settings");
            SaveError = $"Applied, but couldn't be saved for next launch: {ex.Message}";
        }
    }
}
