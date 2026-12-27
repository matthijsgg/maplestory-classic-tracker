using System.Text.Json;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>Drop rates per monster: what is recorded (<see cref="DropStretch"/>) and what is made of it (<see cref="DropRates"/>).</summary>
public sealed class DropRateTests : IDisposable
{
    private const string Map = "Perion: Wild Boar Land";
    private static readonly MobInfo Boar = new("Wild Boar", 42), Stump = new("Axe Stump", 28);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mt-droprates-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly DropTable NoTable = new(new Dictionary<string, IReadOnlyList<string>>());

    private static readonly DropTable Table = new(new Dictionary<string, IReadOnlyList<string>>
    {
        ["Wild Boar"] = ["Red Potion", "Leather"],
        ["Axe Stump"] = ["Red Potion", "Firewood"],
    });

    private static readonly DropVocabulary Vocabulary = new(["Wild Boar", "Axe Stump"],
        [new GameItem(1, "Wild Boar Tooth", "Etc", "Other", "Monster Drop", false)], Table);

    private static int _next;

    private static DropStretch Stretch(long boars, long stumps, params (string Item, long Times)[] drops) => new()
    {
        Id = $"s{_next++}", Map = Map, Party = DropStretch.Solo,
        Kills = new[] { ("Wild Boar", boars), ("Axe Stump", stumps) }.Where(k => k.Item2 > 0).ToDictionary(k => k.Item1, k => k.Item2),
        Drops = drops.Where(d => d.Times > 0).Select(d => new DropCount(d.Item, d.Times, d.Times)).ToList(),
    };

    private static DropRate? Rate(DropRateResult r, string mob, string item) =>
        r.Monsters.Single(m => m.Mob == mob).Drops.SingleOrDefault(d => d.Item == item);

    // ── Rates ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void With_one_monster_the_rate_is_drops_per_kill()
    {
        var r = DropRates.Build([Stretch(100, 0, ("Leather", 8)), Stretch(100, 0, ("Leather", 12))], null, Table);
        var leather = Rate(r, "Wild Boar", "Leather")!;
        Assert.Equal(0.1, leather.Rate, 6);
        Assert.Equal(20, leather.Drops, 6);
        Assert.False(leather.Shared);
        // 20 drops: the true mean is 12.2 to 30.9 (exact Poisson, 95%).
        Assert.Equal(0.061, leather.Low, 3);
        Assert.Equal(0.154, leather.High, 3);
    }

    [Fact]
    public void An_item_named_after_a_monster_or_listed_for_one_is_only_that_ones()
    {
        var r = DropRates.Build([Stretch(100, 300, ("Wild Boar Tooth", 50), ("Leather", 5))], Vocabulary, Table);
        Assert.Equal(0.5, Rate(r, "Wild Boar", "Wild Boar Tooth")!.Rate, 6);
        Assert.False(Rate(r, "Wild Boar", "Wild Boar Tooth")!.Shared);
        Assert.Equal(0.05, Rate(r, "Wild Boar", "Leather")!.Rate, 6);
        Assert.Empty(r.Monsters.Single(m => m.Mob == "Axe Stump").Drops);
    }

    [Fact]
    public void Another_mix_of_kills_tells_which_monster_drops_a_shared_item()
    {
        // Truth: boars 20%, stumps 5%.
        var r = DropRates.Build(
            [Stretch(1000, 200, ("Red Potion", 210)), Stretch(200, 1000, ("Red Potion", 90))], null, Table);
        var (boar, stump) = (Rate(r, "Wild Boar", "Red Potion")!, Rate(r, "Axe Stump", "Red Potion")!);
        Assert.Equal(0.20, boar.Rate, 3);
        Assert.Equal(0.05, stump.Rate, 3);
        Assert.True(boar.Shared && stump.Shared);
        Assert.InRange(boar.High - boar.Low, 0.01, 0.08);
    }

    [Fact]
    public void Kills_that_never_differ_in_mix_give_an_honestly_wide_range()
    {
        var r = DropRates.Build(
            [Stretch(100, 100, ("Red Potion", 10)), Stretch(200, 200, ("Red Potion", 20))], null, Table);
        foreach (var mob in new[] { "Wild Boar", "Axe Stump" })
        {
            var d = Rate(r, mob, "Red Potion")!;
            Assert.Equal(0, d.Low);
            Assert.True(d.High >= 0.1, $"{d}"); // it may have dropped all 30
        }
    }

    [Fact]
    public void An_item_no_table_knows_may_be_from_any_monster_there()
    {
        var r = DropRates.Build([Stretch(100, 100, ("Event Leaf", 10))], null, Table);
        Assert.NotNull(Rate(r, "Wild Boar", "Event Leaf"));
        Assert.NotNull(Rate(r, "Axe Stump", "Event Leaf"));
    }

