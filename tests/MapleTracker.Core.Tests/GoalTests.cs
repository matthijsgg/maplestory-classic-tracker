using MapleTracker.Core.Tracking;
using static MapleTracker.Core.Tests.Snapshots;

namespace MapleTracker.Core.Tests;

public class GoalTests
{
    private static readonly DateTimeOffset SessionA = T0, SessionB = T0.AddHours(3);

    private static GoalContext Context(DateTimeOffset session, int? level = null, double expRate = 0, bool potions = true) =>
        new(session, level, expRate, potions);

    // Each drop's Value is what profit counts it for (NPC or FM by its category; the session works that out).
    private static readonly DropLine[] Drops =
    [
        new("Red Snail Shell", 10, NpcValue: 1_000, FreeMarketValue: 3_000, Value: 1_000),
        new("Leather", 5, NpcValue: 2_000, FreeMarketValue: null, Value: 2_000),
        new("Quest Thing", 3, NpcValue: 900, FreeMarketValue: null, Value: 900),
        new("Odd Hat", 1, NpcValue: null, FreeMarketValue: 50_000, Value: 50_000),
        new("Unknown Ore", 2, NpcValue: null, FreeMarketValue: null),
    ];

    private static SessionSnapshot Loot(long mesos = 10_000, long potions = 500, long? net = null, TimeSpan? play = null, bool idle = false) =>
        Make(mesos: mesos, drops: Drops, potionCost: potions, netMesos: net, play: play ?? TimeSpan.FromHours(1), idle: idle);

    [Fact]
    public void Worth_counts_each_drop_at_its_value()
    {
        var book = new GoalBook();
        var worth = book.Worth(new Goal { Kind = GoalKind.MesoWorth }, Loot());
        // mesos 10,000 − potions 500, plus each drop's value:
        Assert.Equal(9_500 + 1_000 + 2_000 + 900 + 50_000, worth.Worth);
        Assert.Equal(1, worth.Unpriced);
    }

    [Fact]
    public void Excluded_items_and_the_inventory_option()
    {
        var book = new GoalBook();
        book.SetExcluded("quest thing", true);
        Assert.True(book.IsExcluded("Quest Thing"));
        var goal = new Goal { Kind = GoalKind.MesoWorth };
        Assert.Equal(9_500 + 1_000 + 2_000 + 50_000, book.Worth(goal, Loot()).Worth);

        goal.UseInventoryMesos = true;
        Assert.Equal(9_500 + 1_000 + 2_000 + 50_000, book.Worth(goal, Loot()).Worth); // inventory not read yet: picked up
        Assert.Equal(-2_000 - 500 + 1_000 + 2_000 + 50_000, book.Worth(goal, Loot(net: -2_000)).Worth);

        book.SetExcluded("Quest Thing", false);
        Assert.Empty(book.ExcludedItems);
    }

    [Fact]
    public void Unpriced_items_and_untracked_potions_are_noted()
    {
        var book = new GoalBook();
        book.Add(new Goal { Kind = GoalKind.MesoWorth, Target = 1_000_000 }, Make(), Context(SessionA));
        var p = book.Update(Loot(), Context(SessionA, potions: false)).Single();
        Assert.Contains("1 item unpriced", p.Notes);
        Assert.Contains("potion use not tracked yet", p.Notes);
    }

