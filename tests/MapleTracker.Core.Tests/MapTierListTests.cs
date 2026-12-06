using MapleTracker.Core.Tracking;
using static MapleTracker.Core.Tests.Snapshots;

namespace MapleTracker.Core.Tests;

public class MapTierListTests
{
    private static readonly DateTimeOffset Now = T0;

    private static SessionMapRecord Line(string map, double minutes, long exp, int? level = 50, long mesos = 0, long kills = 0,
        long npc = 0, long? fm = null, long potions = 0, bool approximate = false) =>
        new()
        {
            Map = map, PlayMinutes = minutes, ExpGained = exp, Level = level, MesosPickedUp = mesos, Kills = kills,
            ItemsNpcValue = npc, ItemsFmValue = fm, PotionCost = potions, Approximate = approximate,
        };

    private static SessionRecord Session(double daysAgo, params SessionMapRecord[] lines) => new()
    {
        Started = Now.AddDays(-daysAgo),
        Ended = Now.AddDays(-daysAgo).AddHours(1),
        PlayMinutes = lines.Sum(l => l.PlayMinutes),
        ByMap = lines.ToList(),
    };

    [Fact]
    public void Rate_is_total_gained_over_total_time_not_an_average_of_sessions()
    {
        var history = new[]
        {
            Session(1, Line("Ant Tunnel I", 120, 1_200_000)), // 600k/h for 2 hours
            Session(2, Line("Ant Tunnel I", 6, 120_000)),     // 1.2M/h for 6 minutes
        };
        var row = MapTierList.Build(history, null, new MapTierQuery(), Now).Ranked.Single();
        Assert.Equal(1_320_000 / (126 / 60.0), row.Rate, 1);
        Assert.Equal(TimeSpan.FromMinutes(126), row.PlayTime);
    }

    [Fact]
    public void Tiers_are_relative_to_the_best_map_and_short_visits_wait_for_more_data()
    {
        var history = new[]
        {
            Session(1, Line("Best", 60, 1_000_000), Line("Good", 60, 920_000), Line("Okay", 60, 750_000),
                Line("Meh", 60, 520_000), Line("Poor", 60, 310_000), Line("Bad", 60, 100_000), Line("Visit", 9, 900_000)),
        };
        var result = MapTierList.Build(history, null, new MapTierQuery(), Now);
        Assert.Equal(["Best", "Good", "Okay", "Meh", "Poor", "Bad"], result.Ranked.Select(r => r.Map));
        Assert.Equal([Tier.S, Tier.S, Tier.A, Tier.B, Tier.C, Tier.D], result.Ranked.Select(r => r.Tier));
        Assert.Equal("Visit", result.NotEnoughData.Single().Map);
    }

    [Fact]
    public void The_level_filter_leaves_out_other_levels_and_data_without_a_level()
    {
        var history = new[]
        {
            Session(1, Line("Ant Tunnel I", 60, 500_000, level: 52), Line("Ant Tunnel II", 60, 900_000, level: 60)),
            Session(2, Line("Ant Tunnel I", 30, 400_000, level: null, approximate: true)),
        };
        var levels = MapTierList.DefaultLevels(57);
        Assert.Equal((52, 57), levels);
        var filtered = MapTierList.Build(history, null, new MapTierQuery(LevelFrom: 52, LevelTo: 57), Now);
        Assert.Equal("Ant Tunnel I", filtered.Ranked.Single().Map);
        Assert.Equal(500_000, filtered.Ranked.Single().Rate, 1);
        Assert.False(filtered.Ranked.Single().Approximate);
        Assert.Equal(TimeSpan.FromMinutes(30), filtered.LeftOutNoLevel);

        var all = MapTierList.Build(history, null, new MapTierQuery(), Now);
        Assert.Equal(2, all.Ranked.Count);
        Assert.True(all.Ranked.Single(r => r.Map == "Ant Tunnel I").Approximate);
        Assert.Equal(TimeSpan.Zero, all.LeftOutNoLevel);
        Assert.Null(MapTierList.DefaultLevels(null));
        Assert.Equal((1, 3), MapTierList.DefaultLevels(3));
    }

