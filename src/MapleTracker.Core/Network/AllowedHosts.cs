namespace MapleTracker.Core.Network;

/// <summary>
/// The complete list of hosts this program is ever allowed to contact.
/// <para>
/// henesys.gg and meso.watch are deliberately absent: their published terms do not allow
/// automated access. They are only ever opened by the user, in their own browser.
/// </para>
/// </summary>
public static class AllowedHosts
{
    /// <summary>Each host, with the only path it may be asked for (null: any path on it).</summary>
    private static readonly Dictionary<string, string?> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["meowdb.com"] = null,
        // Game data (monsters, maps, items, NPC prices, icons): docs/MAPLESTORY-IO-PLAN.md.
        ["maplestory.io"] = null,
        // Free Market prices, with the player's own API key: CozyMarkets/CozyMarketsClient.cs.
        ["cozy.markets"] = null,
        // New versions (Updates/UpdateClient.cs): asks which is this project's newest release.
        ["api.github.com"] = $"/repos/{AppInfo.Repository}/releases/",
        // The update itself, only when the player chooses to update: this project's own release files, nothing else on GitHub.
        ["github.com"] = $"/{AppInfo.Repository}/releases/download/",
        // Where github.com sends a release download: signed, short-lived links to the file itself.
        ["objects.githubusercontent.com"] = "/github-production-release-asset",
        ["release-assets.githubusercontent.com"] = "/github-production-release-asset",
    };

    public static IReadOnlyCollection<string> All => Hosts.Keys;

    /// <summary>HTTPS only, default port only, exact host match only (no subdomains), and only the host's own path.</summary>
    public static bool IsAllowed(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && string.IsNullOrEmpty(uri.UserInfo)
        && Hosts.TryGetValue(uri.IdnHost, out var path)
        && (path is null || uri.AbsolutePath.StartsWith(path, StringComparison.Ordinal));
}
