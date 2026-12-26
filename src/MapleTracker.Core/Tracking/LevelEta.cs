using MapleTracker.Core.Parsing;
using MapleTracker.Core.Settings;

namespace MapleTracker.Core.Tracking;

/// <summary>
/// Time to next level. <see cref="Time"/> and <see cref="At"/> are null while idle or before the rate is known
/// (the first minute); <see cref="KillsToLevel"/> is set when the EXP per kill on this map is known.
/// </summary>
public sealed record LevelEta(TimeSpan? Time, DateTimeOffset? At, long? KillsToLevel, double Rate);

public static class LevelEtas
{
    /// <summary>Kills on a map needed before its EXP per kill is trusted for "kills to level".</summary>
    public const int MinKillsForAverage = 5;

    /// <summary>The EXP/h that <paramref name="basis"/> stands for: 0 when it isn't known (yet).</summary>
    public static double RateFor(LevelEtaBasis basis, ExpStats exp, IReadOnlyList<StatTimerSnapshot> timers)
    {
        var timer = basis - LevelEtaBasis.Timer1;
        return basis switch
        {
            LevelEtaBasis.Recent => exp.PerHourRecent,
            LevelEtaBasis.Session => exp.PerHourSession,
            _ when timer >= 0 && timer < timers.Count => timers[timer].ExpPerHour,
            _ => 0,
        };
    }

    public static LevelEta Compute(SessionSnapshot s, LevelEtaBasis basis, IReadOnlyList<StatTimerSnapshot> timers)
    {
        var rate = RateFor(basis, s.Exp, timers);
        var idle = s.Idle is { IsIdle: true };
        var time = s.Exp.ExpToLevel is { } toGo && rate > 0 && !idle ? Hours(toGo / rate) : null;
        // The bar shows only a percentage and the level isn't known: the time still follows from the percentage.
        if (s.Exp is { ExpToLevel: null, CurrentPercent: { } percent, PercentPerHour: > 0 and var percentRate } && !idle)
            time = Hours((double)(100 - percent) / percentRate);
        var perKill = s.Kills is { } k && s.MapName is { } map ? ExpPerKill(k, map) : null;
        long? kills = s.Exp.ExpToLevel is { } need && perKill is > 0 ? (long)Math.Ceiling(need / perKill.Value) : null;
        return new LevelEta(time, time is { } t ? s.At + t : null, kills, rate);
    }

    /// <summary>A time from hours; null when it isn't a real time or over a year away (that's no rate, not a time).</summary>
    public static TimeSpan? Hours(double hours) =>
        double.IsFinite(hours) && hours >= 0 && hours <= 24 * 365 ? TimeSpan.FromHours(hours) : null;

    /// <summary>The average EXP per kill seen on a map, once <see cref="MinKillsForAverage"/> kills were seen there.</summary>
    public static double? ExpPerKill(KillStats kills, string map)
    {
        long count = 0, exp = 0;
        foreach (var (name, amounts) in kills.AmountsByMap)
        {
            if (!MapNames.Same(name, map)) continue;
            foreach (var (each, n) in amounts)
            {
                count += n;
                exp += each * n;
            }
        }
        return count >= MinKillsForAverage ? exp / (double)count : null;
    }
}
