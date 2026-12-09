namespace MapleTracker.Core.Tracking;

/// <summary>Over which stretch of play the rates in the panels are taken.</summary>
public enum RateWindow
{
    /// <summary>The last 5 minutes played: reacts fast, jumps with a single good drop.</summary>
    Recent,

    /// <summary>The last hour played (the whole session until an hour has been played).</summary>
    Hour,

    /// <summary>The whole session: steadiest.</summary>
    Session,
}

/// <summary>EXP, mesos picked up and profit per hour over one window; null where there is no rate yet.</summary>
public sealed record WindowRates(double? Exp, double? Mesos, double? Profit)
{
    public static readonly WindowRates None = new(null, null, null);
}

/// <summary>
/// The rates over all three windows at once: the panels show the chosen one, the stats window all three.
/// Built from what the session already counts and <see cref="RateHistory"/>'s minute samples, so nothing new is read.
/// </summary>
public sealed record RateSet(WindowRates Recent, WindowRates Hour, WindowRates Session)
{
    public static readonly RateSet None = new(WindowRates.None, WindowRates.None, WindowRates.None);

    public static readonly TimeSpan HourWindow = TimeSpan.FromHours(1);

    public WindowRates For(RateWindow window) => window switch
    {
        RateWindow.Hour => Hour,
        RateWindow.Session => Session,
        _ => Recent,
    };

    /// <summary>
    /// EXP over the last 5 minutes comes from <see cref="ExpTracker"/> (the same number time to level uses); the
    /// rest from <paramref name="history"/>. The session rates are the session's own.
    /// </summary>
    public static RateSet From(SessionSnapshot s, RateHistory history)
    {
        if (s.PlayTime < ExpTracker.MinRateTime) return None;
        var recent = history.Over(s, ExpTracker.RecentWindow) with { Exp = s.Exp.PerHourRecent };
        var hour = history.Over(s, HourWindow);
        var session = new WindowRates(s.Exp.PerHourSession, s.Mesos.PickedUpPerHour, s.Profit.ProfitPerHour);
        return new RateSet(recent, hour, session);
    }

    /// <summary>"last 5 min", "last hour", "session".</summary>
    public static string Label(RateWindow window) => window switch
    {
        RateWindow.Hour => "last hour",
        RateWindow.Session => "session",
        _ => "last 5 min",
    };

    /// <summary>"5 min", "1 h", "session": short enough for a panel line.</summary>
    public static string Short(RateWindow window) => window switch
    {
        RateWindow.Hour => "1 h",
        RateWindow.Session => "session",
        _ => "5 min",
    };

    /// <summary>The next window for the hotkey: 5 min → 1 h → session → 5 min.</summary>
    public static RateWindow Next(RateWindow window) => window switch
    {
        RateWindow.Recent => RateWindow.Hour,
        RateWindow.Hour => RateWindow.Session,
        _ => RateWindow.Recent,
    };
}
