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
    double KillsPerHour = 0,
    bool AutoPaused = false)
{
    /// <summary>Some of <see cref="Exp"/> was worked out from the bar's percentage (<see cref="ExpStats.Approximate"/>).</summary>
    public bool ExpApproximate { get; init; }
}

/// <summary>
/// A stopwatch with its own stats: it counts EXP, kills, mesos, items and profit gained only while it runs. Up to
/// five of them (<see cref="StatTimers"/>) let you time things separately, such as one training spot and one
/// buff, independently of the session and of each other.
/// </summary>
public sealed class StatTimer(string name)
{
    private TimeSpan _accumulated;
    private DateTimeOffset? _runningSince;
    private long _exp, _mesos, _items, _profit, _kills;
    private bool _expApproximate;

    public string Name { get; set; } = name;

    public bool Running => _runningSince is not null;

    /// <summary>Paused by auto-pause, not by hand: it starts again when the player is back.</summary>
    public bool AutoPaused { get; private set; }

    public void Start(DateTimeOffset now)
    {
        AutoPaused = false;
        _runningSince ??= now;
    }

    /// <summary>
    /// The session went idle at <paramref name="since"/> (the last activity): a running timer stops, with the idle
    /// time taken off. A timer paused by hand isn't touched, and so stays paused afterwards.
    /// </summary>
    internal void AutoPause(DateTimeOffset since)
    {
        if (_runningSince is not { } started) return;
        if (since > started) _accumulated += since - started;
        _runningSince = null;
        AutoPaused = true;
    }

    internal void AutoResume(DateTimeOffset now)
    {
        if (!AutoPaused) return;
        AutoPaused = false;
        _runningSince = now;
    }

    public void Pause(DateTimeOffset now)
    {
        AutoPaused = false;
        if (_runningSince is not { } since) return;
        _accumulated += now - since;
        _runningSince = null;
    }

    public void Toggle(DateTimeOffset now)
    {
        if (Running) Pause(now);
        else Start(now); // also a timer auto-paused while idle: started by hand, it runs
    }

    /// <summary>Back to zero. A running timer keeps running from zero.</summary>
    public void Reset(DateTimeOffset now)
    {
        _accumulated = TimeSpan.Zero;
        if (_runningSince is not null) _runningSince = now;
        _exp = _mesos = _items = _profit = _kills = 0;
        _expApproximate = false;
    }

    internal void Add(SessionTotals delta, bool expApproximate = false)
    {
        if (!Running) return;
        _expApproximate |= expApproximate && delta.Exp > 0;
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
            PerHour(_exp), PerHour(_mesos), PerHour(_profit), _kills, PerHour(_kills), AutoPaused)
        {
            ExpApproximate = _expApproximate,
        };
    }
}

/// <summary>Running totals of a session that the timers take their share of.</summary>
internal readonly record struct SessionTotals(long Exp, long Mesos, long Items, long Profit, long Kills)
{
    public static SessionTotals From(SessionSnapshot s) =>
        new(s.Exp.GainedSession, s.Mesos.PickedUp, s.Drops.Sum(d => d.Count), s.Profit.Profit, s.Kills?.Own ?? 0);

    public static SessionTotals operator -(SessionTotals a, SessionTotals b) =>
        new(a.Exp - b.Exp, a.Mesos - b.Mesos, a.Items - b.Items, a.Profit - b.Profit, a.Kills - b.Kills);
}

/// <summary>A timer as it should be after editing the list: <see cref="From"/> is its current index, null for a new one.</summary>
public readonly record struct TimerSlot(int? From, string Name);

/// <summary>
/// Up to <see cref="Max"/> independent timers fed from the session's snapshots; none until the user adds one.
/// Resetting the session does not reset them: they keep what they counted and go on counting from the new session.
/// </summary>
public sealed class StatTimers
{
    public const int Max = 5;

    private SessionTotals? _last;
    private bool _autoPaused;
    private List<StatTimer> _timers;

    public StatTimers(IReadOnlyList<string>? names = null)
    {
        _timers = (names ?? []).Take(Max).Select(n => new StatTimer(n)).ToList();
    }

    public IReadOnlyList<StatTimer> Timers => _timers;

    /// <summary>
    /// Adds, removes, renames or reorders timers. A slot that names an existing timer keeps its time and totals;
    /// timers no slot names are dropped. More than <see cref="Max"/> slots are ignored.
    /// </summary>
    public void Arrange(IEnumerable<TimerSlot> slots)
    {
        _timers = slots.Take(Max).Select(slot =>
        {
            if (slot.From is not { } i || i < 0 || i >= _timers.Count) return new StatTimer(slot.Name);
            _timers[i].Name = slot.Name;
            return _timers[i];
        }).Distinct().ToList();
    }

    /// <summary>Call with every session snapshot (about once a second).</summary>
    /// <param name="pauseWhenIdle">Pause running timers while the session is idle (auto-pause).</param>
    public void Observe(SessionSnapshot snapshot, bool pauseWhenIdle = true)
    {
        var pause = pauseWhenIdle && snapshot.Idle is { IsIdle: true, Since: not null };
        if (pause && !_autoPaused)
            foreach (var t in _timers) t.AutoPause(snapshot.Idle!.Since!.Value);
        else if (!pause && _autoPaused)
            foreach (var t in _timers) t.AutoResume(snapshot.At);
        _autoPaused = pause;

        var now = SessionTotals.From(snapshot);
        var delta = _last is { } last ? now - last : default;
        _last = now;
        // Profit can fall (a potion used), so only EXP, mesos, items and kills must not go backwards. If they do,
        // the session was reset without telling us: skip this step rather than subtract.
        if (delta.Exp < 0 || delta.Mesos < 0 || delta.Items < 0 || delta.Kills < 0) return;
        foreach (var t in _timers) t.Add(delta, snapshot.Exp.Approximate);
    }

    /// <summary>The session was reset: its totals start again from zero.</summary>
    public void SessionReset() => _last = default(SessionTotals);
}
