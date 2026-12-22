using System.Collections.Concurrent;
using System.Net;
using Serilog;
using Tmds.DBus.Protocol;

namespace AvaDM.UI.Services;

/// <summary>
/// The system's proxy. .NET's own <see cref="HttpClient.DefaultProxy"/> covers Windows and macOS, but on Linux it only
/// reads the proxy environment variables and misses what is set in the desktop's network settings. There, when no
/// variable is set, this asks the desktop's <c>org.freedesktop.portal.ProxyResolver</c> service, which knows the
/// settings of whichever desktop is running. Without that service there is no proxy to follow.
/// </summary>
public sealed class SystemProxy(Func<Uri, Task<string[]>> lookup) : IWebProxy, ICredentials
{
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(30);
    private static readonly string[] Variables = ["http_proxy", "https_proxy", "all_proxy", "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY"];

    private readonly ConcurrentDictionary<string, (Uri? Proxy, long ExpiresAt)> _cache = new();

    public static IWebProxy Create() =>
        OperatingSystem.IsLinux() && Variables.All(name => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)))
            ? new SystemProxy(LookupInDesktopAsync)
            : HttpClient.DefaultProxy;

    public ICredentials? Credentials
    {
        get => this;
        set => throw new NotSupportedException();
    }

    public bool IsBypassed(Uri host) => false; // GetProxy answers null instead

    /// <summary>Waits for the desktop's answer the first time and every 30 s, so call it off the UI thread.</summary>
    public Uri? GetProxy(Uri destination)
    {
        // Only the server's address leaves the process: a link's path and query can hold secrets.
        var server = destination.GetLeftPart(UriPartial.Authority);
        if (!string.IsNullOrEmpty(destination.UserInfo))
            server = $"{destination.Scheme}://{destination.Authority}";

        var known = _cache.TryGetValue(server, out var cached);
        if (known && Environment.TickCount64 < cached.ExpiresAt)
            return cached.Proxy;

        var proxy = cached.Proxy; // kept if the desktop doesn't answer this time
        try
        {
            proxy = Parse(Task.Run(() => lookup(new Uri(server))).WaitAsync(LookupTimeout).GetAwaiter().GetResult());
            if (!known || proxy != cached.Proxy)
                Log.Information("System proxy for {Server}: {Proxy}", server, proxy is null ? "none" : $"{proxy.Scheme}://{proxy.Authority}");
        }
        catch (Exception ex)
        {
            if (!known)
                Log.Warning("Couldn't ask the desktop for its proxy ({Reason}); connecting directly", ex.Message);
        }

        _cache[server] = (proxy, Environment.TickCount64 + (long)CacheTime.TotalMilliseconds);
        return proxy;
    }

    /// <summary>A login the desktop gave as part of the proxy's address (<c>http://user:password@host:port</c>).</summary>
    public NetworkCredential? GetCredential(Uri uri, string authType)
    {
        var login = _cache.Values.Select(entry => entry.Proxy)
            .FirstOrDefault(proxy => proxy is { UserInfo.Length: > 0 } && proxy.Host == uri.Host && proxy.Port == uri.Port)?.UserInfo.Split(':', 2);
        return login is null ? null : new NetworkCredential(Uri.UnescapeDataString(login[0]), login.Length > 1 ? Uri.UnescapeDataString(login[1]) : "");
    }

    /// <summary>The first choice in the desktop's list that .NET can use; <c>null</c> means connect directly.</summary>
    internal static Uri? Parse(IEnumerable<string> choices)
    {
        foreach (var choice in choices)
        {
            if (choice.StartsWith("direct:", StringComparison.OrdinalIgnoreCase))
                return null;
            // "socks" leaves the version open; 5 is what everything speaks today.
            var address = choice.StartsWith("socks://", StringComparison.OrdinalIgnoreCase) ? "socks5" + choice[5..] : choice;
            if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.Length > 0 && uri.Port > 0
                && uri.Scheme is "http" or "https" or "socks4" or "socks4a" or "socks5")
                return uri;
        }
        return null;
    }

    private static async Task<string[]> LookupInDesktopAsync(Uri destination)
    {
        using var connection = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("no session bus"));
        await connection.ConnectAsync();
        return await connection.CallMethodAsync(CreateRequest(), static (message, _) => message.GetBodyReader().ReadArrayOfString(), null);

        MessageBuffer CreateRequest()
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader("org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop",
                "org.freedesktop.portal.ProxyResolver", "Lookup", "s", MessageFlags.None);
            writer.WriteString(destination.AbsoluteUri);
            return writer.CreateMessage();
        }
    }
}
