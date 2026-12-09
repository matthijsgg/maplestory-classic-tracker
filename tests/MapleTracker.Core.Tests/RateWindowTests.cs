using MapleTracker.Core.Tracking;
using static MapleTracker.Core.Tests.Snapshots;

namespace MapleTracker.Core.Tests;

public class RateWindowTests
{
    private readonly RateHistory _history = new();

    /// <summary>Plays <paramref name="minutes"/> minutes from minute <paramref name="start"/> at the given rates per minute, observed every 10 s.</summary>
    private SessionSnapshot Play(int start, int minutes, long expPerMinute, long mesosPerMinute, ref TimeSpan play, ref long exp, ref long mesos)
    {
        var last = Make(at: T0.AddMinutes(start), play: play, exp: exp, mesos: mesos, profit: mesos);
        for (var t = 10; t <= minutes * 60; t += 10)
        {
            play += TimeSpan.FromSeconds(10);
            exp += expPerMinute / 6;
            mesos += mesosPerMinute / 6;
            last = Make(at: T0.AddMinutes(start).AddSeconds(t), play: play, exp: exp, mesos: mesos, profit: mesos);
            _history.Observe(last, reading: true);
        }
        return last;
    }

    [Fact]
    public void The_last_hour_leaves_out_what_came_before_it()
    {
        var (play, exp, mesos) = (TimeSpan.Zero, 0L, 0L);
        _history.Observe(Make(at: T0), true);
        Play(0, 30, 600, 60, ref play, ref exp, ref mesos);              // a slow first half hour
        var now = Play(30, 60, 1_200, 120, ref play, ref exp, ref mesos); // then an hour twice as fast

        var hour = _history.Over(now, RateSet.HourWindow);
        Assert.Equal(72_000, hour.Exp!.Value, 600.0);
        Assert.Equal(7_200, hour.Mesos!.Value, 60.0);
        Assert.Equal(7_200, hour.Profit!.Value, 60.0);
        var recent = _history.Over(now, TimeSpan.FromMinutes(5));
        Assert.Equal(72_000, recent.Exp!.Value, 600.0);
    }

    [Fact]
    public void Before_an_hour_was_played_the_last_hour_is_everything_since_the_start()
    {
        var (play, exp, mesos) = (TimeSpan.Zero, 0L, 0L);
        _history.Observe(Make(at: T0), true);
        Play(0, 10, 600, 60, ref play, ref exp, ref mesos);
        var now = Play(10, 10, 1_800, 180, ref play, ref exp, ref mesos);
        // 6,000 + 18,000 EXP in 20 minutes.
        Assert.Equal(72_000, _history.Over(now, RateSet.HourWindow).Exp!.Value, 600.0);
    }

    [Fact]
    public void Idle_time_does_not_count_towards_the_hour()
    {
        var (play, exp, mesos) = (TimeSpan.Zero, 0L, 0L);
        _history.Observe(Make(at: T0), true);
        Play(0, 60, 1_000, 100, ref play, ref exp, ref mesos);
        // 30 minutes away: play time and EXP stand still.
        for (var t = 10; t <= 30 * 60; t += 10)
            _history.Observe(Make(at: T0.AddMinutes(60).AddSeconds(t), play: play, exp: exp, mesos: mesos, profit: mesos, idle: true), reading: true);
        var now = Play(90, 10, 1_000, 100, ref play, ref exp, ref mesos);
        Assert.Equal(60_000, _history.Over(now, RateSet.HourWindow).Exp!.Value, 1_000.0);
    }

    [Fact]
    public void No_rate_before_a_minute_was_played()
    {
        _history.Observe(Make(at: T0), true);
        var now = Make(at: T0.AddSeconds(30), play: TimeSpan.FromSeconds(30), exp: 500);
        _history.Observe(now, true);
        Assert.Same(WindowRates.None, _history.Over(now, RateSet.HourWindow));
        Assert.Same(RateSet.None, RateSet.From(now, _history));
    }

    [Fact]
    public void The_set_takes_recent_EXP_from_the_EXP_tracker_and_the_session_rates_from_the_session()
    {
        _history.Observe(Make(at: T0), true);
        var now = Make(at: T0.AddMinutes(10), play: TimeSpan.FromMinutes(10), exp: 10_000, perHourRecent: 50_000, perHourSession: 60_000);
        _history.Observe(now, true);
        var set = RateSet.From(now, _history);
        Assert.Equal(50_000, set.For(RateWindow.Recent).Exp);
        Assert.Equal(60_000, set.For(RateWindow.Session).Exp);
        Assert.Equal(60_000, set.For(RateWindow.Hour).Exp!.Value, 1.0);
    }

    [Fact]
    public void The_hotkey_goes_round_all_three()
    {
        Assert.Equal(RateWindow.Hour, RateSet.Next(RateWindow.Recent));
        Assert.Equal(RateWindow.Session, RateSet.Next(RateWindow.Hour));
        Assert.Equal(RateWindow.Recent, RateSet.Next(RateWindow.Session));
    }
}