    [Fact]
    public void Date_range_and_the_current_session()
    {
        var history = new[] { Session(40, Line("Old Map", 60, 100)), Session(3, Line("Ant Tunnel I", 60, 100)) };
        var current = Session(0, Line("Ant Tunnel I", 30, 100), Line("New Map", 30, 100));
        var result = MapTierList.Build(history, current, new MapTierQuery(Days: 30), Now);
        Assert.DoesNotContain(result.Ranked, r => r.Map == "Old Map");
        Assert.True(result.Ranked.Single(r => r.Map == "New Map").IncludesCurrent);
        Assert.Equal(TimeSpan.FromMinutes(90), result.Ranked.Single(r => r.Map == "Ant Tunnel I").PlayTime);
    }

    [Fact]
    public void Mesos_with_items_and_potions()
    {
        var history = new[] { Session(1, Line("Ant Tunnel I", 60, 0, mesos: 100_000, npc: 40_000, fm: 30_000, potions: 10_000, kills: 300)) };
        double Rate(MapTierQuery q) => MapTierList.Build(history, null, q, Now).Ranked.Single().Rate;
        Assert.Equal(100_000, Rate(new MapTierQuery(Mesos: true)));
        Assert.Equal(130_000, Rate(new MapTierQuery(Mesos: true, MesosWithItems: true)));
        Assert.Equal(300, MapTierList.Build(history, null, new MapTierQuery(), Now).Ranked.Single().KillsPerHour);
    }

    [Fact]
    public void Readings_of_one_map_name_are_one_map_and_unknown_is_left_out()
    {
        var history = new[] { Session(1, Line("Hunting Ground I", 30, 100), Line("Hunting Groundl", 30, 100), Line(KillTracker.UnknownMap, 30, 100)) };
        var row = MapTierList.Build(history, null, new MapTierQuery(), Now).Ranked.Single();
        Assert.Equal("Hunting Ground I", row.Map);
        Assert.Equal(TimeSpan.FromHours(1), row.PlayTime);
    }

    [Fact]
    public void Level_share_ranks_maps_played_at_different_levels_fairly()
    {
        // Level 30 needs 95,700 EXP and level 60 needs 1,209,994 (ExpTable): 200k/h at 60 is a smaller share of a level
        // than 50k/h at 30.
        var history = new[]
        {
            Session(1, Line("Low Map", 60, 50_000, level: 30, mesos: 25_000)),
            Session(1, Line("High Map", 60, 200_000, level: 60, mesos: 40_000)),
            Session(1, Line("No Level", 60, 300_000, level: null)),
        };
        var byExp = MapTierList.Build(history, null, new MapTierQuery(), Now);
        Assert.Equal(["No Level", "High Map", "Low Map"], byExp.Ranked.Select(r => r.Map));

        var byShare = MapTierList.Build(history, null, new MapTierQuery(LevelShare: true), Now);
        Assert.Equal(["Low Map", "High Map"], byShare.Ranked.Select(r => r.Map));
        Assert.Equal(50_000 * 100.0 / 95_700, byShare.Ranked[0].Rate, 3);
        Assert.Equal(byShare.Ranked[0].Rate, byShare.Ranked[0].LevelPercentPerHour!.Value, 6);
        Assert.Equal("No Level", byShare.NoLevelShare.Single().Map);
        Assert.Equal(50_000, byShare.Ranked[0].ExpPerHour, 1);
        Assert.Equal(25_000, byShare.Ranked[0].MesosPerHour, 1);
        Assert.Equal(0.5, byShare.Ranked[0].MesosPerExp!.Value, 6);
        Assert.Equal(30, byShare.Ranked[0].LevelLow);
    }

    [Fact]
    public void Level_share_uses_the_saved_requirement_and_weighs_each_line_by_its_own_level()
    {
        // 30 min at a 100k level gaining 50k (50%) and 30 min at a 200k level gaining 50k (25%): 75% in 1 hour.
        var lines = new[]
        {
            Line("Map", 30, 50_000, level: 40) with { ExpRequirement = 100_000 },
            Line("Map", 30, 50_000, level: 41) with { ExpRequirement = 200_000 },
        };
        Assert.Equal(75, MapTierList.LevelPercentPerHour(lines)!.Value, 6);
        var row = MapTierList.Build([Session(1, lines)], null, new MapTierQuery(LevelShare: true), Now).Ranked.Single();
        Assert.Equal((40, 41), (row.LevelLow, row.LevelHigh));
        Assert.Null(MapTierList.LevelPercentPerHour([Line("Map", 30, 50_000, level: null)]));
    }
}
