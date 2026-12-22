using System.Net;
using AvaDM.Core;
using AvaDM.UI.Services;
using AvaDM.UI.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AvaDM.UI.Tests;

public sealed class ProxyTests : IDisposable
{
    private static readonly ProxySettings Saved = new(ProxyMode.Socks, "proxy.example", 1080, "ava", "s3cret");

    private readonly string _dir = Directory.CreateTempSubdirectory("avadm-proxy-ui-").FullName;
    private readonly AppProxy _proxy = new(new WebProxy());

    private string DbPath => Path.Combine(_dir, "avadm.db");

    private async Task<(ProxySettingsStore Store, UiPreferencesRepository Preferences)> NewStoreAsync()
    {
        var preferences = new UiPreferencesRepository(DbPath);
        await preferences.InitializeAsync();
        var store = new ProxySettingsStore(preferences, new SecretsRepository(DbPath));
        await store.LoadAsync();
        return (store, preferences);
    }

    // ----- storage -----

    [Fact]
    public async Task Settings_AreRestored_WithThePasswordInItsOwnTable()
    {
        var (store, _) = await NewStoreAsync();
        Assert.Equal(new ProxySettings(), await store.LoadAsync());

        await store.SaveAsync(Saved);

        Assert.Equal(Saved, await (await NewStoreAsync()).Store.LoadAsync());
        Assert.Equal(0L, Count("SELECT COUNT(*) FROM UiPreferences WHERE Value LIKE '%s3cret%'"));
        Assert.Equal(1L, Count("SELECT COUNT(*) FROM Secrets WHERE Value = 's3cret'"));

        await store.SaveAsync(Saved with { Password = "" });
        Assert.Equal(0L, Count("SELECT COUNT(*) FROM Secrets"));
    }

    [Fact]
    public async Task TheDatabase_IsReadableByThisUserOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file permissions");
            return;
        }

        var (store, _) = await NewStoreAsync();
        await store.SaveAsync(Saved);

        foreach (var file in Directory.GetFiles(_dir))
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
    }

    [Fact]
    public async Task MalformedValues_FallBackToTheDefaults()
    {
        var (store, preferences) = await NewStoreAsync();
        await preferences.SetValueAsync("Proxy.Mode", "42");
        await preferences.SetValueAsync("Proxy.Port", "99999");
        Assert.Equal(new ProxySettings(), await store.LoadAsync());

        // An own proxy without a usable address can't be used.
        await preferences.SetValueAsync("Proxy.Mode", "Http");
        await preferences.SetValueAsync("Proxy.Host", "http://x");
        Assert.Equal(ProxyMode.System, (await store.LoadAsync()).Mode);
    }

    private long Count(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={DbPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    // ----- the Network page -----

    [Fact]
    public async Task OwnProxy_AppliesOnlyOnceItsAddressIsValid()
    {
        var (store, _) = await NewStoreAsync();
        _proxy.Settings = new ProxySettings(ProxyMode.None);
        var page = new ProxyViewModel(_proxy, store);

        page.ModeIndex = (int)ProxyMode.Http;
        Assert.True(page.ShowServer);
        foreach (var bad in new[] { "", "http://proxy.example", "proxy.example:3128" })
        {
            page.Host = bad;
            await page.ApplyAsync();
            Assert.True(page.HasHostError, bad);
            Assert.Equal(ProxyMode.None, _proxy.Settings.Mode);
        }

        page.Host = " proxy.example ";
        page.Port = 3128;
        await page.ApplyAsync();

        var expected = new ProxySettings(ProxyMode.Http, "proxy.example", 3128);
        Assert.False(page.HasHostError);
        Assert.Equal(expected, _proxy.Settings);
        Assert.Equal(expected, await store.LoadAsync());
    }

    [Fact]
    public async Task SwitchingTheProxyOff_KeepsItsAddressAndLogin()
    {
        var (store, _) = await NewStoreAsync();
        _proxy.Settings = Saved;
        var page = new ProxyViewModel(_proxy, store) { ModeIndex = (int)ProxyMode.None };
        await page.ApplyAsync();

        Assert.False(page.ShowServer);
        Assert.Null(_proxy.GetProxy(new Uri("https://example.com")));
        Assert.Equal(Saved with { Mode = ProxyMode.None }, await store.LoadAsync());
    }

    // ----- the desktop's proxy -----

    [Theory]
    [InlineData("http://127.0.0.1:10809", "http://127.0.0.1:10809/")]
    [InlineData("socks://10.0.0.1:1080", "socks5://10.0.0.1:1080/")]
    [InlineData("quic://10.0.0.1:1|socks4a://10.0.0.1:1080", "socks4a://10.0.0.1:1080/")]
    [InlineData("direct://|http://10.0.0.1:80", null)]
    [InlineData("", null)]
    public void DesktopAnswer_IsParsed(string choices, string? expected) =>
        Assert.Equal(expected, SystemProxy.Parse(choices.Split('|'))?.AbsoluteUri);

    [Fact]
    public void Desktop_IsAskedOncePerServer_AndNeverSeesTheWholeLink()
    {
        var asked = new List<string>();
        var system = new SystemProxy(uri => { asked.Add(uri.AbsoluteUri); return Task.FromResult(new[] { "http://ava:p%40ss@10.0.0.1:3128" }); });

        var proxy = system.GetProxy(new Uri("https://me:pw@example.com/private?token=1"));
        system.GetProxy(new Uri("https://example.com/other"));

        Assert.Equal(["https://example.com/"], asked);
        Assert.Equal(3128, proxy!.Port);
        Assert.Equal("p@ss", system.GetCredential(new Uri("http://10.0.0.1:3128"), "Basic")?.Password);
        Assert.Null(system.GetCredential(new Uri("http://10.0.0.2:3128"), "Basic"));
    }

    [Fact]
    public void WithoutTheDesktopService_ThereIsNoProxy() =>
        Assert.Null(new SystemProxy(_ => throw new InvalidOperationException("no session bus")).GetProxy(new Uri("https://example.com")));

    // ----- link check -----

    [Fact]
    public async Task LinkCheck_NamesTheProxyThatCantBeReached()
    {
        _proxy.Settings = new ProxySettings(ProxyMode.Http, "127.0.0.1", 1);
        using var client = _proxy.CreateClient();
        var result = await new LinkProbe(client, _proxy.GetProxy).ProbeAsync(new Uri("http://example.invalid/x"), TestContext.Current.CancellationToken);
        Assert.Equal("Couldn't reach the proxy (127.0.0.1:1)", result.Summary);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