    [Fact]
    public void Progress_adds_up_over_sessions_and_restarts()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mt-goals-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "goals.json");
        try
        {
            var book = new GoalBook();
            // Set mid-session: what the session already had doesn't count.
            var goal = book.Add(new Goal { Kind = GoalKind.GainExp, Target = 1_000 }, Make(exp: 300), Context(SessionA));
            var only = book.Add(new Goal { Kind = GoalKind.GainExp, Target = 1_000, OnlyThisSession = true }, Make(exp: 300), Context(SessionA));
            Assert.Equal(200, book.Update(Make(exp: 500), Context(SessionA))[0].Current);
            book.Save(path);

            // MapleTracker restarted (or crashed after the save): a new session.
            var loaded = GoalBook.Load(path);
            var progress = loaded.Update(Make(exp: 100), Context(SessionB));
            Assert.Equal(300, progress[0].Current);
            Assert.Equal(100, progress[1].Current); // this-session-only starts again
            Assert.Equal(goal.Id, progress[0].Goal.Id);
            Assert.Equal(only.Id, progress[1].Goal.Id);

            var done = loaded.Update(Make(exp: 800, at: T0.AddHours(4)), Context(SessionB));
            Assert.True(done[0].JustDone);
            Assert.Equal(T0.AddHours(4), loaded.Goals[0].Done);
            Assert.False(loaded.Update(Make(exp: 900), Context(SessionB))[0].JustDone); // flashes once

            // The next start drops the reached goal and keeps the open one.
            loaded.Save(path);
            var restarted = GoalBook.Load(path);
            Assert.Equal(1, restarted.RemoveDone());
            Assert.Equal(only.Id, Assert.Single(restarted.Goals).Id);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Eta_at_the_current_rate_and_none_while_idle()
    {
        var book = new GoalBook();
        book.Add(new Goal { Kind = GoalKind.GainExp, Target = 10_000 }, Make(), Context(SessionA));
        var p = book.Update(Make(exp: 2_000), Context(SessionA, expRate: 4_000)).Single();
        Assert.Equal(TimeSpan.FromHours(2), p.Eta);
        Assert.Equal(0.2, p.Fraction, 6);
        Assert.Null(book.Update(Make(exp: 2_000, idle: true), Context(SessionA, expRate: 4_000)).Single().Eta);

        var worth = new GoalBook();
        worth.Add(new Goal { Kind = GoalKind.MesoWorth, Target = 100_000 }, Make(), Context(SessionA));
        // 20,000 worth in 1 hour played: 4 hours to go.
        var w = worth.Update(Make(mesos: 20_000, play: TimeSpan.FromHours(1)), Context(SessionA)).Single();
        Assert.Equal(TimeSpan.FromHours(4), w.Eta);
        Assert.Null(worth.Update(Make(mesos: 20_000, play: TimeSpan.FromHours(1), idle: true), Context(SessionA)).Single().Eta);
    }

    [Fact]
    public void Level_goals()
    {
        var book = new GoalBook();
        var finish = book.Add(new Goal { Kind = GoalKind.ReachPercent, Target = 100 }, Make(percent: 40m), Context(SessionA, level: 30));
        var half = book.Add(new Goal { Kind = GoalKind.ReachPercent, Target = 50 }, Make(percent: 40m), Context(SessionA, level: 30));
        var reach = book.Add(new Goal { Kind = GoalKind.ReachLevel, Target = 32 }, Make(percent: 40m), Context(SessionA, level: 30));

        var p = book.Update(Make(percent: 45m, currentExp: 4_500, toLevel: 5_500), Context(SessionA, level: 30, expRate: 1_000));
        Assert.Equal(45, p[0].Current);
        Assert.Equal(TimeSpan.FromHours(5.5), p[0].Eta);
        Assert.Equal(TimeSpan.FromHours(0.5), p[1].Eta); // 500 EXP to 50%
        // Two levels out: the rest of level 30 (status bar) plus all of level 31 (EXP table, 108,480).
        Assert.Empty(p[2].Notes);
        Assert.Equal(TimeSpan.FromHours((5_500 + 108_480) / 1_000.0), p[2].Eta);
        // Weighed by EXP: from 40% of level 30 (95,700 EXP) to level 32, 5% of level 30 is a small step.
        Assert.Equal(0.05 * 95_700 / (0.6 * 95_700 + 108_480), p[2].Fraction, 6);

        p = book.Update(Make(percent: 55m), Context(SessionA, level: 30));
        Assert.True(p[1].JustDone);

        p = book.Update(Make(percent: 2m, currentExp: 100, toLevel: 9_900, levelUps: 1), Context(SessionA, level: 31, expRate: 9_900));
        Assert.True(p[0].JustDone); // the level is finished
        Assert.Equal(TimeSpan.FromHours(1), p[2].Eta); // one level to go: the EXP still needed is known

        p = book.Update(Make(percent: 0.5m, levelUps: 2), Context(SessionA, level: 32));
        Assert.True(p[2].JustDone);
        Assert.All(new[] { finish, half, reach }, g => Assert.NotNull(g.Done));

        var noLevel = new GoalBook();
        noLevel.Add(new Goal { Kind = GoalKind.ReachLevel, Target = 40 }, Make(), Context(SessionA));
        Assert.Contains("set your level (Settings → Display) to follow this goal", noLevel.Update(Make(), Context(SessionA)).Single().Notes);
    }

    [Fact]
    public void Level_goals_weigh_levels_by_their_EXP()
    {
        var book = new GoalBook();
        book.Add(new Goal { Kind = GoalKind.ReachLevel, Target = 92 }, Make(percent: 0m), Context(SessionA, level: 90));
        // Level 90 takes 11,938,059 EXP and level 91 25,069,923: finishing 90 is about a third of the way, not half.
        var p = book.Update(Make(percent: 100m), Context(SessionA, level: 90)).Single();
        Assert.Equal(11_938_059.0 / (11_938_059 + 25_069_923), p.Fraction, 6);
        p = book.Update(Make(percent: 50m), Context(SessionA, level: 91, expRate: 1_000_000)).Single();
        Assert.Equal((11_938_059 + 25_069_923 / 2.0) / (11_938_059 + 25_069_923), p.Fraction, 6);
        Assert.Equal(TimeSpan.FromHours(25_069_923 / 2.0 / 1_000_000), p.Eta); // no status bar EXP: from the table

        // Past the table every level counts the same, and there is no ETA several levels out.
        var high = new GoalBook();
        high.Add(new Goal { Kind = GoalKind.ReachLevel, Target = 120 }, Make(percent: 0m), Context(SessionA, level: 110));
        var h = high.Update(Make(percent: 0m), Context(SessionA, level: 115, expRate: 1_000_000)).Single();
        Assert.Equal(0.5, h.Fraction, 6);
        Assert.Null(h.Eta);
        Assert.Contains("5 levels to go", h.Notes);
    }

    [Fact]
    public void Exp_table()
    {
        Assert.Equal(15, ExpTable.ToNext(1));
        Assert.Equal(372, ExpTable.ToNext(6));
        Assert.Equal(9_482_161_548, ExpTable.ToNext(99));
        Assert.Null(ExpTable.ToNext(100));
        Assert.Equal(0, ExpTable.ToReach(1));
        Assert.Equal(644_337, ExpTable.ToReach(31)); // cumulative through level 30
        Assert.Equal(18_194_778_397, ExpTable.ToReach(100));
        Assert.Null(ExpTable.ToReach(101));
        Assert.Equal(548_637 + 95_700 / 2.0, ExpTable.At(30, 50));
        // Every level needs more than the one before, and the level check's growth limit holds.
        for (var l = 2; l < ExpTable.MaxLevel; l++)
        {
            Assert.True(ExpTable.ToNext(l) > ExpTable.ToNext(l - 1));
            Assert.True(ExpTable.ToNext(l) <= ExpTable.ToNext(l - 1) * CharacterLevel.MaxGrowthPerLevel);
        }
    }

    [Theory]
    [InlineData("5M", 5_000_000)]
    [InlineData("2.5m", 2_500_000)]
    [InlineData("200k", 200_000)]
    [InlineData("1,000,000", 1_000_000)]
    [InlineData(" 1 200 ", 1_200)]
    [InlineData("1.2B", 1_200_000_000)]
    public void Amounts_as_players_write_them(string text, double expected)
    {
        Assert.True(Parsing.AmountText.TryParse(text, out var amount));
        Assert.Equal(expected, amount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("M")]
    [InlineData("-5")]
    [InlineData("0")]
    [InlineData("five")]
    public void Not_amounts(string text) => Assert.False(Parsing.AmountText.TryParse(text, out _));
}
