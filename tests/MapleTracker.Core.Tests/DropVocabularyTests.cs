using MapleTracker.Core.GameData;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Tests;

/// <summary>
/// Uncertain pickup readings only snap to items that can drop on the map (2026-12-13: a misread "Wild Boar Tooth"
/// became "Cerebes' Tooth" on a Wild Boar map), drops that match nothing aren't shown, and the Kills panel lists
/// monsters, not EXP amounts.
/// </summary>
public sealed class DropVocabularyTests : IDisposable
{
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "mt-vocab-" + Guid.NewGuid().ToString("N"));
    private readonly FakeMapleIo _io = new();

    public void Dispose()
    {
        _io.Dispose();
        if (Directory.Exists(_cache)) Directory.Delete(_cache, recursive: true);
    }

    private static GameItem Etc(int id, string name) => new(id, name, "Etc", "Other", "Monster Drop", false);

    private static readonly GameMobInfo[] Mobs =
        [new(1, "Wild Boar", 20), new(2, "Fire Boar", 25), new(3, "Cerebes", 60), new(4, "Jr. Necki", 21)];

    private static readonly GameItem[] Items =
    [
        Etc(4000020, "Wild Boar Tooth"), Etc(4000021, "Fire Boar's Nose"), Etc(4000022, "Cerebes' Tooth"),
        Etc(4000023, "Jr. Necki Skin"), Etc(4000003, "Firewood"), Etc(4000024, "Flaming Feather"),
        new(2000000, "Red Potion", "Use", "Consumable", "Potion", false),
        Hat(1002105, "Blue Jester"), Hat(1002106, "Brown Jester"), Hat(1002107, "Pink Jester"),
    ];

    private static GameItem Hat(int id, string name) => new(id, name, "Equip", "Armor", "Hat", false);

    private static readonly GameMapInfo[] Maps = [new(100, "Wild Boar Land", "Perion"), new(101, "Burnt Land", "Perion")];

    private static readonly IReadOnlyList<MobInfo> BoarMap = [new("Wild Boar", 20), new("Fire Boar", 25)];

    private GameDataStore Store() =>
        GameDataStore.For(new GameDataClient(new GameDataSettings(), _io.Http, _cache, gap: TimeSpan.Zero), "1.2", Mobs, Items, Maps);

    [Fact]
    public void Monster_drops_are_named_after_their_monster_and_others_after_none()
    {
        var v = Store().Vocabulary;
        Assert.Equal("wild boar", v.NamedAfter("Wild Boar Tooth"));
        Assert.Equal("cerebes", v.NamedAfter("Cerebes' Tooth"));
        Assert.Equal("fire boar", v.NamedAfter("Fire Boar's Nose"));
        Assert.Equal("jr necki", v.NamedAfter("Jr. Necki Skin"));
        Assert.Null(v.NamedAfter("Firewood"));
        Assert.Null(v.NamedAfter("Red Potion"));
    }

    private static DropTable Table() => new(new Dictionary<string, IReadOnlyList<string>>
    {
        ["Wild Boar"] = ["Wild Boar Tooth", "Red Potion"],
        ["Fire Boar"] = ["Fire Boar's Nose"],
        ["Axe Stump"] = ["Firewood"],
    });

    private const string BoarLand = "Perion: Wild Boar Land";

    [Fact]
    public void Without_a_drop_table_only_items_named_after_the_maps_monsters_are_expected()
    {
        var v = new DropVocabulary(Mobs.Select(m => m.Name), Items, new DropTable(new Dictionary<string, IReadOnlyList<string>>()));
        Assert.True(v.Expected("Wild Boar Tooth", BoarLand, [.. BoarMap], null));
        Assert.False(v.Expected("Firewood", BoarLand, [.. BoarMap], null));
        Assert.False(v.Expected("Cerebes' Tooth", BoarLand, [.. BoarMap], null));
        Assert.Equal(["Fire Boar's Nose", "Wild Boar Tooth"], v.ExpectedNames(BoarLand, [.. BoarMap], null).Order());
    }

    [Fact]
    public void Expected_are_what_the_maps_monsters_drop_by_the_table()
    {
        var v = new DropVocabulary(Mobs.Select(m => m.Name), Items, Table());
        Assert.True(v.Expected("Wild Boar Tooth", BoarLand, [.. BoarMap], null));
        Assert.True(v.Expected("Red Potion", BoarLand, [.. BoarMap], null));
        Assert.False(v.Expected("Firewood", BoarLand, [.. BoarMap], null));
        Assert.False(v.Expected("Flaming Feather", BoarLand, [.. BoarMap], null));
        Assert.False(v.Expected("Cerebes' Tooth", BoarLand, [.. BoarMap], null));
        Assert.True(v.Expected("Firewood", BoarLand, [.. BoarMap, new MobInfo("Axe Stump", 10)], null));
        Assert.True(v.Expected("My Own Item", BoarLand, [.. BoarMap], null)); // a name the game data doesn't have
        Assert.Equal(["Fire Boar's Nose", "Red Potion", "Wild Boar Tooth"], v.ExpectedNames(BoarLand, [.. BoarMap], null).Order());
    }

    [Fact]
    public void A_monster_the_table_doesnt_have_adds_only_what_is_named_after_it()
    {
        // Before 2026-12-23 one such monster let almost any item fit the map.
        var v = new DropVocabulary(Mobs.Select(m => m.Name), Items, Table());
        IReadOnlyList<MobInfo> map = [.. BoarMap, new MobInfo("Jr. Necki", 21)];
        Assert.False(v.Expected("Firewood", BoarLand, [.. map], null));
        Assert.True(v.Expected("Jr. Necki Skin", BoarLand, [.. map], null)); // named after it
        Assert.False(v.Expected("Cerebes' Tooth", BoarLand, [.. map], null));
    }

    [Fact]
    public void While_the_maps_monsters_arent_known_what_any_monster_in_the_table_drops_is_expected()
    {
        var v = new DropVocabulary(Mobs.Select(m => m.Name), Items, Table());
        Assert.True(v.Expected("Firewood", null, null, null));
        Assert.True(v.Expected("Wild Boar Tooth", null, null, null));
        Assert.False(v.Expected("Cerebes' Tooth", null, null, null)); // no monster in the table drops it
        Assert.False(v.Expected("Flaming Feather", null, null, null));
    }

    [Fact]
    public void Learned_drops_are_expected_on_their_map_and_everywhere_once_known_on_three()
    {
        var v = new DropVocabulary(Mobs.Select(m => m.Name), Items, Table());
        var learned = new LearnedDrops();
        learned.Saw(BoarLand, "Flaming Feather");
        Assert.False(v.Expected("Flaming Feather", BoarLand, [.. BoarMap], learned)); // once could be a misreading
        learned.Saw(BoarLand, "Flaming Feather");
        Assert.True(v.Expected("Flaming Feather", BoarLand, [.. BoarMap], learned));
        Assert.Contains("Flaming Feather", v.ExpectedNames(BoarLand, [.. BoarMap], learned));
        Assert.False(v.Expected("Flaming Feather", "Elsewhere", [.. BoarMap], learned));
        Assert.True(v.Expected("Flaming Feather", null, null, learned)); // map not known: anything learned

        foreach (var map in new[] { "Map A", "Map B" })
        {
            learned.Saw(map, "Flaming Feather");
            learned.Saw(map, "Flaming Feather");
        }
        Assert.True(v.Expected("Flaming Feather", "Elsewhere", [.. BoarMap], learned));
    }

    [Fact]
    public void Learned_drops_are_saved_and_loaded()
    {
        var path = Path.Combine(_cache, "learned-drops.json");
        var learned = new LearnedDrops();
        learned.Saw(BoarLand, "Firewood");
        learned.Saw(BoarLand, "Firewood");
        Assert.True(learned.Dirty);
        learned.Save(path);
        Assert.False(learned.Dirty);
        var loaded = LearnedDrops.Load(path);
        Assert.Equal(2, loaded.Sightings(BoarLand, "firewood"));
        Assert.True(loaded.Known(BoarLand, "Firewood"));
        Assert.False(LearnedDrops.Load(Path.Combine(_cache, "missing.json")).Known(BoarLand, "Firewood"));
    }

    [Fact]
    public void The_built_in_table_has_classic_worlds_boars()
    {
        var wild = DropTable.BuiltIn.DropsOf("Wild Boar");
        Assert.NotNull(wild);
        Assert.Contains("Wild Boar Tooth", wild);
        Assert.DoesNotContain("Firewood", wild);
        Assert.Contains("Firewood", DropTable.BuiltIn.DropsOf("Axe Stump")!);
        Assert.Null(DropTable.BuiltIn.DropsOf("Glowshroom")); // Classic-only: not in the v83 data
    }

    // The built-in drop table knows Wild Boar and Fire Boar.
    private TrackerSession Session(GameDataStore? store, IReadOnlyList<MobInfo>? mobs = null, LearnedDrops? learned = null)
    {
        var s = new TrackerSession(new Pricing.PriceBook { GameData = store }) { MobsForMap = _ => mobs ?? BoarMap, Learned = learned };
        s.FeedMapName("Perion: Wild Boar Land");
        return s;
    }

    /// <summary>The log as read twice: a reading with '?' counts once two readings agree.</summary>
    private static void Read(TrackerSession s, params string[] lines)
    {
        s.FeedPickupLog(lines);
        s.FeedPickupLog(lines);
    }

    [Theory]
    [InlineData("Wil? Boar Toot?")]
    [InlineData("?ild Boar Tooth")]
    [InlineData("Wlld Boar Tootn")]
    public void A_misread_drop_snaps_to_what_the_maps_monsters_drop(string reading)
    {
        var s = Session(Store());
        Read(s, $"{reading} x1 earned. (Etc)");
        var drop = Assert.Single(s.Snapshot().Drops);
        Assert.Equal("Wild Boar Tooth", drop.Item);
        Assert.True(drop.Known);
    }

    [Fact]
    public void A_reading_closest_to_another_maps_drop_doesnt_become_it()
    {
        var s = Session(Store());
        Read(s, "Cereb?s' Tooth x1 earned. (Etc)");
        Assert.DoesNotContain(s.Snapshot().Drops, d => d.Item == "Cerebes' Tooth");

        // Where Cerebes lives, it does.
        var there = Session(Store(), [new MobInfo("Cerebes", 300)]);
        Read(there, "Cereb?s' Tooth x1 earned. (Etc)");
        Assert.Equal("Cerebes' Tooth", Assert.Single(there.Snapshot().Drops).Item);
    }

    [Fact]
    public void A_poor_reading_of_an_item_no_monster_here_drops_stays_unmatched()
    {
        var s = Session(Store());
        Read(s, "Fi?ewoo? x1 earned. (Etc)");
        Assert.False(Assert.Single(s.Snapshot().Drops).Known);
    }

    [Fact]
    public void An_item_seen_this_session_wins_a_close_call()
    {
        var s = Session(Store());
        Read(s, "Firewood x1 earned. (Etc)");
        s.Snapshot();
        Read(s, "Firewood x1 earned. (Etc)", "Fi?ewoo? x1 earned. (Etc)");
        var drop = Assert.Single(s.Snapshot().Drops);
        Assert.Equal(("Firewood", 2L), (drop.Item, drop.Count));
    }

    [Fact]
    public void A_drop_read_before_the_game_data_loaded_gets_its_name_once_it_has()
    {
        var prices = new Pricing.PriceBook();
        var s = new TrackerSession(prices) { MobsForMap = _ => BoarMap };
        s.FeedMapName("Perion: Wild Boar Land");
        Read(s, "Wild Boar Toot? x1 earned. (Etc)");
        Assert.False(Assert.Single(s.Snapshot().Drops).Known);

        prices.GameData = Store();
        var drop = Assert.Single(s.Snapshot().Drops);
        Assert.Equal(("Wild Boar Tooth", true), (drop.Item, drop.Known));
    }

    [Fact]
    public void A_weakly_fitted_name_of_an_item_not_expected_here_stays_unidentified()
    {
        // The reader drew every name and this one fit best, but not clearly: on a boar map it isn't taken as Cerebes' Tooth.
        var s = Session(Store());
        s.FeedPickupLog([new PickupLogLine(0, "Cerebes' Tooth x1 earned. (Etc)", WeakName: true)]);
        var drop = Assert.Single(s.Snapshot().Drops);
        Assert.False(drop.Known);
        Assert.Equal(["'Cerebes' Tooth' unidentified"], s.TakeItemNotes());
    }

    [Fact]
    public void A_weakly_fitted_name_of_an_expected_item_is_taken()
    {
        var s = Session(Store());
        s.FeedPickupLog([new PickupLogLine(0, "Wild Boar Tooth x1 earned. (Etc)", WeakName: true)]);
        Assert.Equal(("Wild Boar Tooth", true), Assert.Single(s.Snapshot().Drops) is var d ? (d.Item, d.Known) : default);
    }

    [Fact]
    public void A_sure_reading_of_an_item_not_expected_here_counts_and_is_learned()
    {
        var learned = new LearnedDrops();
        var s = Session(Store(), learned: learned);
        Read(s, "Firewood x1 earned. (Etc)");
        var drop = Assert.Single(s.Snapshot().Drops);
        Assert.Equal(("Firewood", true), (drop.Item, drop.Known));
        Assert.Equal(1, learned.Sightings("Perion: Wild Boar Land", "Firewood"));
        Assert.Equal(["'Firewood' -> Firewood (sure, not expected here)"], s.TakeItemNotes());
    }

    [Fact]
    public void Once_learned_a_poor_reading_snaps_to_it_in_a_later_session()
    {
        var learned = new LearnedDrops();
        learned.Saw("Perion: Wild Boar Land", "Firewood");
        learned.Saw("Perion: Wild Boar Land", "Firewood");
        var s = Session(Store(), learned: learned);
        Read(s, "Fi?ewoo? x1 earned. (Etc)");
        Assert.Equal(("Firewood", true), Assert.Single(s.Snapshot().Drops) is var d ? (d.Item, d.Known) : default);
    }

    // ── Everyone's totals ──────────────────────────────────────────────────────────────────────────────────

    private static Sharing.Totals.SharedDropRates Shared(string mob = "Wild Boar", long kills = 5000, string item = "Firewood",
        double low = 0.04, string build = "1.2") =>
        Sharing.Totals.SharedDropRates.Parse(
            """{"generatedAt":"2026-12-30T04:00:00Z","gameData":"BUILD","monsters":{"MOB":{"kills":KILLS,"players":9,"fullLoot":true,"drops":[["ITEM",0.05,LOW,0.06],["Made Up Thing",0.3,0.2,0.4],["Mesos",0.6,0.5,0.7]]}}}"""
                .Replace("BUILD", build).Replace("MOB", mob).Replace("KILLS", kills.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("ITEM", item).Replace("LOW", low.ToString(System.Globalization.CultureInfo.InvariantCulture)))!;

    private TrackerSession SessionWith(Sharing.Totals.SharedDropRates? shared)
    {
        var s = new TrackerSession(new Pricing.PriceBook { GameData = Store() }) { MobsForMap = _ => BoarMap, SharedDrops = () => shared };
        s.FeedMapName("Perion: Wild Boar Land");
        return s;
    }

    [Fact]
    public void What_everyone_gets_here_with_strong_evidence_lets_a_poor_reading_snap_to_it()
    {
        var s = SessionWith(Shared());
        Read(s, "Fi?ewoo? x1 earned. (Etc)");
        Assert.Equal(("Firewood", true), Assert.Single(s.Snapshot().Drops) is var d ? (d.Item, d.Known) : default);
        var v = Store().Vocabulary;
        Assert.True(v.Expected("Firewood", BoarLand, BoarMap, null, Shared()));
        Assert.Contains("Firewood", v.ExpectedNames(BoarLand, BoarMap, null, Shared()));
    }

    [Theory]
    [InlineData(999, 0.04, "1.2", "Wild Boar")] // too few kills
    [InlineData(5000, 0, "1.2", "Wild Boar")] // its range reaches 0
    [InlineData(5000, 0.04, "1.3", "Wild Boar")] // another game data build
    [InlineData(5000, 0.04, "1.2", "Cerebes")] // a monster that doesn't live here
    public void Thin_evidence_another_build_or_another_maps_monster_widens_nothing(long kills, double low, string build, string mob)
    {
        var shared = Shared(mob, kills, low: low, build: build);
        var v = Store().Vocabulary;
        Assert.False(v.Expected("Firewood", BoarLand, BoarMap, null, shared));
        Assert.DoesNotContain("Firewood", v.ExpectedNames(BoarLand, BoarMap, null, shared));
        var s = SessionWith(shared);
        Read(s, "Fi?ewoo? x1 earned. (Etc)");
        Assert.False(Assert.Single(s.Snapshot().Drops).Known);
    }

    [Fact]
    public void Shared_names_the_game_data_lacks_and_mesos_are_never_expected()
    {
        var names = Store().Vocabulary.ExpectedNames(BoarLand, BoarMap, null, Shared());
        Assert.DoesNotContain("Made Up Thing", names);
        Assert.DoesNotContain("Mesos", names);
    }

    [Fact]
    public void Shared_rates_of_two_monsters_counted_as_one_apply_to_each()
    {
        var v = Store().Vocabulary;
        Assert.True(v.Expected("Firewood", BoarLand, BoarMap, null, Shared("Wild Boar or Jr. Necki")));
        Assert.True(v.Expected("Firewood", BoarLand, [new MobInfo("Jr Necki", 21)], null, Shared("Wild Boar or Jr. Necki")));
    }

    [Fact]
    public void Shared_rates_never_overrule_a_clear_reading()
    {
        var s = SessionWith(Shared());
        Read(s, "Flaming Feather x1 earned. (Etc)", "Wild Boar Tooth x1 earned. (Etc)");
        Assert.Equal(["Flaming Feather", "Wild Boar Tooth"], s.Snapshot().Drops.Select(d => d.Item).Order());
        Assert.All(s.Snapshot().Drops, d => Assert.True(d.Known));
    }

    [Fact]
    public void A_snapped_reading_teaches_nothing()
    {
        var learned = new LearnedDrops();
        var s = Session(Store(), learned: learned);
        Read(s, "Wil? Boar Toot? x1 earned. (Etc)");
        Assert.Equal("Wild Boar Tooth", Assert.Single(s.Snapshot().Drops).Item);
        Assert.Equal(0, learned.Sightings("Perion: Wild Boar Land", "Wild Boar Tooth"));
        Read(Session(Store(), learned: learned), "Wild Boar Tooth x1 earned. (Etc)");
        Assert.Equal(1, learned.Sightings("Perion: Wild Boar Land", "Wild Boar Tooth"));
    }

    [Fact]
    public void Unidentified_drops_are_saved_apart_and_ask_for_no_price()
    {
        var s = Session(Store());
        Read(s, "Wild Boar Tooth x1 earned. (Etc)", "Fi?ewoo? x1 earned. (Etc)");
        var snapshot = s.Snapshot();
        Assert.Equal(0, snapshot.Profit.UnpricedItems - snapshot.Drops.Count(d => d.Known && d.Value is null));
        var record = SessionRecord.From(DateTimeOffset.UnixEpoch, snapshot);
        Assert.Equal(["Wild Boar Tooth"], record.Drops!.Keys);
        Assert.Equal(["Fi?ewoo?"], record.Unidentified!.Keys);
    }

    [Fact]
    public void A_saved_session_says_which_game_data_build_its_names_are_from()
    {
        var record = SessionRecord.From(DateTimeOffset.UnixEpoch, Session(Store()).Snapshot());
        Assert.Equal("1.2", record.GameData);
        Assert.Contains("\"GameData\":\"1.2\"", System.Text.Json.JsonSerializer.Serialize(record, SessionLog.Json), StringComparison.OrdinalIgnoreCase);

        // Without game data: null, and left out of the line, as in lines from older versions.
        var without = SessionRecord.From(DateTimeOffset.UnixEpoch, Session(null).Snapshot());
        Assert.Null(without.GameData);
        Assert.DoesNotContain("gameData", System.Text.Json.JsonSerializer.Serialize(without, SessionLog.Json), StringComparison.OrdinalIgnoreCase);
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<SessionRecord>("{\"Started\":\"2026-12-01T00:00:00Z\"}", SessionLog.Json)!.GameData);
    }

    /// <summary>
    /// One Blue Jester counted as a Brown and a Pink one (2026-12-23). The map was misread, so anything the drop table has
    /// was likely, and the drop table has the Brown and the Pink Jester but no Blue one. Likely may break a tie between
    /// names; it can't overrule letters that fit another item better.
    /// </summary>
    [Theory]
    [InlineData("Blu? Jester")]
    [InlineData("BI? J?ster")]
    public void A_likely_item_never_wins_over_one_the_letters_fit_better(string reading)
    {
        var s = new TrackerSession(new Pricing.PriceBook { GameData = Store() }) { MobsForMap = _ => null };
        s.FeedMapName(BoarLand);
        Read(s, $"{reading} x1 earned. (Equip)");
        var drop = Assert.Single(s.Snapshot().Drops);
        Assert.False(drop.Known);
        Assert.Equal([$"'{reading}' unidentified"], s.TakeItemNotes());
    }

    [Fact]
    public void A_likely_item_the_letters_fit_best_is_still_snapped_to()
    {
        var s = new TrackerSession(new Pricing.PriceBook { GameData = Store() }) { MobsForMap = _ => null };
        s.FeedMapName(BoarLand);
        Read(s, "Br?wn Jest?r x1 earned. (Equip)");
        Assert.Equal(("Brown Jester", true), Assert.Single(s.Snapshot().Drops) is var d ? (d.Item, d.Known) : default);
    }

    /// <summary>The minimap's name read as "Hidden Street: Lujj'" again and again on Land of Wild Boar (2026-12-23).</summary>
    [Fact]
    public void A_minimap_reading_of_no_map_the_game_has_doesnt_replace_one_it_has()
    {
        var s = Session(Store());
        s.FeedMapName("Hidden Street: Lujj'");
        Assert.Equal(BoarLand, s.MapName);
        s.FeedMapName("Perion: Burnt Land");
        Assert.Equal("Perion: Burnt Land", s.MapName);
    }

    [Fact]
    public void Nothing_is_learned_on_a_map_the_game_doesnt_have()
    {
        var learned = new LearnedDrops();
        var s = new TrackerSession(new Pricing.PriceBook { GameData = Store() }) { MobsForMap = _ => BoarMap, Learned = learned };
        s.FeedMapName("Hidden Street: Lujj'"); // nothing better read yet: it stands for now
        Read(s, "Firewood x1 earned. (Etc)");
        Assert.True(Assert.Single(s.Snapshot().Drops).Known);
        Assert.Equal(0, learned.Sightings("Hidden Street: Lujj'", "Firewood"));
    }

    // ── Kills by monster ───────────────────────────────────────────────────────────────────────────────────

    private static KillStats Stats(params KillLine[] lines) =>
        new(lines.Where(l => !l.Estimated).Sum(l => l.Kills), lines.Where(l => l.Estimated).Sum(l => l.Kills), 0, 0, 0, null, true,
            lines.OrderByDescending(l => l.Kills).ToList(), new Dictionary<string, IReadOnlyDictionary<long, long>>());

    [Fact]
    public void Two_monsters_in_a_party_are_two_lines_and_the_rest_one()
    {
        var k = Stats(
            new KillLine("Wild Boar", null, 120, 0, true) { Regime = KillRegime.Unknown },
            new KillLine("Fire Boar", null, 40, 0, false),
            new KillLine(null, 23, 2, 0, false) { Regime = KillRegime.Shared },
            new KillLine(null, 17, 1, 0, false) { Regime = KillRegime.Shared },
            new KillLine(null, 31, 1, 0, false) { Regime = KillRegime.Solo },
            new KillLine(null, null, 6, 0, false, Estimated: true));
        var lines = k.ByMonster(5);
        Assert.Equal([("Wild Boar", 120L), ("Fire Boar", 40L), ((string?)null, 10L)], lines.Select(l => (l.Mob, l.Kills)));
        Assert.True(lines[^1].Other);
        Assert.Equal(k.Total, lines.Sum(l => l.Kills));
    }

    [Fact]
    public void Without_names_a_repeated_solo_amount_stands_for_a_monster()
    {
        var k = Stats(new KillLine(null, 20, 50, 0, false) { Regime = KillRegime.Solo }, new KillLine(null, 26, 2, 0, false) { Regime = KillRegime.Solo });
        Assert.Equal([(20L, 50L), ((long?)null, 2L)], k.ByMonster(5).Select(l => (l.ExpEach, l.Kills)));
    }

    [Fact]
    public void Never_more_lines_than_asked()
    {
        var k = Stats([.. Enumerable.Range(1, 9).Select(i => new KillLine($"Mob {i}", null, 100 - i, 0, false))]);
        var lines = k.ByMonster(4);
        Assert.Equal(4, lines.Count);
        Assert.True(lines[^1].Other);
        Assert.Equal(k.Total, lines.Sum(l => l.Kills));
    }
}
