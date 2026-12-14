using MapleTracker.Core.Diagnostics;

namespace MapleTracker.Core.Tests;

public class AccuracyWatchTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);
    private readonly AccuracyWatch _watch = new();
    private DateTimeOffset _now = T0;
    private AccuracyCounters _c;

    /// <summary>A minute of play: kills read (with their EXP) and missed, and what else the exact sources corrected.</summary>
    private AccuracyAlert? Minute(int read, int missed = 0, long over = 0, int bonusUnread = 0, long mesos = 0, long filledIn = 0)
    {
        _now += TimeSpan.FromMinutes(1);
        _c = _c with
        {
            KillsRead = _c.KillsRead + read, KillsMissed = _c.KillsMissed + missed, KillExp = _c.KillExp + 20 * (read + missed),
            OverCountedExp = _c.OverCountedExp + over, BonusLinesUnread = _c.BonusLinesUnread + bonusUnread,
            MesosPickedUp = _c.MesosPickedUp + mesos, MesosFilledIn = _c.MesosFilledIn + filledIn,
        };
        return _watch.Observe(_now, _c);
    }

    [Fact]
    public void A_map_whose_monsters_dont_fit_the_kills_raises_an_alert_on_the_kills()
    {
        _watch.Observe(_now, _c);
        var alert = _watch.Observe(_now + TimeSpan.FromSeconds(1), _c, "Dungeon: Sleepywood");
        Assert.Equal("kills", Assert.Single(alert!.Issues).Section);
        Assert.Contains("Sleepywood", alert.Describe());
    }

    [Fact]
    public void A_few_missed_kills_are_normal()
    {
        _watch.Observe(_now, _c);
        for (var i = 0; i < 10; i++) Assert.Null(Minute(read: 10, missed: i % 3 == 0 ? 1 : 0, mesos: 500, filledIn: 20));
    }

    [Fact]
    public void Many_missed_kills_raise_an_alert_on_the_kills()
    {
        _watch.Observe(_now, _c);
        Minute(read: 10);
        Assert.Null(Minute(read: 8, missed: 2));
        var alert = Minute(read: 7, missed: 3);
        Assert.NotNull(alert);
        var issue = Assert.Single(alert.Issues);
        Assert.Equal("kills", issue.Section);
        Assert.Equal("5 of 30 kills missed", issue.Text);
    }

    [Fact]
    public void Each_check_names_its_section()
    {
        _watch.Observe(_now, _c);
        var alert = Minute(read: 20, over: 40, bonusUnread: 5, mesos: 1000, filledIn: 150)!;
        Assert.Equal(new[]
        {
            ("kills", "40 EXP read the bar never showed"),
            ("kills", "5 party bonus lines unread"),
            ("mesos", "150 mesos missed (seen in inventory)"),
        }, alert.Issues.Select(i => (i.Section, i.Text)));
    }

    [Fact]
    public void The_alert_holds_a_minute_then_clears_once_the_window_is_clean()
    {
        _watch.Observe(_now, _c);
        var raised = Minute(read: 5, missed: 5)!;
        // Quiet minutes (no kills): the misses stay in the window for 5 minutes.
        for (var i = 0; i < 4; i++) Assert.Equal(raised.Since, Minute(read: 0)!.Since);
        // Out of the window now, but the hold keeps it for a minute after it last applied.
        Assert.NotNull(Minute(read: 0));
        Assert.Null(Minute(read: 0));
    }

    [Fact]
    public void Kills_read_well_afterwards_dilute_the_misses()
    {
        _watch.Observe(_now, _c);
        Assert.NotNull(Minute(read: 5, missed: 5));
        Minute(read: 20); // 5 of 30: still off
        Minute(read: 20); // 5 of 50: fine, held a minute
        Assert.Null(Minute(read: 20));
    }

    [Fact]
    public void A_new_session_starts_clean()
    {
        _watch.Observe(_now, _c);
        Assert.NotNull(Minute(read: 5, missed: 5));
        _c = default;
        Assert.Null(Minute(read: 10));
    }
}
