using System.Text.Json;
using System.Text.Json.Nodes;
using MapleTracker.Core.Tracking;
using static MapleTracker.Aggregate.Tests.Fixture;

namespace MapleTracker.Aggregate.Tests;

public sealed class KeyAndNumberTests
{
    [Theory]
    [InlineData("Forest Up North IX", "forest-up-north-ix")]
    [InlineData("Curse Eye or Cold Eye", "curse-eye-or-cold-eye")]
    [InlineData("Jr. Necki", "jr-necki")]
    [InlineData("Pig's Head", "pig-s-head")]
    [InlineData("  Line 1 <Area 1>  ", "line-1-area-1")]
    [InlineData("--", "x")]
    public void Keys_are_the_name_lowercased_with_dashes(string name, string key) => Assert.Equal(key, Keys.Slug(name));

    [Fact]
    public void Names_giving_the_same_key_are_numbered_in_name_order_skipping_taken_keys()
    {
        var keys = Keys.For(["Mushroom-Town", "Mushroom town", "Mushroom Town 2", "Mushroom Town"]);
        Assert.Equal("mushroom-town", keys["Mushroom Town"]);
        Assert.Equal("mushroom-town-2", keys["Mushroom Town 2"]);
        Assert.Equal("mushroom-town-3", keys["Mushroom town"]);
        Assert.Equal("mushroom-town-4", keys["Mushroom-Town"]);
    }

    [Fact]
    public void Median_and_quartiles_interpolate_between_values()
    {
        double[] v = [4, 1, 3, 2];
        Assert.Equal(2.5, Stats.Median(v));
        Assert.Equal(1.75, Stats.Quantile(v, 0.25));
        Assert.Equal(3.25, Stats.Quantile(v, 0.75));
        Assert.Equal(7, Stats.Median([7]));
    }

    [Theory]
    [InlineData(152345, 3, 152000)]
    [InlineData(0.27846, 3, 0.278)]
    [InlineData(3.64, 2, 3.6)]
    [InlineData(0.000123456, 3, 0.000123)]
    [InlineData(142500, 3, 143000)]
    public void Rounds_to_significant_figures(double x, int figures, double expected) => Assert.Equal(expected, Stats.Sig(x, figures));

    [Fact]
    public void Poisson_tail_matches_known_values()
    {
        Assert.Equal(1, Stats.PoissonAtLeast(0, 3));
        Assert.Equal(1 - Math.Exp(-1), Stats.PoissonAtLeast(1, 1), 10);
        Assert.Equal(4.6498e-5, Stats.PoissonAtLeast(10, 2), 8); // 1 − CDF(9; 2)
        Assert.True(Stats.PoissonAtLeast(1134, 195.7) < 1e-100);
        Assert.True(Stats.PoissonAtLeast(100, 110) > 0.8);
    }

    [Fact]
    public void One_in_n_has_the_frequent_end_first_and_no_upper_end_when_the_rate_may_be_zero()
    {
        var (oneIn, low, high) = Aggregator.OneIn(new DropRate("Snail Shell", 100, 0.25, 0.2, 0.3, false));
        Assert.Equal(4, oneIn);
        Assert.Equal(3.3, low);
        Assert.Equal(5, high);
        Assert.True(low < oneIn && oneIn < high);
        Assert.Null(Aggregator.OneIn(new DropRate("Snail Shell", 1, 0.01, 0, 0.05, true)).High);
    }
}

public sealed class AggregatorTests : IDisposable
{
    private readonly Fixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private AggregateOutput Run(IEnumerable<ExportLine> lines) =>
        new Aggregator(_fixture.Game(), new AggregateOptions { GeneratedAt = new DateTimeOffset(2026, 12, 30, 4, 0, 0, TimeSpan.Zero) }).Run(lines);

    private static JsonNode File(AggregateOutput o, string path) => JsonSerializer.SerializeToNode(o.Files[path], Json.Options)!;

    private static JsonArray Rows(AggregateOutput o) => File(o, "training.json")["rows"]!.AsArray();

