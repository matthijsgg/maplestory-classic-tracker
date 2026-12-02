using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

public class AutoPauseTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero));
    private readonly AutoPauseSettings _settings = new(); // on, 3 minutes
    private readonly TrackerSession _s;
    private long _exp = 1000;

    public AutoPauseTests()
    {
        _s = new TrackerSession(new PriceBook(), time: _time, autoPause: _settings);
        _s.FeedMapName("Ant Tunnel I");
        Reading(); // first reading, confirmed by the next
    }

    /// <summary>One status-bar reading 1 s after the last, the same EXP (standing still) unless gaining.</summary>
    private void Reading(long gain = 0, int seconds = 1)
    {
        _time.Advance(TimeSpan.FromSeconds(seconds));
        _exp += gain;
        var pct = _exp / 100m; // requirement 10,000
        _s.FeedStatus(_exp, pct, 100, 100, 50, 50);
        _s.FeedStatus(_exp, pct, 100, 100, 50, 50); // changed values must be read twice
    }

    /// <summary>Standing still for a while, read every second.</summary>
    private void Wait(TimeSpan time)
    {
        for (var t = TimeSpan.Zero; t < time; t += TimeSpan.FromSeconds(1)) Reading();
    }

    private IdleState Idle => _s.Snapshot().Idle!;

    [Fact]
    public void Idle_after_the_set_minutes_with_the_wait_taken_off()
    {
        Wait(TimeSpan.FromMinutes(2));
        Reading(gain: 50); // a kill: activity
        Assert.Equal(TimeSpan.FromSeconds(121), _s.Exp.PlayTime);

        Wait(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(59));
        Assert.False(Idle.IsIdle);
        Assert.Equal(TimeSpan.FromSeconds(121 + 179), _s.Exp.PlayTime); // still counting while it waits

        Reading();
        var idle = Idle;
        Assert.True(idle.IsIdle);
        Assert.Equal(_time.GetUtcNow() - TimeSpan.FromMinutes(3), idle.Since);
        Assert.Equal(TimeSpan.FromSeconds(121), _s.Exp.PlayTime); // back to the kill
        Assert.Equal(TimeSpan.FromSeconds(121), _s.Snapshot().ByMap!.Single().PlayTime);

        Wait(TimeSpan.FromMinutes(10));
        Assert.Equal(TimeSpan.FromSeconds(121), _s.Exp.PlayTime); // nothing counts while idle
        Assert.Equal(TimeSpan.FromMinutes(13), Idle.Total);
    }

    [Fact]
    public void The_next_activity_resumes_at_once()
    {
        Reading(gain: 50);
        Wait(TimeSpan.FromMinutes(5));
        Assert.True(Idle.IsIdle);
        var played = _s.Exp.PlayTime;

        _s.FeedPickupLog(["You have gained mesos (+20)"]); // a pickup is activity
        Assert.False(Idle.IsIdle);
        Wait(TimeSpan.FromSeconds(30));
        Assert.Equal(played + TimeSpan.FromSeconds(30), _s.Exp.PlayTime);
        Assert.Equal(TimeSpan.FromMinutes(5), Idle.Total);
    }

    [Fact]
    public void A_map_change_is_activity_but_hp_and_mp_are_not()
    {
        Wait(TimeSpan.FromMinutes(2));
        _s.FeedStatus(_exp, _exp / 100m, 80, 100, 40, 50); // regen and damage: not activity
        Wait(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        Assert.True(Idle.IsIdle);

        _s.FeedMapName("Ant Tunnel I"); // the same map read again: not a change
        Assert.True(Idle.IsIdle);
        _s.FeedMapName("Ant Tunnel II");
        Assert.False(Idle.IsIdle);
    }

    [Fact]
    public void The_rates_leave_idle_time_out()
    {
        for (var i = 0; i < 120; i++) Reading(gain: 10, seconds: 1); // 1,200 EXP in 2 minutes
        var before = _s.Exp.Stats();
        Wait(TimeSpan.FromMinutes(20));
        var after = _s.Exp.Stats();
        Assert.Equal(before.PerHourSession, after.PerHourSession, 3);
        Assert.Equal(before.PerHourRecent, after.PerHourRecent, 3); // the 5-minute window counts play time only
        Assert.True(after.PerHourRecent > 0);
    }

    [Fact]
    public void Gaps_without_readings_still_do_not_count()
    {
        Reading(gain: 50);
        Reading(seconds: 90); // game not in front for 90 s: never counted, idle or not
        Assert.Equal(TimeSpan.FromSeconds(1), _s.Exp.PlayTime);
        Assert.False(Idle.IsIdle);
    }

    [Fact]
    public void Off_nothing_pauses()
    {
        _settings.Enabled = false;
        Wait(TimeSpan.FromMinutes(10));
        Assert.False(Idle.IsIdle);
        Assert.Equal(TimeSpan.FromSeconds(600), _s.Exp.PlayTime);
        Assert.False(Idle.AutoPauseOn);
        var line = SessionRecord.From(_s.StartedAt, _s.Snapshot());
        Assert.Equal(0, line.IdleMinutes);
        Assert.False(line.AutoPause);
    }

    [Fact]
    public void Switching_off_while_idle_resumes_and_keeps_what_was_taken_off()
    {
        Reading(gain: 50);
        Wait(TimeSpan.FromMinutes(4));
        Assert.True(Idle.IsIdle);
        var played = _s.Exp.PlayTime;

        _settings.Enabled = false;
        Assert.False(Idle.IsIdle);
        Wait(TimeSpan.FromSeconds(10));
        Assert.Equal(played + TimeSpan.FromSeconds(10), _s.Exp.PlayTime);
        Assert.Equal(4, Math.Round(Idle.Total.TotalMinutes));
    }

    [Fact]
    public void The_session_line_has_the_idle_minutes()
    {
        Wait(TimeSpan.FromMinutes(1));
        Reading(gain: 50);
        Wait(TimeSpan.FromMinutes(5));
        var line = SessionRecord.From(_s.StartedAt, _s.Snapshot());
        Assert.Equal(5, line.IdleMinutes);
        Assert.True(line.AutoPause);
    }

    [Fact]
    public void Timers_pause_with_the_session_but_a_hand_paused_one_stays_paused()
    {
        var timers = new StatTimers(["Spot", "Buff"]);
        var (spot, buff) = (timers.Timers[0], timers.Timers[1]);
        spot.Start(_time.GetUtcNow());
        buff.Start(_time.GetUtcNow());
        timers.Observe(_s.Snapshot());

        Wait(TimeSpan.FromMinutes(1));
        Reading(gain: 50);
        buff.Pause(_time.GetUtcNow()); // by hand
        timers.Observe(_s.Snapshot());
        Wait(TimeSpan.FromMinutes(4));
        timers.Observe(_s.Snapshot());

        var snap = spot.Snapshot(_time.GetUtcNow());
        Assert.False(snap.Running);
        Assert.True(snap.AutoPaused);
        Assert.Equal(TimeSpan.FromSeconds(61), snap.Elapsed); // from its start to the kill
        Assert.False(buff.AutoPaused);

        _s.FeedPickupLog(["You have gained mesos (+20)"]);
        timers.Observe(_s.Snapshot());
        Assert.True(spot.Running);
        Assert.False(buff.Running); // paused by hand: stays paused
        Assert.Equal(20, spot.Snapshot(_time.GetUtcNow()).Mesos);
    }

    [Fact]
    public void Timers_keep_running_when_told_not_to_pause()
    {
        var timers = new StatTimers(["Spot"]);
        timers.Timers[0].Start(_time.GetUtcNow());
        Wait(TimeSpan.FromMinutes(5));
        timers.Observe(_s.Snapshot(), pauseWhenIdle: false);
        Assert.True(Idle.IsIdle);
        Assert.True(timers.Timers[0].Running);
    }
}