    [Fact]
    public void Simulated_play_on_a_mixed_map_gives_the_true_rates_back_within_the_ranges()
    {
        var random = new Random(7);
        int Poisson(double mean)
        {
            var (limit, n, p) = (Math.Exp(-mean), 0, random.NextDouble());
            while (p > limit)
            {
                n++;
                p *= random.NextDouble();
            }
            return n;
        }

        const double boarRate = 0.10, stumpRate = 0.03;
        int inside = 0, runs = 300;
        double boarSum = 0, stumpSum = 0;
        for (var run = 0; run < runs; run++)
        {
            var data = Enumerable.Range(0, 60).Select(_ =>
            {
                // About as many of both, a bit more of one now and then: a normal map.
                int boars = random.Next(30, 90), stumps = random.Next(30, 90);
                return Stretch(boars, stumps, ("Red Potion", Poisson(boars * boarRate + stumps * stumpRate)));
            }).ToList();
            var r = DropRates.Build(data, null, Table);
            var boar = Rate(r, "Wild Boar", "Red Potion")!;
            boarSum += boar.Rate;
            stumpSum += Rate(r, "Axe Stump", "Red Potion")?.Rate ?? 0;
            if (boar.Low <= boarRate && boarRate <= boar.High) inside++;
        }
        Assert.Equal(boarRate, boarSum / runs, 0.005);
        Assert.Equal(stumpRate, stumpSum / runs, 0.005);
        Assert.InRange(inside / (double)runs, 0.92, 0.99); // the range says 95%
    }

    [Fact]
    public void Party_unclear_and_repeated_stretches_dont_count()
    {
        var good = Stretch(100, 0, ("Leather", 10));
        var r = DropRates.Build(
        [
            good, good, // the same one sent twice
            Stretch(50, 0, ("Leather", 0)) with { Party = DropStretch.InParty },
            Stretch(50, 0, ("Leather", 0)) with { UnnamedKills = 30 },
            Stretch(50, 0, ("Leather", 50)) with { Version = 99 },
        ], null, Table);
        Assert.Equal(100, r.Monsters.Single().Kills);
        Assert.Equal(0.1, Rate(r, "Wild Boar", "Leather")!.Rate, 6);
        Assert.Equal(50, r.PartyKills);
        Assert.Equal(80, r.UnclearKills);
    }

    // ── Recording ──────────────────────────────────────────────────────────────────────────────────────────

    private TrackerSession Session()
    {
        var s = new TrackerSession(new PriceBook(), time: _time) { MobsForMap = _ => [Boar, Stump] };
        s.FeedMapName(Map);
        return s;
    }

    /// <summary>A message on its own in the log, after the one before it has faded.</summary>
    private void Say(TrackerSession s, string line)
    {
        for (var i = 0; i < 5; i++)
        {
            s.FeedPickupLog(Array.Empty<string>());
            _time.Advance(TimeSpan.FromSeconds(3));
        }
        s.FeedPartyPanel(null); // no party
        s.FeedPickupLog([line]);
    }

    private const string BoarKill = "You received EXP (+42)", StumpKill = "You received EXP (+28)";
    private static string Item(string name) => $"You have gained an item ({name})";

    [Fact]
    public void A_session_records_kills_and_pickups_by_monster()
    {
        var s = Session();
        for (var i = 0; i < 3; i++) Say(s, BoarKill);
        Say(s, StumpKill);
        Say(s, Item("Firewood"));
        Say(s, "You have gained mesos (+55)");

        var d = Assert.Single(s.DropStretches());
        Assert.Equal(DropStretch.Solo, d.Party);
        Assert.Equal(Map, d.Map);
        Assert.Equal("2026-12-26", d.Day);
        Assert.Equal(3, d.Kills["Wild Boar"]);
        Assert.Equal(1, d.Kills["Axe Stump"]);
        Assert.Equal(new DropCount("Firewood", 1, 1), Assert.Single(d.Drops));
        Assert.Equal((1, 55), (d.MesoDrops, d.Mesos));
    }

    [Fact]
    public void Another_ten_minutes_is_another_stretch_and_a_late_pickup_stays_with_its_kill()
    {
        var s = Session();
        Say(s, BoarKill);
        _time.Advance(TimeSpan.FromMinutes(9));
        Say(s, BoarKill);
        _time.Advance(TimeSpan.FromSeconds(30));
        Say(s, Item("Leather")); // past ten minutes, but of the kill before
        Say(s, StumpKill);

        var all = s.DropStretches();
        Assert.Equal(2, all.Count);
        Assert.Equal("Leather", Assert.Single(all[0].Drops).Item);
        Assert.Empty(all[1].Drops);
        Assert.Equal(2, all.Select(x => x.Id).Distinct().Count());
    }