    private static JsonNode? Row(AggregateOutput o, string map, int band, string job = "all", string party = "solo") =>
        Rows(o).FirstOrDefault(r => (string)r!["map"]! == map && (int)r["levelBand"]! == band && (string)r["job"]! == job && (string)r["party"]! == party);

    private static string P(int n) => Hex32(1000 + n);

    [Fact]
    public void A_cell_needs_three_players_and_two_days()
    {
        // Two players on two days; three players on one day: neither is shown.
        Assert.Empty(Rows(Run([
            Stat(P(1), "Pig Beach", 5, 60, 10000, day: "2026-12-20"), Stat(P(2), "Pig Beach", 5, 60, 10000, day: "2026-12-21"),
        ])));
        Assert.Empty(Rows(Run([
            Stat(P(1), "Pig Beach", 5, 60, 10000), Stat(P(2), "Pig Beach", 5, 60, 10000), Stat(P(3), "Pig Beach", 5, 60, 10000),
        ])));
        var o = Run([
            Stat(P(1), "Pig Beach", 5, 60, 10000, day: "2026-12-20"), Stat(P(2), "Pig Beach", 5, 60, 10000, day: "2026-12-20"),
            Stat(P(3), "Pig Beach", 5, 60, 10000, day: "2026-12-21"),
        ]);
        var row = Row(o, "pig-beach", 5)!;
        Assert.Equal(3, (int)row["players"]!);
        Assert.Equal(2, (int)row["days"]!);
        Assert.True(o.Files.ContainsKey("maps/pig-beach.json"));
    }

    [Fact]
    public void Exp_per_hour_is_the_median_and_quartiles_of_each_players_own_rate()
    {
        var o = Run([
            // Player 1: 100k/h for half an hour and 300k/h for half an hour: 200k/h of their own.
            Stat(P(1), "Pig Beach", 5, 30, 50_000, day: "2026-12-20"), Stat(P(1), "Pig Beach", 5, 30, 150_000, day: "2026-12-21"),
            Stat(P(2), "Pig Beach", 5, 60, 120_000), Stat(P(3), "Pig Beach", 5, 60, 150_000), Stat(P(4), "Pig Beach", 5, 60, 180_000),
        ]);
        var exp = Row(o, "pig-beach", 5)!["expPerHour"]!;
        Assert.Equal(165_000, (double)exp["median"]!);
        Assert.Equal(143_000, (double)exp["low"]!); // 142,500 to 3 figures
        Assert.Equal(185_000, (double)exp["high"]!);
    }

    [Fact]
    public void Approximate_exp_counts_and_marks_the_row_when_it_is_most_of_the_hours()
    {
        // Levels 57+: the bar shows only a percentage, so all EXP there is approximate. It still gives EXP/h.
        var o = Run([
            Stat(P(1), "Pig Beach", 5, 60, 10000, day: "2026-12-20", approximate: true),
            Stat(P(2), "Pig Beach", 5, 60, 20000, approximate: true),
            Stat(P(3), "Pig Beach", 5, 60, 30000, day: "2026-12-21", kills: 100),
        ]);
        var row = Row(o, "pig-beach", 5)!;
        Assert.Equal(20000, (double)row["expPerHour"]!["median"]!);
        Assert.True((bool)row["expApproximate"]!); // 2 of 3 hours approximate
        var byLevel = File(o, "maps/pig-beach.json")["byLevel"]![0]!;
        Assert.True((bool)byLevel["expApproximate"]!);
        Assert.Equal(20000, (double)byLevel["expPerHour"]!["median"]!);
    }

    [Fact]
    public void Approximate_exp_on_half_the_hours_or_less_is_not_marked()
    {
        var o = Run([
            Stat(P(1), "Pig Beach", 5, 60, 10000, day: "2026-12-20", approximate: true),
            Stat(P(2), "Pig Beach", 5, 60, 20000),
            Stat(P(3), "Pig Beach", 5, 60, 30000, day: "2026-12-21"),
        ]);
        var row = Row(o, "pig-beach", 5)!;
        Assert.Equal(20000, (double)row["expPerHour"]!["median"]!);
        Assert.False((bool)row["expApproximate"]!);
    }

