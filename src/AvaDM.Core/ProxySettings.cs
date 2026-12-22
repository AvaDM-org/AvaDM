namespace AvaDM.Core;

/// <summary>How AvaDM reaches the network. The names are stored, so don't rename them.</summary>
public enum ProxyMode
{
    /// <summary>Follow the system's proxy, or connect directly if it has none.</summary>
    System,
    /// <summary>The HTTP proxy entered in Settings.</summary>
    Http,
    /// <summary>The SOCKS5 proxy entered in Settings.</summary>
    Socks,
    /// <summary>Always connect directly, even if the system has a proxy.</summary>
    None,
}

/// <summary>The proxy choice. Immutable, so <see cref="AppProxy"/> can swap it while requests are running.</summary>
public sealed record ProxySettings(
    ProxyMode Mode = ProxyMode.System, string Host = "", int Port = ProxySettings.DefaultPort, string UserName = "", string Password = "")
{
    public const int DefaultPort = 8080;

    public bool UsesOwnProxy => Mode is ProxyMode.Http or ProxyMode.Socks;

    /// <summary>The address of the proxy entered in Settings, or <c>null</c> when the mode doesn't use it.</summary>
    public Uri? ProxyUri => UsesOwnProxy ? new UriBuilder(Mode == ProxyMode.Socks ? "socks5" : "http", Host, Port).Uri : null;

    public static bool IsValidHost(string host) => Uri.CheckHostName(host) != UriHostNameType.Unknown;

    public static bool IsValidPort(int port) => port is >= 1 and <= 65535;

    /// <summary>Leaves out the login, so it can't end up in a log.</summary>
    public override string ToString() => UsesOwnProxy ? $"{Mode} {Host}:{Port}" : Mode.ToString();
}
