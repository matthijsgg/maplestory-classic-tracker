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
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "meowdb.com",
        // Game data (monsters, maps, items, NPC prices, icons): docs/MAPLESTORY-IO-PLAN.md.
        "maplestory.io",
        // Free Market prices, with the player's own API key: CozyMarkets/CozyMarketsClient.cs.
        "cozy.markets",
    };

    public static IReadOnlyCollection<string> All => Hosts;

    /// <summary>HTTPS only, default port only, exact host match only (no subdomains).</summary>
    public static bool IsAllowed(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && string.IsNullOrEmpty(uri.UserInfo)
        && Hosts.Contains(uri.IdnHost);
}