    [Fact]
    public void Map_pages_give_potion_cost_an_hour_per_level_band()
    {
        var o = Run([
            Stat(P(1), "Pig Beach", 5, 60, 10_000, day: "2026-12-20", potionCost: 1_000),
            Stat(P(2), "Pig Beach", 5, 30, 5_000, day: "2026-12-20", potionCost: 1_000), // 2,000 an hour
            Stat(P(3), "Pig Beach", 5, 60, 10_000, day: "2026-12-21", potionCost: 3_000),
        ]);
        var pots = File(o, "maps/pig-beach.json")["byLevel"]![0]!["potionCostPerHour"]!;
        Assert.Equal(2_000, (double)pots["median"]!);
        Assert.Equal(1_500, (double)pots["low"]!);
        Assert.Equal(2_500, (double)pots["high"]!);
    }

    [Fact]
    public void The_party_summary_compares_party_with_solo_per_band_weighted_by_party_hours()
    {
        ExportLine[] Cell(int first, int band, string party, long expPerHour, double minutes) =>
        [
            Stat(P(first), "Pig Beach", band, minutes, (long)(expPerHour * minutes / 60), day: "2026-12-20", party: party),
            Stat(P(first + 1), "Pig Beach", band, minutes, (long)(expPerHour * minutes / 60), day: "2026-12-20", party: party),
            Stat(P(first + 2), "Pig Beach", band, minutes, (long)(expPerHour * minutes / 60), day: "2026-12-21", party: party),
        ];
        var o = Run([
            .. Cell(1, 5, "solo", 100_000, 60), .. Cell(4, 5, "party", 150_000, 60), // 1.5×, 3 party hours
            .. Cell(7, 10, "solo", 200_000, 60), .. Cell(10, 10, "party", 200_000, 20), // 1.0×, 1 party hour
            .. Cell(13, 15, "party", 300_000, 60), // no solo to compare with: left out
        ]);
        var party = File(o, "maps/pig-beach.json")["party"]!;
        Assert.Equal(1.4, (double)party["ratio"]!, 3); // (3 × 1.5 + 1 × 1.0) / 4 = 1.375 → 1.4
        Assert.Equal(6, (int)party["players"]!);
        Assert.Equal(4, (double)party["hours"]!);
        Assert.Equal([5, 10], party["levelBands"]!.AsArray().Select(b => (int)b!));
    }

    [Fact]
    public void A_map_without_party_and_solo_in_one_band_has_no_party_summary()
    {
        var o = Run([
            Stat(P(1), "Pig Beach", 5, 60, 10_000, day: "2026-12-20"), Stat(P(2), "Pig Beach", 5, 60, 10_000, day: "2026-12-20"),
            Stat(P(3), "Pig Beach", 5, 60, 10_000, day: "2026-12-21"),
            Stat(P(4), "Pig Beach", 10, 60, 10_000, day: "2026-12-20", party: "party"),
            Stat(P(5), "Pig Beach", 10, 60, 10_000, day: "2026-12-20", party: "party"),
            Stat(P(6), "Pig Beach", 10, 60, 10_000, day: "2026-12-21", party: "party"),
        ]);
        var map = File(o, "maps/pig-beach.json").AsObject();
        Assert.True(map.ContainsKey("party"));
        Assert.Null(map["party"]);
    }

    [Fact]
    public void Meta_carries_the_exp_table_from_level_1()
    {
        var table = File(Run([Stat(P(1), "Pig Beach", 5, 60, 10_000)]), "meta.json")["expTable"]!.AsArray();
        Assert.Equal(ExpTable.MaxLevel - 1, table.Count);
        Assert.Equal(15, (long)table[0]!);
        Assert.Equal(ExpTable.ToNext(35), (long)table[34]!);
        Assert.Equal(ExpTable.ToReach(70) - ExpTable.ToReach(35), table.Skip(34).Take(35).Sum(n => (long)n!));
    }

