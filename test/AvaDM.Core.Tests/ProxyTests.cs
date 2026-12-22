using System.Net;
using System.Net.Sockets;
using System.Text;
using AvaDM.Core;
using Xunit;

namespace AvaDM.Core.Tests;

/// <summary>Drives the app's real client through small proxies on this computer: the routing, the login and above all
/// the wording of a refused SOCKS login are .NET behavior that a stub handler wouldn't show.</summary>
public sealed class ProxyTests : IDisposable
{
    private static readonly Uri Link = new("http://example.invalid/file.bin");

    private readonly string _dir = Directory.CreateTempSubdirectory("avadm-proxy-").FullName;
    private readonly TestProxy _http = new(socks: false);
    private readonly TestProxy _socks = new(socks: true);
    private readonly FakeSystemProxy _system = new();
    private readonly AppProxy _proxy;
    private readonly HttpClient _client;

    public ProxyTests()
    {
        _proxy = new AppProxy(_system);
        _client = _proxy.CreateClient();
    }

    private ProxySettings Own(ProxyMode mode, string user = "", string password = "") =>
        new(mode, "127.0.0.1", (mode == ProxyMode.Socks ? _socks : _http).Port, user, password);

    private Task<string> GetAsync() => _client.GetStringAsync(Link, TestContext.Current.CancellationToken);

    [Fact]
    public async Task ChangingTheMode_AppliesToTheNextRequest()
    {
        _system.Proxy = new Uri($"http://127.0.0.1:{_http.Port}");
        Assert.Equal("http proxy", await GetAsync());

        _proxy.Settings = Own(ProxyMode.Socks);
        Assert.Equal("socks proxy", await GetAsync());

        _proxy.Settings = Own(ProxyMode.Http);
        Assert.Equal("http proxy", await GetAsync());

        // Direct: nobody answers for example.invalid, although the system has a proxy.
        _proxy.Settings = new ProxySettings(ProxyMode.None);
        await Assert.ThrowsAsync<HttpRequestException>(GetAsync);
    }

    [Fact]
    public async Task Socks_LeavesTheNameLookupToTheProxy()
    {
        _proxy.Settings = Own(ProxyMode.Socks);
        await GetAsync();
        Assert.Equal("example.invalid", _socks.LastHost);
    }

    [Fact]
    public async Task AnUnreachableProxy_IsNotReplacedByADirectConnection()
    {
        _proxy.Settings = new ProxySettings(ProxyMode.Http, "127.0.0.1", 1);
        // By IP address but not a loopback one, so the proxy applies.
        var failure = await Assert.ThrowsAsync<HttpRequestException>(
            () => _client.GetStringAsync("http://192.0.2.1/", TestContext.Current.CancellationToken));
        Assert.Contains("127.0.0.1:1", failure.Message);
    }

