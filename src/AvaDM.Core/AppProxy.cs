using System.Net;

namespace AvaDM.Core;

/// <summary>
/// The proxy behind the app's one <see cref="HttpClient"/>. <see cref="SocketsHttpHandler"/> can't be given
/// another proxy after its first request, but it asks this object again for every request, so a new
/// <see cref="Settings"/> value applies at once to new requests. Connections already carrying a transfer keep
/// their route until they end.
/// </summary>
/// <param name="system">Answers for <see cref="ProxyMode.System"/>.</param>
public sealed class AppProxy(IWebProxy system) : IWebProxy, ICredentials
{
    private volatile ProxySettings _settings = new();

    public ProxySettings Settings
    {
        get => _settings;
        set => _settings = value;
    }

    /// <summary>The proxy for <paramref name="destination"/>, or <c>null</c> to connect directly. Must not throw:
    /// the handler treats an exception here as "no proxy", which would silently connect directly.</summary>
    public Uri? GetProxy(Uri destination)
    {
        var settings = _settings;
        return settings.Mode switch
        {
            ProxyMode.System => system.IsBypassed(destination) ? null : system.GetProxy(destination),
            ProxyMode.None => null,
            // This computer's own addresses mean something else on the other side of a proxy.
            _ => destination.IsLoopback ? null : settings.ProxyUri,
        };
    }

    public bool IsBypassed(Uri host) => false; // GetProxy answers null instead

    /// <summary>The handler reads this once, so it is this object and never the login itself.</summary>
    public ICredentials? Credentials
    {
        get => this;
        set => throw new NotSupportedException($"Set {nameof(Settings)} instead.");
    }

    /// <summary>The login for the proxy at <paramref name="uri"/>. Only the proxy it was entered for gets it.</summary>
    public NetworkCredential? GetCredential(Uri uri, string authType)
    {
        var settings = _settings;
        if (settings.Mode == ProxyMode.System)
            return system.Credentials?.GetCredential(uri, authType);

        return settings.ProxyUri is { } proxy && settings.UserName.Length > 0 && proxy.Host == uri.Host && proxy.Port == uri.Port
            ? new NetworkCredential(settings.UserName, settings.Password)
            : null;
    }

    /// <summary>The client for everything the app sends. No overall timeout: a download may take hours.</summary>
    public HttpClient CreateClient() =>
        new(new LookupHandler(this) { InnerHandler = new SocketsHttpHandler { Proxy = this } }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>The handler asks for the proxy synchronously on the caller's thread, and the system proxy may have to
    /// be looked up in another process. This does that lookup first, off the UI thread; the answer is cached.</summary>
    private sealed class LookupHandler(AppProxy proxy) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (proxy._settings.Mode == ProxyMode.System && request.RequestUri is { } uri)
                await Task.Run(() => proxy.GetProxy(uri), cancellationToken).ConfigureAwait(false);
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}