    [Fact]
    public void Event_and_party_records_are_kept_out_of_solo_exp_per_hour()
    {
        var o = Run([
            Stat(P(1), "Pig Beach", 5, 60, 100_000, day: "2026-12-20"), Stat(P(2), "Pig Beach", 5, 60, 100_000),
            Stat(P(3), "Pig Beach", 5, 60, 100_000, day: "2026-12-21"),
            Stat(P(1), "Pig Beach", 5, 60, 900_000, mult: 2), // EXP event
            Stat(P(2), "Pig Beach", 5, 60, 600_000, party: "party"),
            Stat(P(3), "Pig Beach", 5, 60, 800_000, mult: null), // multiplier not known
        ]);
        var row = Row(o, "pig-beach", 5)!;
        Assert.Equal(100_000, (double)row["expPerHour"]!["median"]!);
        Assert.Equal(3, (double)row["hours"]!);
        Assert.Null(Row(o, "pig-beach", 5, party: "party")); // one player only
        Assert.Empty(o.Held);
    }

    [Fact]
    public void Rows_exist_per_group_and_job_and_unknown_jobs_count_only_under_all()
    {
        var lines = new List<ExportLine>();
        for (var i = 0; i < 3; i++)
            lines.Add(Stat(P(i), "Pig Beach", 5, 60, 20_000, day: $"2026-12-2{i}", job: "spearman"));
        lines.Add(Stat(P(9), "Pig Beach", 5, 60, 20_000, job: null));
        var o = Run(lines);
        Assert.Equal(4, (int)Row(o, "pig-beach", 5)!["players"]!);
        Assert.Equal(3, (int)Row(o, "pig-beach", 5, "warriors")!["players"]!);
        Assert.Equal(3, (int)Row(o, "pig-beach", 5, "spearman")!["players"]!);
        var meta = File(o, "meta.json");
        Assert.Equal("spearman", (string)meta["jobs"]![0]!["key"]!);
        Assert.Equal("warriors", (string)meta["groups"]![0]!["key"]!);
    }

    [Fact]
    public void One_install_counts_for_at_most_a_quarter_of_a_cells_hours()
    {
        var game = _fixture.Game();
        var a = new Aggregator(game);
        var records = new List<Aggregator.M>();
        for (var i = 0; i < 10; i++)
            records.Add(new Aggregator.M("a", null, new MapStatRecord { Id = $"a{i}", Day = $"2026-12-1{i}", PlayMinutes = 60 }));
        foreach (var p in new[] { "b", "c", "d" })
            records.Add(new Aggregator.M(p, null, new MapStatRecord { Id = p, Day = "2026-12-20", PlayMinutes = 60 }));
        var w = a.HourWeights(records);
        // 13 hours in all: 3.25 count from "a", oldest first, the fourth in part.
        Assert.Equal([1, 1, 1, 0.25, 0, 0, 0, 0, 0, 0], records.Take(10).Select(r => w[r]).ToArray());
        Assert.All(records.Skip(10), r => Assert.Equal(1, w[r]));
    }

    [Fact]
    public void With_fewer_than_four_players_none_is_cut_below_an_equal_share()
    {
        var a = new Aggregator(_fixture.Game());
        var records = new[] { "a", "b", "c" }.Select(p => new Aggregator.M(p, null, new MapStatRecord { Id = p, Day = "2026-12-20", PlayMinutes = 60 })).ToList();
        Assert.All(a.HourWeights(records).Values, w => Assert.Equal(1, w));
    }

