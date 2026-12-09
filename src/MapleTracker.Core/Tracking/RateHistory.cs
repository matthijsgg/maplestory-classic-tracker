namespace MapleTracker.Core.Tracking;

/// <summary>One minute on a trend line. <see cref="Value"/> is null for a gap (idle, or the game not in front).</summary>
public sealed record TrendPoint(DateTimeOffset At, double? Value, bool MapChanged = false);

/// <summary>
/// The last hour of the session's rates, one sample a minute, for the small trend lines (sparklines) next to
/// EXP/h, mesos/h and profit/h. It samples what the session already counts, so nothing new is read.
/// <list type="bullet">
/// <item>Each point is the rate over the last 5 minutes played before it, like the EXP panel's EXP/h.</item>
/// <item>A minute that was idle (auto-pause) or with the game not in front is a gap, not a zero, so the line
/// breaks instead of diving to the bottom.</item>
/// <item>A point whose map differs from the one before has <see cref="TrendPoint.MapChanged"/> set.</item>
/// <item>A session reset clears it (<see cref="Clear"/>).</item>
/// </list>
/// </summary>
public sealed class RateHistory
{
    public const int Capacity = 60;
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private sealed record Sample(DateTimeOffset At, TimeSpan Play, long Exp, long Mesos, long Profit, string? Map, bool Gap);

    /// <summary>How many minute samples are kept: four hours, so the last hour played is there even after breaks.</summary>
    private const int Kept = Capacity * 4;

    // Every sample of the last four hours, oldest first; the first one is the start (never shown).
    private readonly List<Sample> _samples = [];
    private DateTimeOffset? _next;

    /// <summary>Call about once a second with the latest snapshot. <paramref name="reading"/>: the game is being read.</summary>
    public void Observe(SessionSnapshot s, bool reading)
    {
        if (_next is not { } next)
        {
            _samples.Add(ToSample(s, gap: true));
            _next = s.At + Interval;
            return;
        }
        if (s.At < next) return;
        // Asleep or suspended for longer than the line covers: start the line again.
        if (s.At - next > Interval * Capacity)
        {
            _samples.Clear();
            _samples.Add(ToSample(s, gap: true));
            _next = s.At + Interval;
            return;
        }
        var gap = !reading || s.Idle is { IsIdle: true };
        // Minutes in which no snapshot came are gaps too.
        while (next + Interval <= s.At)
        {
            _samples.Add(ToSample(s, gap: true) with { At = next });
            next += Interval;
        }
        _samples.Add(ToSample(s, gap) with { At = next });
        _next = next + Interval;
        if (_samples.Count > Kept) _samples.RemoveRange(0, _samples.Count - Kept);
    }

    public void Clear()
    {
        _samples.Clear();
        _next = null;
    }

    public IReadOnlyList<TrendPoint> Exp => Line(s => s.Exp);
    public IReadOnlyList<TrendPoint> Mesos => Line(s => s.Mesos);
    public IReadOnlyList<TrendPoint> Profit => Line(s => s.Profit);

    /// <summary>
    /// Per hour over the last <paramref name="window"/> played up to <paramref name="now"/>: from the newest sample
    /// at least that much play time back, or from the first sample when less was played since (then it covers
    /// everything since the start). None before a minute was played.
    /// </summary>
    public WindowRates Over(SessionSnapshot now, TimeSpan window)
    {
        if (_samples.Count == 0) return WindowRates.None;
        var from = _samples[0];
        for (var k = _samples.Count - 1; k >= 0; k--)
        {
            if (now.PlayTime - _samples[k].Play < window) continue;
            from = _samples[k];
            break;
        }
        var played = now.PlayTime - from.Play;
        if (played < ExpTracker.MinRateTime) return WindowRates.None;
        var hours = played.TotalHours;
        return new WindowRates((now.Exp.GainedSession - from.Exp) / hours, (now.Mesos.PickedUp - from.Mesos) / hours,
            (now.Profit.Profit - from.Profit) / hours);
    }

    private static Sample ToSample(SessionSnapshot s, bool gap) =>
        new(s.At, s.PlayTime, s.Exp.GainedSession, s.Mesos.PickedUp, s.Profit.Profit, s.MapName, gap);

    private IReadOnlyList<TrendPoint> Line(Func<Sample, long> value)
    {
        var points = new List<TrendPoint>();
        var first = Math.Max(1, _samples.Count - Capacity);
        for (var i = first; i < _samples.Count; i++)
        {
            var s = _samples[i];
            var mapChanged = s.Map is not null && _samples[i - 1].Map is { } before && !Parsing.MapNames.Same(before, s.Map);
            points.Add(new TrendPoint(s.At, s.Gap ? null : Rate(i, value), mapChanged));
        }
        return points;
    }

    /// <summary>Per hour over the last <see cref="ExpTracker.RecentWindow"/> played before sample <paramref name="i"/>.</summary>
    private double? Rate(int i, Func<Sample, long> value)
    {
        var s = _samples[i];
        var from = _samples[0];
        for (var k = i - 1; k >= 0; k--)
        {
            from = _samples[k];
            if (s.Play - from.Play >= ExpTracker.RecentWindow) break;
        }
        var played = s.Play - from.Play;
        if (played < ExpTracker.MinRateTime) return null;
        return (value(s) - value(from)) / played.TotalHours;
    }
}

/// <summary>How a trend line is scaled to its height.</summary>
public static class TrendScale
{
    /// <summary>
    /// The value range a line is drawn in: from its lowest to its highest value, but at least ±10% around the
    /// average, so small wobbles don't look like big swings. A line without values gets 0–1.
    /// </summary>
    public static (double Low, double High) Range(IEnumerable<double?> values)
    {
        var v = values.Where(x => x is not null).Select(x => x!.Value).ToList();
        if (v.Count == 0) return (0, 1);
        var (min, max, avg) = (v.Min(), v.Max(), v.Average());
        var margin = Math.Abs(avg) * 0.1;
        if (margin == 0) margin = 1;
        return (Math.Min(min, avg - margin), Math.Max(max, avg + margin));
    }
}
