namespace MapleTracker.Core.Tracking;

/// <summary>What one timer has counted while it was running.</summary>
public sealed record StatTimerSnapshot(
    string Name,
    bool Running,
    TimeSpan Elapsed,
    long Exp,
    long Mesos,
    long Items,
    long Profit,
    double ExpPerHour,
    double MesosPerHour,
    double ProfitPerHour,
    long Kills = 0,
    double KillsPerHour = 0);

/// <summary>
/// A stopwatch with its own stats: it counts EXP, kills, mesos, items and profit gained only while it runs. Two of
/// them (<see cref="StatTimers"/>) let you time two things separately, such as one training spot and one
/// buff, independently of the session and of each other.
/// </summary>
public sealed class StatTimer(string name)
{
    private TimeSpan _accumulated;
    private DateTimeOffset? _runningSince;
    private long _exp, _mesos, _items, _profit, _kills;

    public string Name { get; set; } = name;

    public bool Running => _runningSince is not null;

    public void Start(DateTimeOffset now) => _runningSince ??= now;

    public void Pause(DateTimeOffset now)
    {
        if (_runningSince is not { } since) return;
        _accumulated += now - since;
        _runningSince = null;
    }

    public void Toggle(DateTimeOffset now)
    {
        if (Running) Pause(now);
        else Start(now);
    }

    /// <summary>Back to zero. A running timer keeps running from zero.</summary>
    public void Reset(DateTimeOffset now)
    {
        _accumulated = TimeSpan.Zero;
        if (_runningSince is not null) _runningSince = now;
        _exp = _mesos = _items = _profit = _kills = 0;
    }

    internal void Add(SessionTotals delta)
    {
        if (!Running) return;
        _exp += delta.Exp;
        _mesos += delta.Mesos;
        _items += delta.Items;
        _profit += delta.Profit;
        _kills += delta.Kills;
    }

    public StatTimerSnapshot Snapshot(DateTimeOffset now)
    {
        var elapsed = _accumulated + (_runningSince is { } since ? now - since : TimeSpan.Zero);
        var hours = elapsed.TotalHours;
        double PerHour(long v) => hours >= 1.0 / 60 ? v / hours : 0; // no rate for the first minute
        return new StatTimerSnapshot(Name, Running, elapsed, _exp, _mesos, _items, _profit,
            PerHour(_exp), PerHour(_mesos), PerHour(_profit), _kills, PerHour(_kills));
    }
}

/// <summary>Running totals of a session that the timers take their share of.</summary>
internal readonly record struct SessionTotals(long Exp, long Mesos, long Items, long Profit, long Kills)
{
    public static SessionTotals From(SessionSnapshot s) =>
        new(s.Exp.GainedSession, s.Mesos.PickedUp, s.Drops.Sum(d => d.Count), s.Profit.Profit, s.Kills?.Total ?? 0);

    public static SessionTotals operator -(SessionTotals a, SessionTotals b) =>
        new(a.Exp - b.Exp, a.Mesos - b.Mesos, a.Items - b.Items, a.Profit - b.Profit, a.Kills - b.Kills);
}

/// <summary>
/// Two independent timers fed from the session's snapshots. Resetting the session does not reset them:
/// they keep what they counted and go on counting from the new session.
/// </summary>
public sealed class StatTimers
{
    private SessionTotals? _last;

    public StatTimers(IReadOnlyList<string>? names = null)
    {
        Timers =
        [
            new StatTimer(names is { Count: > 0 } ? names[0] : "Timer 1"),
            new StatTimer(names is { Count: > 1 } ? names[1] : "Timer 2"),
        ];
    }

    public IReadOnlyList<StatTimer> Timers { get; }

    /// <summary>Call with every session snapshot (about once a second).</summary>
    public void Observe(SessionSnapshot snapshot)
    {
        var now = SessionTotals.From(snapshot);
        var delta = _last is { } last ? now - last : default;
        _last = now;
        // Profit can fall (a potion used), so only EXP, mesos, items and kills must not go backwards. If they do,
        // the session was reset without telling us: skip this step rather than subtract.
        if (delta.Exp < 0 || delta.Mesos < 0 || delta.Items < 0 || delta.Kills < 0) return;
        foreach (var t in Timers) t.Add(delta);
    }

    /// <summary>The session was reset: its totals start again from zero.</summary>
    public void SessionReset() => _last = default(SessionTotals);
}
