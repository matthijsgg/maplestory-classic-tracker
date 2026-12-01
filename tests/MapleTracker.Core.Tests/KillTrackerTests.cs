using MapleTracker.Core.Pricing;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

public class KillTrackerTests
{
    private const string Rain = "Victoria Road: The Rain-Forest East of Henesys";
    private const string Pigs = "Victoria Road: Pig Beach";

    private static readonly IReadOnlyList<MobInfo> RainMobs = [new("Slime", 10), new("Orange Mushroom", 15), new("Ribbon Pig", 19)];

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    /// <summary>A kill with its message seen and the bar going up by the same amount.</summary>
    private void SeenKill(KillTracker k, long exp, string map = Rain)
    {
        k.Kill(exp, map);
        k.BarGain(exp, map);
        _time.Advance(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void Each_exp_message_is_one_kill_without_grouping_when_there_is_no_mob_data()
    {
        var k = new KillTracker(_time);
        SeenKill(k, 19);
        SeenKill(k, 19);
        SeenKill(k, 10);
        SeenKill(k, 13, Pigs);

        var s = k.Stats(TimeSpan.FromMinutes(30));
        Assert.Equal(4, s.Total);
        Assert.Equal(0, s.EstimatedMissed);
        Assert.False(s.MobDataAvailable);
        Assert.Equal(61, s.Exp);
        Assert.Equal(8, s.KillsPerHour, 3);
        // One line per map, no mob names, no grouping by amount.
        Assert.Equal([(Rain, 3L), (Pigs, 1L)], s.Lines.Select(l => (l.Map, l.Kills)));
        Assert.All(s.Lines, l => Assert.Null(l.Mob));
        // The amounts are still kept, so the kills can be named later.
        Assert.Equal(2, s.AmountsByMap[Rain][19]);
    }

    [Fact]
    public void A_missed_message_is_filled_in_from_the_status_bar()
    {
        var k = new KillTracker(_time);
        SeenKill(k, 19);
        SeenKill(k, 19);
        k.BarGain(38, Rain); // two kills, messages faded before they were read
        _time.Advance(TimeSpan.FromSeconds(10));

        var s = k.Stats(TimeSpan.FromMinutes(5));
        Assert.Equal(2, s.Seen);
        Assert.Equal(2, s.EstimatedMissed);
        Assert.Contains(s.Lines, l => l is { Estimated: true, Kills: 2 });
    }

    [Fact]
    public void The_message_may_be_read_a_little_before_or_after_the_bar_moves()
    {
        var k = new KillTracker(_time);
        SeenKill(k, 19);
        k.BarGain(19, Rain);
        _time.Advance(TimeSpan.FromSeconds(2));
        k.Kill(19, Rain); // bar first, message 2 s later
        k.Kill(19, Rain); // message first ...
        _time.Advance(TimeSpan.FromSeconds(1));
        k.BarGain(19, Rain); // ... bar 1 s later
        _time.Advance(TimeSpan.FromSeconds(30));

        var s = k.Stats(TimeSpan.FromMinutes(5));
        Assert.Equal(3, s.Seen);
        Assert.Equal(0, s.EstimatedMissed);
        Assert.Equal(0, s.OtherExp);
    }

    [Fact]
    public void Big_unexplained_jumps_are_not_kills()
    {
        var k = new KillTracker(_time);
        SeenKill(k, 19);
        k.BarGain(2021, Rain); // quest reward, shown in the chat box
        _time.Advance(TimeSpan.FromSeconds(10));

        var s = k.Stats(TimeSpan.FromMinutes(5));
        Assert.Equal(1, s.Total);
        Assert.Equal(2021, s.OtherExp);
    }

    [Fact]
    public void Solo_kills_are_named_by_their_exact_exp()
    {
        var k = new KillTracker(_time);
        for (var i = 0; i < 5; i++) SeenKill(k, 19);
        for (var i = 0; i < 3; i++) SeenKill(k, 15);

        var s = k.Stats(TimeSpan.FromMinutes(5), map => map == Rain ? RainMobs : null);
        Assert.True(s.MobDataAvailable);
        Assert.Null(s.Multiplier);
        Assert.Contains(new KillLine(Rain, "Ribbon Pig", 5, 95, false), s.Lines);
        Assert.Contains(new KillLine(Rain, "Orange Mushroom", 3, 45, false), s.Lines);
    }

    [Fact]
    public void An_exp_event_multiplier_is_detected()
    {
        var k = new KillTracker(_time);
        for (var i = 0; i < 4; i++) SeenKill(k, 38); // Ribbon Pig at 2x
        SeenKill(k, 20);                            // Slime at 2x (10 × 2 = 20 also isn't a 1x mob)

        var s = k.Stats(TimeSpan.FromMinutes(5), _ => RainMobs);
        Assert.Equal(2, s.Multiplier);
        Assert.Contains(new KillLine(Rain, "Ribbon Pig", 4, 152, false), s.Lines);
        Assert.Contains(new KillLine(Rain, "Slime", 1, 20, false), s.Lines);
    }

    [Fact]
    public void Party_shares_are_named_only_when_one_mob_fits()
    {
        var k = new KillTracker(_time);
        SeenKill(k, 19); // solo-exact Ribbon Pig, sets multiplier 1
        SeenKill(k, 22); // more than Slime or Mushroom can give, even with party bonus: Ribbon Pig
        SeenKill(k, 6);  // a share that any of the three could give

        var s = k.Stats(TimeSpan.FromMinutes(5), _ => RainMobs);
        Assert.Contains(new KillLine(Rain, "Ribbon Pig", 1, 19, false), s.Lines);
        Assert.Contains(new KillLine(Rain, "Ribbon Pig", 1, 22, true), s.Lines);
        Assert.Contains(new KillLine(Rain, null, 1, 6, false), s.Lines);
    }

    [Fact]
    public void On_a_map_with_one_mob_every_party_share_is_that_mob()
    {
        var k = new KillTracker(_time);
        SeenKill(k, 7, Pigs);
        SeenKill(k, 9, Pigs);

        var s = k.Stats(TimeSpan.FromMinutes(5), _ => [new MobInfo("Ribbon Pig", 19)]);
        Assert.Equal([new KillLine(Pigs, "Ribbon Pig", 2, 16, true)], s.Lines);
    }

    [Fact]
    public void Session_counts_kills_from_the_pickup_log_and_the_status_bar()
    {
        var s = new TrackerSession(new PriceBook(), time: _time);
        s.FeedMapName(Rain);
        s.FeedStatus(1000, 10.00m, null, null, null, null);
        _time.Advance(TimeSpan.FromSeconds(1));
        s.FeedStatus(1000, 10.00m, null, null, null, null); // confirmed twice
        _time.Advance(TimeSpan.FromSeconds(1));

        s.FeedPickupLog(["You received EXP (+19)"]);
        s.FeedStatus(1019, 10.19m, null, null, null, null);
        _time.Advance(TimeSpan.FromSeconds(1));
        s.FeedStatus(1019, 10.19m, null, null, null, null);
        _time.Advance(TimeSpan.FromSeconds(10));

        var kills = s.Snapshot().Kills!;
        Assert.Equal(1, kills.Seen);
        Assert.Equal(0, kills.EstimatedMissed);
        Assert.Equal(Rain, kills.Lines.Single().Map);
    }
}
