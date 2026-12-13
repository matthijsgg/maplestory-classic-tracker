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
    ];

    private static readonly IReadOnlyList<MobInfo> BoarMap = [new("Wild Boar", 20), new("Fire Boar", 25)];

    private GameDataStore Store() =>
        GameDataStore.For(new GameDataClient(new GameDataSettings(), _io.Http, _cache, gap: TimeSpan.Zero), "1.2", Mobs, Items, []);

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

    [Fact]
    public void An_item_named_after_a_monster_that_isnt_on_the_map_cant_drop_there()
    {
        var v = Store().Vocabulary;
        Assert.True(v.Fits("Wild Boar Tooth", [.. BoarMap]));
        Assert.True(v.Fits("Firewood", [.. BoarMap]));
        Assert.False(v.Fits("Cerebes' Tooth", [.. BoarMap]));
        Assert.True(v.Fits("Cerebes' Tooth", null)); // map's monsters not known: anything can
        Assert.Equal(["Fire Boar's Nose", "Wild Boar Tooth"], v.OwnDrops([.. BoarMap]).Order());
        Assert.DoesNotContain("Cerebes' Tooth", v.ByTab([.. BoarMap])["Etc"]);
        Assert.Contains("Firewood", v.ByTab([.. BoarMap])["Etc"]);
    }

    private TrackerSession Session(GameDataStore? store, IReadOnlyList<MobInfo>? mobs = null)
    {
        var s = new TrackerSession(new Pricing.PriceBook { GameData = store }) { MobsForMap = _ => mobs ?? BoarMap };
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
