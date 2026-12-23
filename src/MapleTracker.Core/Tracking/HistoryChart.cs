namespace MapleTracker.Core.Tracking;

public enum HistoryMetric
{
    ExpGained,
    ExpPerHour,
    MesosPickedUp,
    MesosPerHour,
    Profit,

    /// <summary>In hours.</summary>
    PlayTime,

    LevelsGained,
}

/// <summary>
/// One bar of the History tab: a day (<see cref="Day"/> set) or a session. <see cref="IsCurrent"/>: it holds the
/// running session, so it still changes. <see cref="Maps"/>: the maps played, most played first.
/// </summary>
public sealed record HistoryBar(
    DateOnly? Day,
    DateTimeOffset Start,
    double Value,
    IReadOnlyList<string> Maps,
    bool IsCurrent,
    IReadOnlyList<SessionRecord> Sessions);

/// <summary>
/// The History tab's bars. By day (local time), a session that crosses midnight counts on the day it started, and
/// every day in the range has a bar, also days without play. The running session is the last bar (or part of
/// today's).
/// </summary>
public static class HistoryChart
{
    /// <summary>
    /// A per-hour bar needs this much play: a one-minute session's EXP/h is noise, and one such bar flattens every
    /// other bar in the chart. Shorter play still counts in the totals.
    /// </summary>
    public static readonly TimeSpan MinRatePlay = ExpTracker.RecentWindow;

    public static IReadOnlyList<HistoryBar> Build(IEnumerable<SessionRecord> history, SessionRecord? current,
        bool bySession, HistoryMetric metric, int days, DateTimeOffset now, TimeZoneInfo zone)
    {
        var since = days > 0 ? now.AddDays(-days) : DateTimeOffset.MinValue;
        var sessions = history.Where(s => s.Started >= since).OrderBy(s => s.Started).ToList();
        if (bySession)
        {
            var bars = sessions.Select(s => Bar(null, s.Started, [s], metric, false)).ToList();
            if (current is not null) bars.Add(Bar(null, current.Started, [current], metric, true));
            return bars;
        }

        DateOnly DayOf(DateTimeOffset t) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, zone).DateTime);
        var all = current is null ? sessions : [.. sessions, current];
        var today = DayOf(now);
        var first = days > 0 ? today.AddDays(1 - days) : all.Count > 0 ? DayOf(all[0].Started) : today;
        var byDay = all.GroupBy(s => DayOf(s.Started)).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<HistoryBar>();
        for (var d = first; d <= today; d = d.AddDays(1))
        {
            var list = byDay.GetValueOrDefault(d) ?? [];
            var start = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(d.ToDateTime(TimeOnly.MinValue)));
            result.Add(Bar(d, start, list, metric, current is not null && list.Contains(current)));
        }
        return result;
    }

    private static HistoryBar Bar(DateOnly? day, DateTimeOffset start, IReadOnlyList<SessionRecord> sessions, HistoryMetric metric, bool current)
    {
        var maps = sessions.SelectMany(s => s.ByMap ?? [])
            .Where(m => m.Map != KillTracker.UnknownMap)
            .GroupBy(m => m.Map, Parsing.MapNames.Comparer)
            .OrderByDescending(g => g.Sum(m => m.PlayMinutes))
            .Select(g => g.Key)
            .ToList();
        return new HistoryBar(day, start, Value(sessions, metric), maps, current, sessions);
    }

    public static double Value(IReadOnlyCollection<SessionRecord> sessions, HistoryMetric metric)
    {
        var hours = sessions.Sum(s => s.PlayMinutes) / 60;
        double PerHour(double v) => hours > 0 && hours >= MinRatePlay.TotalHours ? v / hours : 0;
        return metric switch
        {
            HistoryMetric.ExpGained => sessions.Sum(s => s.ExpGained),
            HistoryMetric.ExpPerHour => PerHour(sessions.Sum(s => s.ExpGained)),
            HistoryMetric.MesosPickedUp => sessions.Sum(s => s.MesosPickedUp),
            HistoryMetric.MesosPerHour => PerHour(sessions.Sum(s => s.MesosPickedUp)),
            HistoryMetric.Profit => sessions.Sum(s => s.Profit),
            HistoryMetric.PlayTime => hours,
            HistoryMetric.LevelsGained => sessions.Sum(s => s.LevelUps),
            _ => 0,
        };
    }
}
