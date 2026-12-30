namespace MapleTracker.Core.Network;

/// <summary>
/// Where shared counts go (docs/shared-data/APP-CLIENT.md). <see cref="Host"/> is null until the server is live: then
/// sharing is unavailable and nothing can be sent. Setting it is a deploy step, together with <see cref="AllowedHosts"/>
/// and the README's promise (a test checks they go together).
/// </summary>
public static class PoolEndpoint
{
    /// <summary>The one host shared counts are sent to, over HTTPS. Null: not live yet.</summary>
    public const string? Host = null;

    /// <summary>
    /// Development only: in Debug builds, <c>MAPLETRACKER_POOL_DEV=http://localhost:8787</c> points the app at a Worker
    /// running on this PC (<c>wrangler dev</c>). Only localhost is accepted. Release builds never read it.
    /// </summary>
    public const string DevVariable = "MAPLETRACKER_POOL_DEV";

    /// <summary>The base address to send to, or null when sharing is unavailable.</summary>
    public static Uri? Current { get; } = Resolve(Host, DevOverride());

    internal static Uri? Resolve(string? host, string? devOverride)
    {
#if DEBUG
        if (ParseDev(devOverride) is { } dev) return dev;
#endif
        return host is null ? null : new Uri($"https://{host}/");
    }

    private static string? DevOverride()
    {
#if DEBUG
        return Environment.GetEnvironmentVariable(DevVariable);
#else
        return null;
#endif
    }

#if DEBUG
    /// <summary>A local Worker's address (http or https, localhost only, with its port), or null for anything else.</summary>
    internal static Uri? ParseDev(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!IsLocal(uri) || uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            return null;
        return new Uri($"{uri.Scheme}://{uri.Authority}/");
    }

    private static bool IsLocal(Uri uri) =>
        uri.Host is "localhost" or "127.0.0.1" or "[::1]" && uri.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;
#endif

    /// <summary>
    /// A base address <see cref="PoolClient"/> may use: HTTPS on the default port, no credentials, nothing after the host;
    /// or, in Debug builds only, a local Worker.
    /// </summary>
    internal static bool IsValidBase(Uri uri)
    {
#if DEBUG
        if (ParseDev(uri.OriginalString) == uri) return true;
#endif
        return uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)
               && uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.HostNameType == UriHostNameType.Dns;
    }
}
