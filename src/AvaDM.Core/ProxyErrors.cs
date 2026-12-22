using System.Net;

namespace AvaDM.Core;

/// <summary>Recognizes failures caused by the proxy rather than by the server.</summary>
public static class ProxyErrors
{
    public const string LoginRefused = "The proxy refused the login. Check it in Settings > Network.";

    /// <summary>The proxy wants a login, or didn't accept the one it got. Trying again can't help.</summary>
    public static bool IsLoginRefused(Exception? exception) =>
        exception is HttpRequestException http
        && (http.StatusCode == HttpStatusCode.ProxyAuthenticationRequired
            // A SOCKS refusal has no code of its own, and its exception type is internal to .NET: only the text tells
            // it from a server the proxy couldn't reach. ProxyTests fails if a new .NET version words it differently.
            || (http.HttpRequestError == HttpRequestError.ProxyTunnelError
                && http.InnerException?.Message.Contains("authenticat", StringComparison.OrdinalIgnoreCase) == true));

    /// <summary>What to tell the user about a failure the proxy caused, or <c>null</c> if it wasn't the proxy.</summary>
    public static string? Describe(Exception? exception) => exception switch
    {
        _ when IsLoginRefused(exception) => LoginRefused,
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } => "The proxy couldn't connect to the server.",
        _ => null,
    };
}
