namespace MapleTracker.Core.CozyMarkets;

/// <summary>
/// Free Market prices from Cozy Markets (https://cozy.markets/developers), with the player's own API key.
/// Nothing is sent until a key is entered.
/// </summary>
public sealed class CozyMarketsSettings
{
    /// <summary>"Use Cozy Markets prices". Off: nothing is sent and its prices aren't used.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Whose Free Market: a <see cref="CozyWorlds"/> id ("zenith", "windia").</summary>
    public string World { get; set; } = CozyWorlds.Default;

    /// <summary>
    /// The API key, encrypted by the app for this Windows user (DPAPI), so a copied settings file doesn't give it away.
    /// Never stored in plain text, never in the repository: each player enters their own.
    /// </summary>
    public string? ProtectedKey { get; set; }
}

/// <summary>The game worlds Cozy Markets has prices for. Each world has its own Free Market.</summary>
public static class CozyWorlds
{
    public const string Zenith = "zenith";
    public const string Windia = "windia";

    /// <summary>Zenith: where we play.</summary>
    public const string Default = Zenith;

    /// <summary>Id (sent as <c>?world=</c>) and the name shown.</summary>
    public static IReadOnlyList<(string Id, string Name)> All { get; } = [(Zenith, "Zenith"), (Windia, "Windia")];

    /// <summary>A known world id; <see cref="Default"/> for anything else.</summary>
    public static string Normalize(string? id)
    {
        var trimmed = id?.Trim().ToLowerInvariant();
        return All.Any(w => w.Id == trimmed) ? trimmed! : Default;
    }

    public static string NameOf(string? id)
    {
        var normalized = Normalize(id);
        return All.First(w => w.Id == normalized).Name;
    }
}

public enum CozyMarketsStatus
{
    /// <summary>No API key entered: nothing is sent.</summary>
    NoKey,

    /// <summary>Switched off: nothing is sent and its prices aren't used.</summary>
    Off,

    /// <summary>cozy.markets answered 401: the key isn't (or no longer) valid. Stopped until another key is entered.</summary>
    KeyRefused,

    /// <summary>cozy.markets answered 403: the app isn't approved any more. Stopped until another key is entered.</summary>
    NotApproved,

    On,
}