    [Fact]
    public void One_install_counts_for_at_most_a_quarter_of_a_monsters_kills()
    {
        var a = new Aggregator(_fixture.Game());
        var list = new List<Aggregator.S>();
        for (var i = 0; i < 10; i++)
            list.Add(new Aggregator.S("a", null, new StretchRecord { Id = $"a-{i}", Day = "2026-12-20", Kills = new() { ["Pig"] = 10 } }));
        list.Add(new Aggregator.S("b", null, new StretchRecord { Id = "b-0", Day = "2026-12-20", Kills = new() { ["Pig"] = 10 } }));
        list.Add(new Aggregator.S("c", null, new StretchRecord { Id = "c-0", Day = "2026-12-20", Kills = new() { ["Pig"] = 10 } }));
        list.Add(new Aggregator.S("d", null, new StretchRecord { Id = "d-0", Day = "2026-12-20", Kills = new() { ["Pig"] = 10 } }));
        var kept = a.Cap(list);
        Assert.Equal(3, kept.Count(s => s.Install == "a")); // 30 of 130 kills
        Assert.Equal(3, kept.Count(s => s.Install != "a"));
    }

    [Fact]
    public void A_player_far_above_the_others_exp_per_hour_is_held_and_left_out()
    {
        var lines = new List<ExportLine>();
        for (var i = 0; i < 5; i++) lines.Add(Stat(P(i), "Pig Beach", 5, 60, 100_000 + i * 5_000, day: $"2026-12-2{i}"));
        lines.Add(Stat(P(9), "Pig Beach", 5, 60, 400_000));
        var o = Run(lines);
        var held = Assert.Single(o.Held);
        Assert.Equal(P(9), held.Install);
        Assert.Contains("EXP/h", held.Reasons[0]);
        Assert.Equal(5, (int)Row(o, "pig-beach", 5)!["players"]!);
    }

    [Fact]
    public void Installs_with_one_upload_day_or_not_ok_are_left_out()
    {
        var o = Run([
            Stat(P(1), "Pig Beach", 5, 60, 10000, day: "2026-12-20"), Stat(P(2), "Pig Beach", 5, 60, 10000),
            Stat(P(3), "Pig Beach", 5, 60, 10000, day: "2026-12-21", installDays: 1),
            Stat(P(4), "Pig Beach", 5, 60, 10000, day: "2026-12-21", status: "banned"),
        ]);
        Assert.Empty(Rows(o));
    }

    [Fact]
    public void Unknown_names_leave_the_record_out_and_are_counted()
    {
        var lines = new List<ExportLine>();
        for (var i = 0; i < 4; i++)
        {
            lines.Add(Stretch(P(i), "Pig Beach", new() { ["Pig"] = 100 }, [new("Pig's Head", 40, 40)], day: $"2026-12-2{i}"));
            lines.Add(Stat(P(i), "Pig Beach", 5, 60, 10000, day: $"2026-12-2{i}"));
        }
        lines.Add(Stretch(P(1), "Pig Beach", new() { ["Pgi"] = 100 }, [new("Pig's Head", 90, 90)]));
        lines.Add(Stretch(P(2), "Pig Beach", new() { ["Pig"] = 100 }, [new("Pig's Hed", 90, 90)]));
        lines.Add(Stretch(P(3), "Pig Bech", new() { ["Pig"] = 100 }, [new("Pig's Head", 90, 90)]));
        var o = Run(lines);
        var report = JsonSerializer.SerializeToNode(o.Report, Json.Options)!;
        var unknown = report["unknownNames"]!.AsArray().Select(u => $"{u!["kind"]}:{u["name"]}").ToList();
        Assert.Equal(["item:Pig's Hed", "map:Pig Bech", "monster:Pgi"], unknown.Order());
        // The rate is the honest 0.4, the misread records left out.
        var rates = File(o, "drop-rates.json")["monsters"]!["Pig"]!;
        Assert.Equal(400, (long)rates["kills"]!);
        Assert.Equal(0.4, (double)rates["drops"]![0]![1]!);
        // Added for the app: how many players, and whether only full-loot play was used (CONTRACT §4.8).
        Assert.Equal((int)File(o, "monsters/pig.json")["players"]!, (int)rates["players"]!);
        Assert.Equal((bool)File(o, "monsters/pig.json")["fullLoot"]!, (bool)rates["fullLoot"]!);
        Assert.False(o.Files.ContainsKey("monsters/pgi.json"));
    }

