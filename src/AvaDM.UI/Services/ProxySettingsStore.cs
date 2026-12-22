using System.Globalization;
using AvaDM.Core;
using Serilog;

namespace AvaDM.UI.Services;

/// <summary>Keeps the proxy choice for the next launch: the password in <see cref="SecretsRepository"/>, the rest in
/// <see cref="UiPreferencesRepository"/>.</summary>
public sealed class ProxySettingsStore(UiPreferencesRepository preferences, SecretsRepository secrets)
{
    private const string ModeKey = "Proxy.Mode";
    private const string HostKey = "Proxy.Host";
    private const string PortKey = "Proxy.Port";
    private const string UserNameKey = "Proxy.UserName";

    public async Task SaveAsync(ProxySettings settings)
    {
        await preferences.SetValueAsync(ModeKey, settings.Mode.ToString());
        await preferences.SetValueAsync(HostKey, settings.Host);
        await preferences.SetValueAsync(PortKey, settings.Port.ToString(CultureInfo.InvariantCulture));
        await preferences.SetValueAsync(UserNameKey, settings.UserName);
        await secrets.SetAsync(SecretsRepository.ProxyPasswordName, settings.Password);
    }

    /// <summary>What was saved, with the default for anything missing or malformed. A store that can't be read must not
    /// block startup, so it gives the defaults too.</summary>
    public async Task<ProxySettings> LoadAsync()
    {
        try
        {
            await secrets.InitializeAsync();
            var settings = new ProxySettings();
            var host = await preferences.GetValueAsync(HostKey) ?? "";
            var mode = Enum.TryParse<ProxyMode>(await preferences.GetValueAsync(ModeKey), out var storedMode) && Enum.IsDefined(storedMode)
                ? storedMode : settings.Mode;
            var port = int.TryParse(await preferences.GetValueAsync(PortKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var storedPort)
                && ProxySettings.IsValidPort(storedPort) ? storedPort : settings.Port;
            settings = new ProxySettings(mode, host, port, await preferences.GetValueAsync(UserNameKey) ?? "",
                await secrets.GetAsync(SecretsRepository.ProxyPasswordName) ?? "");
            return settings.UsesOwnProxy && !ProxySettings.IsValidHost(host) ? settings with { Mode = ProxyMode.System } : settings;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read the proxy settings; following the system's proxy");
            return new ProxySettings();
        }
    }
}
