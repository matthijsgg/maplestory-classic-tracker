using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Tests;

public class HistoryChartTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("test+1", TimeSpan.FromHours(1), "test+1", "test+1");

    private static SessionRecord Session(DateTimeOffset started, double minutes, long exp, int levelUps = 0, string map = "Ant Tunnel I") => new()
    {
        Started = started,
        Ended = started.AddMinutes(minutes),
        PlayMinutes = minutes,
        ExpGained = exp,
        LevelUps = levelUps,
        MesosPickedUp = exp / 10,
        ByMap = [new SessionMapRecord { Map = map, PlayMinutes = minutes, ExpGained = exp }],
    };

    [Fact]
    public void A_session_too_short_for_a_rate_has_no_per_hour_bar_but_counts_in_the_totals()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var history = new[]
        {
            Session(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero), 60, 300_000),
            Session(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero), 1, 10_364), // 621.8K/h over one minute
        };
        var perHour = HistoryChart.Build(history, null, bySession: true, HistoryMetric.ExpPerHour, 7, now, Zone);
        Assert.Equal([300_000, 0], perHour.Select(b => b.Value));
        var gained = HistoryChart.Build(history, null, bySession: true, HistoryMetric.ExpGained, 7, now, Zone);
        Assert.Equal([300_000, 10_364], gained.Select(b => b.Value));
    }

    [Fact]
    public void By_day_in_local_time_with_a_bar_for_every_day()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var history = new[]
        {
            Session(new DateTimeOffset(2026, 11, 30, 22, 30, 0, TimeSpan.Zero), 120, 600_000), // 23:30 local: crosses midnight, counts on the 30th
            Session(new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero), 60, 100_000, levelUps: 1),
            Session(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero), 60, 1), // out of range
        };
        var current = Session(new DateTimeOffset(2026, 12, 2, 11, 0, 0, TimeSpan.Zero), 30, 50_000, map: "Ant Tunnel II");
        var bars = HistoryChart.Build(history, current, bySession: false, HistoryMetric.ExpGained, days: 7, now, Zone);
        Assert.Equal(7, bars.Count);
        Assert.Equal(new DateOnly(2026, 12, 2), bars[^1].Day);
        var nov30 = bars.Single(b => b.Day == new DateOnly(2026, 11, 30));
        Assert.Equal(700_000, nov30.Value);
        Assert.Equal(0, bars.Single(b => b.Day == new DateOnly(2026, 12, 1)).Value);
        Assert.True(bars[^1].IsCurrent);
        Assert.Equal(["Ant Tunnel II"], bars[^1].Maps);

        var perHour = HistoryChart.Build(history, null, false, HistoryMetric.ExpPerHour, 7, now, Zone);
        Assert.Equal(700_000 / 3.0, perHour.Single(b => b.Day == new DateOnly(2026, 11, 30)).Value, 1);
        var levels = HistoryChart.Build(history, null, false, HistoryMetric.LevelsGained, 7, now, Zone);
        Assert.Equal(1, levels.Single(b => b.Day == new DateOnly(2026, 11, 30)).Value);
        var play = HistoryChart.Build(history, null, false, HistoryMetric.PlayTime, 7, now, Zone);
        Assert.Equal(3, play.Single(b => b.Day == new DateOnly(2026, 11, 30)).Value);
    }

    [Fact]
    public void By_session_with_the_running_session_last()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var history = new[] { Session(now.AddDays(-2), 60, 100), Session(now.AddDays(-100), 60, 100), Session(now.AddDays(-1), 60, 200) };
        var bars = HistoryChart.Build(history, Session(now.AddHours(-1), 10, 5), bySession: true, HistoryMetric.ExpGained, days: 90, now, Zone);
        Assert.Equal([100.0, 200.0, 5.0], bars.Select(b => b.Value));
        Assert.Equal([false, false, true], bars.Select(b => b.IsCurrent));
        Assert.Equal(4, HistoryChart.Build(history, Session(now, 10, 5), true, HistoryMetric.ExpGained, 0, now, Zone).Count);
    }
}
