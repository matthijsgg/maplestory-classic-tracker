using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Tests;

/// <summary>Hand-made session snapshots, for code that only reads them.</summary>
internal static class Snapshots
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    public static SessionSnapshot Make(
        DateTimeOffset? at = null,
        TimeSpan? play = null,
        long exp = 0,
        long mesos = 0,
        long profit = 0,
        string? map = "Ant Tunnel I",
        bool idle = false,
        long? currentExp = null,
        decimal? percent = null,
        long? toLevel = null,
        double perHourRecent = 0,
        double perHourSession = 0,
        int levelUps = 0,
        IReadOnlyList<DropLine>? drops = null,
        long potionCost = 0,
        long? netMesos = null,
        KillStats? kills = null)
    {
        var when = at ?? T0;
        return new SessionSnapshot(
            when,
            play ?? TimeSpan.Zero,
            new ExpStats(currentExp, percent, toLevel, exp, 0, perHourRecent, perHourSession, null, levelUps, 0),
            new MesoStats(null, netMesos, mesos, 0, null),
            drops ?? [],
            new ProfitStats(mesos, 0, null, potionCost, profit, 0, 0),
            new Dictionary<string, long>(),
            map,
            null, null, null, null,
            Kills: kills,
            Idle: new IdleState(idle, idle ? when.AddMinutes(-3) : null, TimeSpan.Zero, true));
    }
}
