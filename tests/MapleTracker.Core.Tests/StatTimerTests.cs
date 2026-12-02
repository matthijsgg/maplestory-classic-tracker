using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Tests;

public class StatTimerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static SessionSnapshot Snap(long exp, long mesos = 0, long items = 0, long profit = 0) => new(
        T0, TimeSpan.Zero,
        new ExpStats(null, null, null, exp, 0, 0, 0, null, 0, 0),
        new MesoStats(null, null, mesos, 0, null),
        items > 0 ? [new DropLine("Snail Shell", items, null, null)] : [],
        new ProfitStats(mesos, 0, null, 0, profit, 0, 0),
        new Dictionary<string, long>(), null, null, null, null, null);

    [Fact]
    public void Counts_only_while_running()
    {
        var timers = new StatTimers(["Timer 1"]);
        var t = timers.Timers[0];
        timers.Observe(Snap(100));

        t.Start(T0);
        timers.Observe(Snap(150, mesos: 20, items: 2, profit: 30));
        t.Pause(T0.AddMinutes(10));
        timers.Observe(Snap(400, mesos: 90, items: 5, profit: 100)); // paused: not counted

        var s = t.Snapshot(T0.AddMinutes(30));
        Assert.False(s.Running);
        Assert.Equal(TimeSpan.FromMinutes(10), s.Elapsed);
        Assert.Equal(50, s.Exp);
        Assert.Equal(20, s.Mesos);
        Assert.Equal(2, s.Items);
        Assert.Equal(30, s.Profit);
        Assert.Equal(300, s.ExpPerHour, 3);
    }

    [Fact]
    public void Two_timers_are_independent()
    {
        var timers = new StatTimers(["Spot", "Buff"]);
        var (a, b) = (timers.Timers[0], timers.Timers[1]);
        timers.Observe(Snap(0));
        a.Start(T0);
        timers.Observe(Snap(10));
        b.Start(T0.AddMinutes(1));
        timers.Observe(Snap(25));

        Assert.Equal("Spot", a.Name);
        Assert.Equal("Buff", b.Name);
        Assert.Equal(25, a.Snapshot(T0.AddMinutes(2)).Exp);
        Assert.Equal(15, b.Snapshot(T0.AddMinutes(2)).Exp);
        Assert.Equal(TimeSpan.FromMinutes(2), a.Snapshot(T0.AddMinutes(2)).Elapsed);
        Assert.Equal(TimeSpan.FromMinutes(1), b.Snapshot(T0.AddMinutes(2)).Elapsed);
    }

    [Fact]
    public void There_are_no_timers_until_one_is_added_and_at_most_five()
    {
        Assert.Empty(new StatTimers().Timers);
        Assert.Equal(StatTimers.Max, new StatTimers(["1", "2", "3", "4", "5", "6"]).Timers.Count);
    }

    [Fact]
    public void Rearranging_keeps_what_each_timer_counted()
    {
        var timers = new StatTimers(["Spot", "Buff", "Boss"]);
        timers.Observe(Snap(0));
        timers.Timers[0].Start(T0);
        timers.Timers[2].Start(T0);
        timers.Observe(Snap(40));
        var boss = timers.Timers[2];

        // Remove "Buff", rename "Spot", add a new one at the end.
        timers.Arrange([new TimerSlot(2, "Boss"), new TimerSlot(0, "Ant Tunnel"), new TimerSlot(null, "New")]);

        Assert.Equal(["Boss", "Ant Tunnel", "New"], timers.Timers.Select(t => t.Name));
        Assert.Same(boss, timers.Timers[0]);
        Assert.Equal(40, timers.Timers[1].Snapshot(T0.AddMinutes(1)).Exp);
        Assert.Equal(0, timers.Timers[2].Snapshot(T0.AddMinutes(1)).Exp);
        Assert.False(timers.Timers[2].Running);
    }

    [Fact]
    public void Pause_and_resume_add_up_time()
    {
        var t = new StatTimer("x");
        t.Toggle(T0);
        t.Toggle(T0.AddMinutes(5));
        t.Toggle(T0.AddMinutes(20));
        Assert.True(t.Running);
        Assert.Equal(TimeSpan.FromMinutes(8), t.Snapshot(T0.AddMinutes(23)).Elapsed);
    }

    [Fact]
    public void Reset_clears_the_timer_and_a_running_timer_keeps_running()
    {
        var timers = new StatTimers(["Timer 1"]);
        var t = timers.Timers[0];
        timers.Observe(Snap(0));
        t.Start(T0);
        timers.Observe(Snap(500));
        t.Reset(T0.AddMinutes(10));

        var s = t.Snapshot(T0.AddMinutes(12));
        Assert.True(s.Running);
        Assert.Equal(TimeSpan.FromMinutes(2), s.Elapsed);
        Assert.Equal(0, s.Exp);
    }

    [Fact]
    public void Resetting_the_session_keeps_timer_totals()
    {
        var timers = new StatTimers(["Timer 1"]);
        var t = timers.Timers[0];
        timers.Observe(Snap(0));
        t.Start(T0);
        timers.Observe(Snap(1000));

        timers.SessionReset();
        timers.Observe(Snap(30)); // new session: 30 gained since the reset

        Assert.Equal(1030, t.Snapshot(T0.AddMinutes(5)).Exp);
    }

    [Fact]
    public void Unannounced_session_reset_is_skipped_not_subtracted()
    {
        var timers = new StatTimers(["Timer 1"]);
        var t = timers.Timers[0];
        timers.Observe(Snap(0));
        t.Start(T0);
        timers.Observe(Snap(1000));
        timers.Observe(Snap(10));
        timers.Observe(Snap(40));

        Assert.Equal(1030, t.Snapshot(T0.AddMinutes(5)).Exp);
    }

    [Fact]
    public void No_rate_in_the_first_minute()
    {
        var timers = new StatTimers(["Timer 1"]);
        var t = timers.Timers[0];
        timers.Observe(Snap(0));
        t.Start(T0);
        timers.Observe(Snap(100));
        Assert.Equal(0, t.Snapshot(T0.AddSeconds(30)).ExpPerHour);
    }
}