    [Fact]
    public async Task ThisComputer_IsReachedWithoutTheOwnProxy()
    {
        _proxy.Settings = new ProxySettings(ProxyMode.Http, "127.0.0.1", 1);
        Assert.Equal("http proxy", await _client.GetStringAsync($"http://localhost:{_http.Port}/", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(ProxyMode.Http)]
    [InlineData(ProxyMode.Socks)]
    public async Task Login_IsUsed_AndCanBeCorrectedWithoutANewClient(ProxyMode mode)
    {
        _http.Login = _socks.Login = "ava:secret";

        foreach (var wrong in new[] { Own(mode), Own(mode, "ava", "nope") })
        {
            _proxy.Settings = wrong;
            var failure = await Assert.ThrowsAsync<HttpRequestException>(GetAsync);
            Assert.True(ProxyErrors.IsLoginRefused(failure), failure.ToString());
            Assert.Equal(ProxyErrors.LoginRefused, ProxyErrors.Describe(failure));
        }

        _proxy.Settings = Own(mode, "ava", "secret");
        Assert.EndsWith("proxy", await GetAsync());
    }

    [Fact]
    public async Task AServerTheSocksProxyCantReach_IsNotALoginProblem()
    {
        _socks.RefuseConnections = true;
        _proxy.Settings = Own(ProxyMode.Socks);
        var failure = await Assert.ThrowsAsync<HttpRequestException>(GetAsync);
        Assert.False(ProxyErrors.IsLoginRefused(failure), failure.ToString());
        Assert.Equal("The proxy couldn't connect to the server.", ProxyErrors.Describe(failure));
    }

    [Fact]
    public void TheLogin_IsOnlyGivenToTheProxyItWasEnteredFor()
    {
        _proxy.Settings = new ProxySettings(ProxyMode.Http, "proxy.example", 3128, "ava", "secret");
        Assert.Equal("secret", _proxy.GetCredential(new Uri("http://proxy.example:3128"), "Basic")?.Password);
        Assert.Null(_proxy.GetCredential(new Uri("http://proxy.example:3129"), "Basic"));
        Assert.Null(_proxy.GetCredential(new Uri("http://other.example:3128"), "Basic"));
        Assert.DoesNotContain("secret", _proxy.Settings.ToString());
    }

    [Theory]
    [InlineData(ProxyMode.Http)]
    [InlineData(ProxyMode.Socks)]
    public async Task ADownload_DoesNotRetryARefusedLogin(ProxyMode mode)
    {
        _http.Login = _socks.Login = "ava:secret";
        _proxy.Settings = Own(mode, "ava", "nope");
        using var manager = new DownloadManager(_client, new DownloadSettings
        {
            RepositoryPath = Path.Combine(_dir, "avadm.db"),
            DefaultDownloadDirectory = _dir,
            DefaultRetryBaseDelay = TimeSpan.FromMinutes(1), // a retry would outlast the test
        });

        var added = await manager.AddDownloadAsync(Link, Path.Combine(_dir, "file.bin"));
        await Assert.ThrowsAsync<HttpRequestException>(
            () => added.Handle!.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        for (var i = 0; i < 200 && manager.GetActiveHandle(added.Id!.Value) is not null; i++)
            await Task.Delay(25, TestContext.Current.CancellationToken);
        Assert.Null(manager.GetTimeUntilAutoRetry(added.Id!.Value));
    }

    public void Dispose()
    {
        _client.Dispose();
        _http.Dispose();
        _socks.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed class FakeSystemProxy : IWebProxy
    {
        public Uri? Proxy { get; set; }
        public ICredentials? Credentials { get; set; }
        public Uri? GetProxy(Uri destination) => Proxy;
        public bool IsBypassed(Uri host) => Proxy is null;
    }

    /// <summary>An HTTP or SOCKS5 proxy that answers every request itself instead of forwarding it.</summary>
    private sealed class TestProxy : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly bool _socks;

        /// <summary>"user:password", or null when no login is needed.</summary>
        public string? Login { get; set; }
        public bool RefuseConnections { get; set; }
        public string? LastHost { get; private set; }
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public TestProxy(bool socks)
        {
            _socks = socks;
            _listener.Start();
            _ = AcceptAsync();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                    _ = ServeAsync(await _listener.AcceptTcpClientAsync());
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    if (_socks && !await GreetAsync(stream))
                        return;
                    while (await ReadHeadAsync(stream) is { } head)
                    {
                        if (!_socks && Login is not null
                            && !head.Contains("Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes(Login)), StringComparison.Ordinal))
                            await WriteAsync(stream, "407 Proxy Authentication Required", "", "Proxy-Authenticate: Basic realm=\"test\"\r\n");
                        else
                            await WriteAsync(stream, "200 OK", _socks ? "socks proxy" : "http proxy");
                    }
                }
                catch (IOException) { }
            }
        }

        private async Task<bool> GreetAsync(NetworkStream stream)
        {
            var methods = await ReadAsync(stream, (await ReadAsync(stream, 2))[1]);
            if (Login is null)
                await stream.WriteAsync(new byte[] { 5, 0 });
            else if (!methods.Contains((byte)2))
            {
                await stream.WriteAsync(new byte[] { 5, 0xFF });
                return false;
            }
            else
            {
                await stream.WriteAsync(new byte[] { 5, 2 });
                var user = Encoding.ASCII.GetString(await ReadAsync(stream, (await ReadAsync(stream, 2))[1]));
                var password = Encoding.ASCII.GetString(await ReadAsync(stream, (await ReadAsync(stream, 1))[0]));
                var accepted = $"{user}:{password}" == Login;
                await stream.WriteAsync(new byte[] { 1, (byte)(accepted ? 0 : 1) });
                if (!accepted)
                    return false;
            }

            var addressType = (await ReadAsync(stream, 4))[3];
            var address = await ReadAsync(stream, addressType switch { 3 => (await ReadAsync(stream, 1))[0], 1 => 4, _ => 16 });
            LastHost = addressType == 3 ? Encoding.ASCII.GetString(address) : new IPAddress(address).ToString();
            await ReadAsync(stream, 2);
            await stream.WriteAsync(new byte[] { 5, (byte)(RefuseConnections ? 4 : 0), 0, 1, 0, 0, 0, 0, 0, 0 });
            return !RefuseConnections;
        }

        private static async Task<byte[]> ReadAsync(NetworkStream stream, int count)
        {
            var buffer = new byte[count];
            await stream.ReadExactlyAsync(buffer);
            return buffer;
        }

        private static async Task<string?> ReadHeadAsync(NetworkStream stream)
        {
            var head = new StringBuilder();
            var one = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (await stream.ReadAsync(one) == 0)
                    return null;
                head.Append((char)one[0]);
            }
            return head.ToString();
        }

        private static async Task WriteAsync(NetworkStream stream, string status, string body, string headers = "") =>
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\n{headers}\r\n{body}"));

        public void Dispose() => _listener.Dispose();
    }
}
