using MapleTracker.Core.Parsing;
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
    public void Without_mob_data_kills_are_listed_per_exp_amount_over_all_maps()
    {
        var k = new KillTracker(_time);
        SeenKill(k, 19);
        SeenKill(k, 19);
        SeenKill(k, 10);
        SeenKill(k, 13, Pigs);
        SeenKill(k, 10, Pigs);

        var s = k.Stats(TimeSpan.FromMinutes(30));
        Assert.Equal(5, s.Total);
        Assert.Equal(0, s.EstimatedMissed);
        Assert.False(s.MobDataAvailable);
        Assert.Equal(71, s.Exp);
        Assert.Equal(10, s.KillsPerHour, 3);
        // One line per EXP amount, not split by map; most kills first, then the bigger amount.
        Assert.Equal([(19L, 2L), (10L, 2L), (13L, 1L)], s.Lines.Select(l => (l.ExpEach!.Value, l.Kills)));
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
        Assert.Equal(new KillLine(null, null, 2, 38, false, Estimated: true), s.Lines[^1]);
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
        // The bar gained just what the messages said: no party bonus, so solo.
        Assert.Contains(new KillLine("Ribbon Pig", 19, 5, 95, false) { Regime = KillRegime.Solo }, s.Lines);
        Assert.Contains(new KillLine("Orange Mushroom", 15, 3, 45, false) { Regime = KillRegime.Solo }, s.Lines);
    }

    [Fact]
    public void An_exp_event_multiplier_is_detected()
    {
        var k = new KillTracker(_time);
        for (var i = 0; i < 4; i++) SeenKill(k, 38); // Ribbon Pig at 2x
        SeenKill(k, 20);                            // Slime at 2x (10 × 2 = 20 also isn't a 1x mob)

        var s = k.Stats(TimeSpan.FromMinutes(5), _ => RainMobs);
        Assert.Equal(2, s.Multiplier);
        Assert.Contains(new KillLine("Ribbon Pig", 38, 4, 152, false) { Regime = KillRegime.Solo }, s.Lines);
        Assert.Contains(new KillLine("Slime", 20, 1, 20, false) { Regime = KillRegime.Solo }, s.Lines);
    }

    [Fact]
    public void Lowered_amounts_are_named_only_when_one_or_two_mobs_fit()
    {
        var k = new KillTracker(_time);
        SeenKill(k, 19); // solo-exact Ribbon Pig, sets multiplier 1
        SeenKill(k, 26); // more than any mob here gives: no share can be that (the party bonus is a line of its own)
        SeenKill(k, 6);  // a share that any of the three could give
        SeenKill(k, 14); // Orange Mushroom or Ribbon Pig, not Slime

        var s = k.Stats(TimeSpan.FromMinutes(5), _ => RainMobs);
        Assert.Contains(s.Lines, l => l is { Mob: "Ribbon Pig", ExpEach: 19, Probable: false });
        Assert.Contains(s.Lines, l => l is { Mob: null, ExpEach: 26 });
        Assert.Contains(s.Lines, l => l is { Mob: null, ExpEach: 6 });
        Assert.Contains(s.Lines, l => l is { Mob: "Orange Mushroom or Ribbon Pig", ExpEach: 14, Probable: true });
    }

    [Fact]
    public void Exact_amounts_round_halves_up_like_the_game()
    {
        var k = new KillTracker(_time);
        for (var i = 0; i < 3; i++) SeenKill(k, 18); // Twelve × 1.5 = 18
        SeenKill(k, 17);                             // Eleven × 1.5 = 16.5: 17, where .NET's default rounding gives 16

        var s = k.Stats(TimeSpan.FromMinutes(5), _ => [new MobInfo("Eleven", 11), new MobInfo("Twelve", 12)]);
        Assert.Equal(1.5, s.Multiplier);
        Assert.Contains(s.Lines, l => l is { Mob: "Eleven", ExpEach: 17, Probable: false });
    }

    [Fact]
    public void A_name_of_several_maps_is_the_map_whose_mobs_give_the_solo_kills_exp()
    {
        IReadOnlyList<MobInfo> town = [new("Ten", 10) { Maps = [1] }, new("Seventeen", 17) { Maps = [2] }];
        var k = new KillTracker(_time);
        SeenKill(k, 17);
        SeenKill(k, 10);
        SeenKill(k, 17);
        Assert.Contains(k.Stats(TimeSpan.FromMinutes(5), _ => town).Lines, l => l.Mob == "Ten"); // 2 against 1: not yet

        SeenKill(k, 17);
        var s = k.Stats(TimeSpan.FromMinutes(5), _ => town);
        Assert.Contains(s.Lines, l => l is { Mob: "Seventeen", Kills: 4, Probable: true });
        // Map 2 has no "Ten": its 10 is a Seventeen lowered by someone else, not a Ten.
        Assert.DoesNotContain(s.Lines, l => l.Mob == "Ten");
        Assert.Empty(s.MobsDoNotFit);
    }

    [Fact]
    public void Solo_kills_that_fit_none_of_the_maps_mobs_mean_the_map_was_misread()
    {
        var k = new KillTracker(_time);
        for (var i = 0; i < KillTracker.MisfitAfter - 1; i++) SeenKill(k, 14); // no mob's EXP, under any multiplier
        var s = k.Stats(TimeSpan.FromMinutes(5), _ => RainMobs);
        Assert.Empty(s.MobsDoNotFit); // too few to tell
        Assert.Contains(s.Lines, l => l.Mob is not null); // named "≈" from the map's mobs meanwhile

        SeenKill(k, 14);
        s = k.Stats(TimeSpan.FromMinutes(5), _ => RainMobs);
        Assert.Equal([Rain], s.MobsDoNotFit);
        Assert.All(s.Lines, l => Assert.Null(l.Mob)); // not named from the wrong map's mobs
    }

    [Fact]
    public void A_map_with_one_exact_kill_fits()
    {
        var k = new KillTracker(_time);
        for (var i = 0; i < KillTracker.MisfitAfter; i++) SeenKill(k, 14); // lowered by someone else
        SeenKill(k, 19);
        Assert.Empty(k.Stats(TimeSpan.FromMinutes(5), _ => RainMobs).MobsDoNotFit);
    }

    [Fact]
    public void Differently_garbled_readings_of_one_map_confirm_it()
    {
        // Sleepywood read three ways: compared raw, no two readings were the same, and the map never changed.
        var s = new TrackerSession(new PriceBook(), time: _time)
        {
            CorrectMapName = read => read.StartsWith("D") ? "Dungeon: Sleepywood" : null,
        };
        var keys = new List<string>();
        Assert.False(MapNames.Confirmed(keys, s.MapReadingKey("Dunoeon: Sleepywoorl")));
        Assert.True(MapNames.Confirmed(keys, s.MapReadingKey("Dungeon: Sleepywoot")));
        Assert.True(MapNames.Confirmed(keys, s.MapReadingKey("Dungeon Sleepyw0od")));
        // Readings the game data can't place are still compared by themselves, I/l/1 alike.
        Assert.False(MapNames.Confirmed(keys, s.MapReadingKey("Ant Tunnel I")));
        Assert.True(MapNames.Confirmed(keys, s.MapReadingKey("Ant Tunnel l")));
    }

    [Fact]
    public void On_a_map_with_one_mob_every_party_share_is_that_mob()
    {
        var k = new KillTracker(_time);
        SeenKill(k, 7, Pigs);
        SeenKill(k, 9, Pigs);

        var s = k.Stats(TimeSpan.FromMinutes(5), _ => [new MobInfo("Ribbon Pig", 19)]);
        Assert.Equal([new KillLine("Ribbon Pig", null, 2, 16, true)], s.Lines);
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
        Assert.Equal(19, kills.Lines.Single().ExpEach);
        Assert.Equal(1, kills.AmountsByMap[Rain][19]);
    }

    [Fact]
    public void The_same_mob_on_two_maps_is_one_line()
    {
        var k = new KillTracker(_time);
        SeenKill(k, 19);
        SeenKill(k, 19, Pigs);
        SeenKill(k, 19, Pigs);

        var s = k.Stats(TimeSpan.FromMinutes(5), _ => RainMobs);
        Assert.Equal([new KillLine("Ribbon Pig", 19, 3, 57, false)], s.Lines);
        Assert.Equal(2, s.AmountsByMap[Pigs][19]); // still kept per map for sessions.jsonl
    }
}
