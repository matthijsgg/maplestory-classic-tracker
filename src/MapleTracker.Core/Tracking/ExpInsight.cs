namespace MapleTracker.Core.Tracking;

/// <summary>Where the last 5 minutes' EXP/h stands against the session's.</summary>
public enum RateTrend
{
    /// <summary>Too early, idle, or no rate yet: no arrow.</summary>
    Unknown,
    Up,
    Steady,
    Down,
}

/// <summary>
/// Small derived numbers for the panels and the Overview: the rate trend arrow, the share of a
/// level per hour, what each EXP point cost, the share of time spent active and what deaths cost.
/// </summary>
public static class ExpInsight
{
    /// <summary>The last 5 minutes must differ from the session's rate by this share to count as up or down.</summary>
    public const double TrendBand = 0.10;

    /// <summary>Play time before the arrow shows: before it, the 5-minute and session rates are nearly the same data.</summary>
    public static readonly TimeSpan MinTrendPlayTime = TimeSpan.FromMinutes(10);

    /// <summary>The arrow: the last 5 minutes against the session, ±<see cref="TrendBand"/>.</summary>
    public static RateTrend Trend(ExpStats exp, TimeSpan playTime, bool idle)
    {
        if (idle || playTime < MinTrendPlayTime || exp.PerHourSession <= 0) return RateTrend.Unknown;
        var ratio = exp.PerHourRecent / exp.PerHourSession;
        return ratio >= 1 + TrendBand ? RateTrend.Up : ratio <= 1 - TrendBand ? RateTrend.Down : RateTrend.Steady;
    }

    /// <summary>The EXP the current level needs (EXP so far + EXP to go), from the status bar.</summary>
    public static long? Requirement(ExpStats exp) =>
        exp is { CurrentExp: { } cur, ExpToLevel: { } toGo } && cur + toGo > 0 ? cur + toGo : null;

    /// <summary>How much of a level an EXP/h rate is, in percent per hour: 1.24M/h of a 6.2M level → 20%/h.</summary>
    public static double? LevelPercentPerHour(double expPerHour, long? requirement) =>
        requirement is > 0 && expPerHour > 0 ? expPerHour * 100 / requirement.Value : null;

    /// <summary>
    /// What each EXP point cost in mesos (potions used): never positive, −0.12 = 12 mesos per 100 EXP; null before any
    /// EXP.
    /// </summary>
    public static double? CostPerExp(long cost, long exp) => exp > 0 ? -Math.Max(0, cost) / (double)exp : null;

    /// <summary>
    /// Play time as a share of play time plus idle time (auto-pause); null when auto-pause was off for part of the
    /// session (idle time then counts as play time, so there's nothing to compare) or nothing was played.
    /// </summary>
    public static double? ActiveShare(TimeSpan playTime, IdleState? idle)
    {
        if (idle is not { AutoPauseOn: true }) return null;
        var all = playTime + idle.Total;
        return all > TimeSpan.Zero ? playTime / all : null;
    }

    /// <summary>EXP lost to deaths as play time at <paramref name="expPerHour"/>: "−9 min of grinding".</summary>
    public static TimeSpan? DeathCost(long lost, double expPerHour) =>
        lost > 0 && expPerHour > 0 ? LevelEtas.Hours(lost / expPerHour) : null;
}