    [Fact]
    public void Monster_pages_give_one_in_n_with_its_range_and_drops_need_enough_players()
    {
        var lines = new List<ExportLine>();
        for (var i = 0; i < 4; i++)
        {
            var drops = new List<DropEntry> { new("Pig's Head", 25, 25) };
            if (i == 0) drops.Add(new DropEntry("Leather Cap", 2, 2)); // one player only: not shown
            lines.Add(Stretch(P(i), "Pig Beach", new() { ["Pig"] = 100 }, drops, day: $"2026-12-2{i}", mesoDrops: 60, mesos: 600));
            lines.Add(Stat(P(i), "Pig Beach", 5, 60, 10000, day: $"2026-12-2{i}", kills: 400, mesos: 2400));
        }
        var o = Run(lines);
        var pig = File(o, "monsters/pig.json");
        Assert.Equal(400, (long)pig["kills"]!);
        Assert.True((bool)pig["fullLoot"]!);
        var head = Assert.Single(pig["drops"]!.AsArray())!;
        Assert.Equal("pig-s-head", (string)head["item"]!);
        Assert.Equal(4, (double)head["oneIn"]!);
        Assert.True((double)head["low"]! < 4 && (double)head["high"]! > 4);
        Assert.Equal(5, (long)head["npcPrice"]!);
        Assert.Equal(1.7, (double)pig["mesos"]!["oneIn"]!);
        Assert.Equal(10, (double)pig["mesos"]!["average"]!);
        Assert.Equal(6, (double)pig["mesos"]!["perKill"]!);
        Assert.Equal(7, (double)pig["valuePerKill"]!); // 6 mesos + 0.25 × 5
        Assert.Equal(1.0, (double)pig["maps"]![0]!["killShare"]!);
        Assert.True(o.Files.ContainsKey("items/pig-s-head.json"));
        Assert.False(o.Files.ContainsKey("items/leather-cap.json"));
        var from = Assert.Single(File(o, "items/pig-s-head.json")["monsters"]!.AsArray())!;
        Assert.Equal("pig", (string)from["monster"]!);
        Assert.Equal(5, (int)from["id"]!); // the maplestory.io mob id, as on the monster page
        var map = File(o, "maps/pig-beach.json");
        Assert.Equal(100, (double)map["drops"]![0]!["perHour"]!); // 0.25 a kill × 400 kills an hour
        Assert.Equal([102], map["ids"]!.AsArray().Select(x => (int)x!).ToArray());
    }

    [Fact]
    public void Without_enough_full_loot_rates_come_from_all_solo_stretches_marked_as_such()
    {
        var lines = new List<ExportLine>();
        for (var i = 0; i < 4; i++)
            lines.Add(Stretch(P(i), "Pig Beach", new() { ["Pig"] = 100 }, [new("Pig's Head", 20, 20)], day: $"2026-12-2{i}", fullLoot: i == 0));
        Assert.False((bool)File(Run(lines), "monsters/pig.json")["fullLoot"]!);
    }

    [Fact]
    public void Files_are_compact_and_start_with_when_and_which_build()
    {
        var lines = new List<ExportLine>();
        for (var i = 0; i < 4; i++)
        {
            lines.Add(Stretch(P(i), "Pig Beach", new() { ["Pig"] = 100 }, [new("Pig's Head", 25, 25)], day: $"2026-12-2{i}"));
            lines.Add(Stat(P(i), "Pig Beach", 5, 60, 10000, day: $"2026-12-2{i}"));
        }
        var o = Run(lines);
        foreach (var path in new[] { "meta.json", "training.json", "maps/pig-beach.json", "monsters.json", "monsters/pig.json", "items.json",
                     "items/pig-s-head.json", "drop-rates.json" })
        {
            var text = JsonSerializer.Serialize(o.Files[path], Json.Options);
            Assert.StartsWith("""{"generatedAt":"2026-12-30T04:00:00Z","gameData":"1.0",""", text);
            Assert.DoesNotContain("\n", text);
        }
    }
}
