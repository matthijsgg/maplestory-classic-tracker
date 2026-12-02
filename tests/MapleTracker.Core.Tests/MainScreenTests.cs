using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using static MapleTracker.Core.Tests.Snapshots;

namespace MapleTracker.Core.Tests;

public class RateHistoryTests
{
    private readonly RateHistory _history = new();

    /// <summary>A minute of steady play at <paramref name="expPerMinute"/>, observed every second.</summary>
    private (TimeSpan Play, long Exp) Minute((TimeSpan Play, long Exp) from, int minute, long expPerMinute, bool idle = false, bool reading = true, string map = "Ant Tunnel I")
    {
        var (play, exp) = from;
        for (var s = 1; s <= 60; s++)
        {
            if (!idle && reading)
            {
                play += TimeSpan.FromSeconds(1);
                exp += expPerMinute / 60;
            }
            _history.Observe(Make(at: T0.AddMinutes(minute).AddSeconds(s), play: play, exp: exp, map: map, idle: idle), reading);
        }
        return (play, exp);
    }

    [Fact]
    public void Samples_once_a_minute_as_a_rate_per_hour()
    {
        var state = (TimeSpan.Zero, 0L);
        _history.Observe(Make(at: T0), true);
        for (var m = 0; m < 6; m++) state = Minute(state, m, 6_000);
        var points = _history.Exp;
        Assert.Equal(6, points.Count);
        Assert.Equal(T0.AddMinutes(1), points[0].At);
        Assert.All(points, p => Assert.Equal(360_000, p.Value!.Value, 0.5));
    }

    [Fact]
    public void Keeps_the_last_60_minutes()
    {
        var state = (TimeSpan.Zero, 0L);
        _history.Observe(Make(at: T0), true);
        for (var m = 0; m < 75; m++) state = Minute(state, m, 600);
        var points = _history.Exp;
        Assert.Equal(RateHistory.Capacity, points.Count);
        Assert.Equal(T0.AddMinutes(75), points[^1].At);
    }

    [Fact]
    public void Idle_minutes_and_the_game_not_in_front_are_gaps_not_zeros()
    {
        var state = (TimeSpan.Zero, 0L);
        _history.Observe(Make(at: T0), true);
        state = Minute(state, 0, 6_000);
        state = Minute(state, 1, 6_000);
        state = Minute(state, 2, 0, idle: true);
        state = Minute(state, 3, 0, reading: false);
        state = Minute(state, 4, 6_000);
        var points = _history.Exp;
        Assert.Null(points[2].Value);
        Assert.Null(points[3].Value);
        // After the gap the rate is still over time played, so it doesn't dip.
        Assert.Equal(360_000, points[4].Value!.Value, 0.5);
    }

    [Fact]
    public void Map_changes_are_marked()
    {
        _history.Observe(Make(at: T0), true);
        var state = Minute((TimeSpan.Zero, 0L), 0, 6_000);
        state = Minute(state, 1, 6_000, map: "Ant Tunnel II");
        Assert.False(_history.Exp[0].MapChanged);
        Assert.True(_history.Exp[1].MapChanged);
    }

    [Fact]
    public void Reset_clears_it()
    {
        _history.Observe(Make(at: T0), true);
        Minute((TimeSpan.Zero, 0L), 0, 6_000);
        Assert.NotEmpty(_history.Exp);
        _history.Clear();
        Assert.Empty(_history.Exp);
        Assert.Empty(_history.Mesos);
    }

    [Fact]
    public void A_flat_line_is_drawn_with_room_around_it()
    {
        var (low, high) = TrendScale.Range([100, 100, null, 100]);
        Assert.Equal(90, low, 6);
        Assert.Equal(110, high, 6);
        // Small wobbles stay small: the range is at least ±10% around the average.
        (low, high) = TrendScale.Range([99, 101]);
        Assert.Equal(90, low, 6);
        Assert.Equal(110, high, 6);
        // Big swings use the values themselves.
        (low, high) = TrendScale.Range([10, 200]);
        Assert.Equal((10.0, 200.0), (low, high));
        Assert.Equal((0.0, 1.0), TrendScale.Range([null, null]));
        (low, high) = TrendScale.Range([0, 0]);
        Assert.True(high > low);
    }
}

public class LevelEtaTests
{
    private static KillStats Kills(string map, params (long Each, long Count)[] amounts) =>
        new(amounts.Sum(a => a.Count), 0, amounts.Sum(a => a.Each * a.Count), 0, 0, null, false, [],
            new Dictionary<string, IReadOnlyDictionary<long, long>> { [map] = amounts.ToDictionary(a => a.Each, a => a.Count) });

    [Fact]
    public void Uses_the_chosen_rate_and_gives_the_clock_time()
    {
        var s = Make(currentExp: 5_000, percent: 50m, toLevel: 5_000, perHourRecent: 10_000, perHourSession: 5_000);
        var recent = LevelEtas.Compute(s, LevelEtaBasis.Recent, []);
        Assert.Equal(TimeSpan.FromMinutes(30), recent.Time);
        Assert.Equal(T0.AddMinutes(30), recent.At);
        Assert.Equal(TimeSpan.FromHours(1), LevelEtas.Compute(s, LevelEtaBasis.Session, []).Time);

        var timer = new StatTimerSnapshot("Spot", true, TimeSpan.FromMinutes(10), 0, 0, 0, 0, 2_500, 0, 0);
        Assert.Equal(TimeSpan.FromHours(2), LevelEtas.Compute(s, LevelEtaBasis.Timer1, [timer]).Time);
        Assert.Null(LevelEtas.Compute(s, LevelEtaBasis.Timer2, [timer]).Time); // no second timer
    }

    [Fact]
    public void No_time_while_idle_or_before_the_rate_is_known()
    {
        Assert.Null(LevelEtas.Compute(Make(toLevel: 5_000, perHourRecent: 10_000, idle: true), LevelEtaBasis.Recent, []).Time);
        Assert.Null(LevelEtas.Compute(Make(toLevel: 5_000, perHourRecent: 0), LevelEtaBasis.Recent, []).Time);
        Assert.Null(LevelEtas.Compute(Make(toLevel: 5_000_000_000, perHourRecent: 1), LevelEtaBasis.Recent, []).Time); // years: no
    }

    [Fact]
    public void Kills_to_level_once_the_EXP_per_kill_on_this_map_is_known()
    {
        var few = Make(toLevel: 1_000, kills: Kills("Ant Tunnel I", (10, 4)));
        Assert.Null(LevelEtas.Compute(few, LevelEtaBasis.Recent, []).KillsToLevel);

        var enough = Make(toLevel: 1_000, kills: Kills("Ant Tunnel I", (10, 6), (40, 2)));
        Assert.Equal(58, LevelEtas.Compute(enough, LevelEtaBasis.Recent, []).KillsToLevel); // 1,000 / 17.5, rounded up

        var elsewhere = Make(toLevel: 1_000, map: "Ant Tunnel II", kills: Kills("Ant Tunnel I", (10, 6)));
        Assert.Null(LevelEtas.Compute(elsewhere, LevelEtaBasis.Recent, []).KillsToLevel);
    }
}