    [Fact]
    public void An_item_long_after_the_last_kill_is_no_drop()
    {
        var s = Session();
        Say(s, BoarKill);
        _time.Advance(DropLog.MaxPickupDelay);
        Say(s, Item("Leather"));
        Assert.Empty(Assert.Single(s.DropStretches()).Drops);
    }

    [Fact]
    public void Picking_up_everything_marks_only_the_kills_made_while_it_was_on()
    {
        var s = Session();
        Assert.False(s.FullLoot);
        Say(s, BoarKill);
        s.FullLoot = true;
        Say(s, StumpKill);
        s.FullLoot = false;
        Say(s, Item("Firewood")); // picked up after, but of the kill before
        Say(s, BoarKill);

        var all = s.DropStretches(); // one time slot, in two parts
        Assert.Equal(2, all.Count);
        Assert.Equal(2, all.Select(x => x.Id).Distinct().Count());
        var full = all.Single(x => x.FullLoot);
        Assert.Equal("Axe Stump", Assert.Single(full.Kills).Key);
        Assert.Equal("Firewood", Assert.Single(full.Drops).Item);
        var rest = all.Single(x => !x.FullLoot);
        Assert.Equal(2, rest.Kills["Wild Boar"]);
        Assert.Empty(rest.Drops);
    }

    [Fact]
    public void Monsters_with_the_same_exp_are_counted_as_one_of_the_two()
    {
        MobInfo lupin = new("Lupin", 56), fireBoar = new("Fire Boar", 56);
        var s = new TrackerSession(new PriceBook(), time: _time) { MobsForMap = _ => [lupin, fireBoar] };
        s.FeedMapName("Perion: Warrior's Rocky Mountain");
        for (var i = 0; i < 7; i++) Say(s, "You received EXP (+56)"); // enough to call the map misread if none fitted
        Say(s, Item("Leather"));

        var stretch = Assert.Single(s.DropStretches());
        Assert.Equal(("Fire Boar or Lupin", 7L), (Assert.Single(stretch.Kills).Key, stretch.Kills.Values.Single()));
        Assert.Equal(0, stretch.UnnamedKills);
        var line = Assert.Single(s.Snapshot().Kills!.Lines, l => l.Mob is not null);
        Assert.Equal("Fire Boar or Lupin", line.Mob);

        // The drop table's items of either are theirs, not another monster's killed there.
        var table = new DropTable(new Dictionary<string, IReadOnlyList<string>> { ["Lupin"] = ["Leather"] });
        var r = DropRates.Build([stretch with { Kills = new() { ["Fire Boar or Lupin"] = 7, ["Stump"] = 7 } }], null, table);
        Assert.Equal(1 / 7.0, Rate(r, "Fire Boar or Lupin", "Leather")!.Rate, 6);
        Assert.Null(Rate(r, "Stump", "Leather"));
    }

    [Fact]
    public void Kills_shared_with_a_party_mark_the_stretch()
    {
        var s = Session();
        Say(s, BoarKill);
        s.Kills.Kill(20, Map, bonus: 2);
        Assert.Equal(DropStretch.InParty, Assert.Single(s.DropStretches()).Party);
    }

    [Fact]
    public void Saved_with_the_session_also_by_the_autosave_and_read_back()
    {
        var s = Session();
        Say(s, BoarKill);
        Say(s, Item("Leather"));
        for (var i = 0; i < 12; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(10));
            s.FeedStatus(1000, 10m, null, null, null, null);
        }
        var log = new SessionLog(Path.Combine(_dir, "sessions.jsonl"));
        log.SaveCurrent(s.StartedAt, s.Snapshot(), s.DropStretches());
        log.RecoverCurrent(); // as after a crash
        log.Append(s.StartedAt, s.Snapshot(), s.DropStretches());

        var saved = new SessionHistory(log.FilePath).Read().Sessions.Select(x => Assert.Single(x.DropData!)).ToList();
        Assert.Equal(2, saved.Count);
        Assert.Equal(saved[0].Id, saved[1].Id);
        Assert.Equal(1, saved[0].Kills["Wild Boar"]);
        // The same session twice still counts once.
        Assert.Equal(1, Rate(DropRates.Build(saved, null, NoTable), "Wild Boar", "Leather")!.Rate, 6);
    }

    /// <summary>These records are meant to be shared one day: a new field must be a deliberate choice, and never say who played.</summary>
    [Fact]
    public void A_stretch_holds_exactly_these_fields()
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(Stretch(1, 1, ("Leather", 1)), SessionLog.Json));
        Assert.Equal(
            ["day", "drops", "expMultiplier", "fullLoot", "gameData", "id", "kills", "level", "map", "mesoDrops", "mesos", "missedKills",
             "party", "tracker", "unidentifiedDrops", "unnamedKills", "version"],
            json.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }
}
