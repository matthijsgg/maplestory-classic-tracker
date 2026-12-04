namespace MapleTracker.Core.GameData;

/// <summary>
/// Game data from maplestory.io (docs/MAPLESTORY-IO-PLAN.md). On by default: the site has no approval step. Off
/// means no requests at all; what is cached on this PC is still used.
/// </summary>
public sealed class GameDataSettings
{
    /// <summary>"Download game data from maplestory.io".</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The Classic World build last picked (<see cref="GameDataVersion"/>), e.g. "1.2"; null until one is.</summary>
    public string? Version { get; set; }

    /// <summary>When the list of builds was last fetched.</summary>
    public DateTimeOffset? VersionCheckedAt { get; set; }
}

public enum GameDataStatus
{
    /// <summary>Switched off: nothing is sent; cached data is still used.</summary>
    Off,

    /// <summary>maplestory.io answered 429 or 403: nothing more is sent until MapleTracker starts again.</summary>
    Blocked,

    /// <summary>On.</summary>
    On,
}
