using MapleTracker.Core.Party;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;
using Xunit.Abstractions;

namespace MapleTracker.Core.Tests;

/// <summary>The party maths from known levels (docs/PARTY-STATS-PLAN.md, P1).</summary>
public class PartyShareTests(ITestOutputHelper output)
{
    private static readonly double[] AllExps = [10, 19, 41, 100, 200, 400];

    private static List<SimKill> Simulate(int seed, int kills, int you, int[] others, double[] exps, int[]? afk = null, double oneShots = 0.2)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 13, 0, 0, TimeSpan.Zero));
        var mobs = exps.Select(e => new MobInfo($"Mob {e}", (long)e)).ToList();
        var sim = new PartySimulator(time, new KillTracker(time), mobs, seed, "Map")
        {
            MyLevel = you, OtherLevels = others, PartnerKills = true, OneShots = oneShots, AfkOthers = afk ?? [],
        };
        sim.Run(PartyPhase.Shared, kills, BonusLines.Read);
        return sim.Kills;
    }

    private static List<PartyKill> Read(IEnumerable<SimKill> kills) =>
        kills.Select(k => new PartyKill(k.Share, k.Bonus, [k.Mob.Exp])).ToList();

    private static double TrueDamage(IReadOnlyCollection<SimKill> kills) =>
        kills.Sum(k => k.Damage * k.Mob.Exp) / kills.Sum(k => k.Mob.Exp);

    [Theory] // The plan's precision table, r = 0.45.
    [InlineData(10, 4, 6, 0.25)]
    [InlineData(41, 15, 23, 0.061)]
    [InlineData(100, 36, 56, 0.025)]
    [InlineData(200, 72, 112, 0.0125)]
    public void Band_and_damage_of_one_kill(double exp, long low, long high, double margin)
    {
        Assert.Equal((low, high), PartyShare.Band(exp, 0.45));
        Assert.Equal(margin, PartyShare.Damage((low + high) / 2, exp, 0.45)!.Value.Margin, 3);
        Assert.Null(PartyShare.Damage(low - 1, exp, 0.45));
        Assert.Null(PartyShare.Damage(high + 1, exp, 0.45));
        Assert.Equal(0, PartyShare.Damage(low, exp, 0.45)!.Value.Low);
        Assert.Equal(1, PartyShare.Damage(high, exp, 0.45)!.Value.High);
    }

    [Fact]
    public void Damage_range_always_holds_the_truth()
    {
        var rng = new Random(1);
        for (var i = 0; i < 100_000; i++)
        {
            var exp = rng.Next(1, 400) * (rng.Next(2) == 0 ? 1 : 1.5);
            var r = PartyShare.R(rng.Next(1, 100), Enumerable.Range(0, rng.Next(1, 6)).Select(_ => rng.Next(1, 100)));
            var d = rng.Next(4) switch { 0 => 0, 1 => 1, _ => rng.NextDouble() };
            var share = Math.Max(1, PartyNaming.RoundHalfUp(exp * (0.8 * r + 0.2 * d)));
            Assert.True(PartyShare.Damage(share, exp, r)?.Contains(d), $"E {exp}, r {r}, d {d}, share {share}");
        }
    }

    [Fact]
    public void A_share_of_1_can_have_been_rounded_up_from_less()
    {
        // 2 EXP, r = 0.1: 0.16 to 0.56, always given as 1.
        Assert.Equal((1, 1), PartyShare.Band(2, 0.1));
        Assert.Equal(new ValueRange(0, 1), PartyShare.Damage(1, 2, 0.1));
    }

    [Fact]
    public void Alone_the_share_is_the_mobs_exp()
    {
        Assert.Equal(1, PartyShare.R(40, []));
        Assert.Equal((41, 41), PartyShare.Band(41, 1));
        Assert.Equal(new ValueRange(1, 1), PartyShare.Damage(41, 41, 1));
        Assert.Null(PartyShare.Damage(40, 41, 1));
    }

    [Fact] // The plan's example: you 40, others 38, 43 and 47.
    public void Every_eligible_set_has_its_own_floor_with_200_exp_but_not_with_10()
    {
        int[] lit = [38, 43, 47];
        long[] Floors(double exp) => new int[][] { [38], [43], [47], [38, 43], [38, 47], [43, 47], lit }
            .Select(s => PartyShare.Band(exp, PartyShare.R(40, s)).Low).ToArray();
        Assert.Equal([82, 77, 74, 53, 51, 49, 38], Floors(200));
        Assert.Equal([4, 4, 4, 3, 3, 2, 2], Floors(10));
    }

    [Fact]
    public void One_low_amount_leaves_several_eligible_sets_and_a_pile_singles_one_out()
    {
        int[] lit = [38, 43, 47];
        // Lowest 53: the floor of {38, 43}, but also within the bands of the sets with lower floors.
        List<PartyKill> spread = [.. new long[] { 53, 60, 71, 77 }.Select(a => new PartyKill(a, 5, [200]))];
        var sets = PartyShare.Eligible(spread, 40, lit);
        Assert.Equal(4, sets.Count);
        Assert.All(sets, s => Assert.Equal(FloorSign.None, s.Floor));

        var piled = spread.Concat(Enumerable.Repeat(new PartyKill(53, 5, [200]), 8)).ToList();
        sets = PartyShare.Eligible(piled, 40, lit);
        Assert.Equal(4, sets.Count); // still possible, all four
        Assert.Equal([0, 1], sets[0].Members);
        Assert.Equal(FloorSign.Seen, sets[0].Floor);
        Assert.All(sets.Skip(1), s => Assert.Equal(FloorSign.Elsewhere, s.Floor));
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(10, false)]
    public void Eligible_always_holds_the_true_set(double exp, bool told)
    {
        int[] lit = [38, 43, 47];
        var single = 0;
        for (var seed = 1; seed <= 100; seed++)
        {
            var afk = (seed % 4) switch { 0 => Array.Empty<int>(), 1 => [0], 2 => [1, 2], _ => [2] };
            var sets = PartyShare.Eligible(Read(Simulate(seed, 80, 40, lit, [exp], afk)), 40, lit);
            var truth = Enumerable.Range(0, 3).Except(afk).ToList();
            var found = Assert.Single(sets, s => s.Members.SequenceEqual(truth));
            Assert.NotEqual(FloorSign.Elsewhere, found.Floor);
            if (sets.Count(s => s.Floor != FloorSign.Elsewhere) == 1) single++;
        }
        output.WriteLine($"{exp} EXP: one set left in {single} of 100");
        if (told) Assert.True(single >= 95, $"{single}");
        else Assert.True(single <= 5, $"{single}");
    }

    [Fact]
    public void Nobody_eligible_is_a_set_too_unless_there_is_a_bonus()
    {
        Assert.Empty(Assert.Single(PartyShare.Eligible([new PartyKill(200, 0, [200])], 40, [38])).Members);
        Assert.Empty(PartyShare.Eligible([new PartyKill(200, 20, [200])], 40, [38]));
    }

    public static TheoryData<string, int, int[], double[], int[]> Stretches
    {
        get
        {
            var data = new TheoryData<string, int, int[], double[], int[]>();
            int[] levels = [33, 38, 29, 43, 35];
            for (var size = 2; size <= 6; size++)
            {
                foreach (var exp in AllExps) data.Add($"{size} members, {exp} EXP", 36, levels[..(size - 1)], [exp], []);
                data.Add($"{size} members, all mobs", 36, levels[..(size - 1)], AllExps, []);
                if (size > 2) data.Add($"{size} members, one AFK", 36, levels[..(size - 1)], AllExps, [0]);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Stretches))]
    public void True_damage_lies_within_the_margin(string name, int you, int[] others, double[] exps, int[] afk)
    {
        foreach (var kills in new[] { 5, 60, 600 })
        {
            int inside = 0, solo = 0;
            double margin = 0, limit = 0;
            for (var seed = 1; seed <= 100; seed++)
            {
                var truth = Simulate(seed, kills, you, others, exps, afk);
                var read = Read(truth);
                var t = PartyShare.Totals(read, truth[0].R);
                Assert.Equal(NoFigures.None, t.Reason);
                Assert.Equal((kills, 0), (t.Used, t.Misfits));
                if (t.YourDamage!.Value.Contains(TrueDamage(truth))) inside++;
                if (t.SoloExp!.Value.Contains(truth.Sum(k => k.Damage * k.Mob.Exp))) solo++;
                margin += t.YourDamage.Value.Margin / 100;
                limit += truth.Sum(k => PartyShare.Damage(k.Share, k.Mob.Exp, k.R)!.Value.Margin * k.Mob.Exp) / truth.Sum(k => k.Mob.Exp) / 100;
                // The parts are what was received, at both ends of the range.
                var received = truth.Sum(k => k.Share + k.Bonus);
                Assert.Equal(received, t.LevelPart!.Value.Low + t.DamagePart!.Value.High + t.Bonus.Low, 6);
                Assert.Equal(received, t.LevelPart.Value.High + t.DamagePart.Value.Low + t.Bonus.High, 6);
            }
            output.WriteLine($"{name}, {kills} kills: {inside}/100, mean margin ±{margin:P1} (never cancelling: ±{limit:P1})");
            Assert.True(inside >= 95, $"{name}, {kills} kills: {inside}");
            Assert.True(solo >= 95, $"{name}, {kills} kills: {solo} (solo)");
        }
    }

    [Theory] // Damage that is nothing like spread evenly: the margin mustn't lean on that.
    [InlineData("always about half", 0.45, 0.55)]
    [InlineData("a touch", 0.01, 0.12)]
    [InlineData("nearly all", 0.85, 0.97)]
    [InlineData("nothing", 0, 0)]
    [InlineData("all", 1, 1)]
    public void Margin_holds_for_uneven_damage(string name, double from, double to)
    {
        var r = PartyShare.R(36, [33]);
        foreach (var exp in AllExps)
        {
            int inside = 0, shown = 0;
            for (var seed = 1; seed <= 100; seed++)
            {
                var rng = new Random(seed);
                var ds = Enumerable.Range(0, 200).Select(_ => from + (to - from) * rng.NextDouble()).ToList();
                var t = PartyShare.Totals(ds.Select(d => new PartyKill(
                    PartyNaming.RoundHalfUp(exp * (0.8 * r + 0.2 * d)), 1, [exp])).ToList(), r);
                if (t.YourDamage is not { } range) continue;
                shown++;
                if (range.Contains(ds.Average())) inside++;
            }
            output.WriteLine($"{name}, {exp} EXP: {inside} of {shown} shown");
            Assert.True(shown >= 95, $"{name}, {exp} EXP: shown {shown}");
            Assert.True(inside >= 0.95 * shown, $"{name}, {exp} EXP: {inside} of {shown}");
        }
    }

    [Fact]
    public void Two_possible_mobs_widen_the_range_and_still_hold_the_truth()
    {
        var inside = 0;
        for (var seed = 1; seed <= 100; seed++)
        {
            var truth = Simulate(seed, 100, 36, [33], [100, 120]);
            var known = PartyShare.Totals(Read(truth), truth[0].R);
            var either = PartyShare.Totals(truth.Select(k => new PartyKill(k.Share, k.Bonus, [100, 120])).ToList(), truth[0].R);
            Assert.True(either.YourDamage!.Value.Margin > known.YourDamage!.Value.Margin);
            Assert.Equal(either.Share, either.LevelPart!.Value.Low + either.DamagePart!.Value.High, 6);
            if (either.YourDamage.Value.Contains(TrueDamage(truth))) inside++;
        }
        output.WriteLine($"two possible mobs: {inside}/100");
        Assert.True(inside >= 95, $"{inside}");
    }

    [Fact]
    public void Several_possible_sets_give_the_span_of_all()
    {
        var kills = Enumerable.Range(0, 20).Select(i => new PartyKill(53 + i, 5, [200])).ToList();
        var rs = PartyShare.Eligible(kills, 40, [38, 43, 47]).Select(s => s.R).ToList();
        Assert.Equal(4, rs.Count);
        var t = PartyShare.Totals(kills, rs);
        Assert.All(rs, r => Assert.True(t.YourDamage!.Value.Contains(PartyShare.Totals(kills, r).YourDamage!.Value.Mid)));
        Assert.True(t.YourDamage!.Value.Margin > 0.15);
    }

    [Fact]
    public void Unknown_mobs_and_a_few_misfits_are_left_out_and_said_so()
    {
        var kills = Enumerable.Range(0, 40).Select(i => new PartyKill(72 + i, 10, [200])).ToList();
        kills.Add(new PartyKill(150, 15, [200]));
        kills.Add(new PartyKill(30, 3, []));
        var t = PartyShare.Totals(kills, 0.45);
        Assert.Equal((42, 40, 1, 1, 198L), (t.Kills, t.Used, t.Unnamed, t.Misfits, t.LeftOutExp));
        Assert.Equal(kills.Sum(k => k.Share + k.Bonus!.Value), t.Share + t.Bonus.Low + t.LeftOutExp);
        Assert.NotNull(t.YourDamage);

        kills.AddRange(Enumerable.Repeat(new PartyKill(150, 15, [200]), 3));
        t = PartyShare.Totals(kills, 0.45);
        Assert.Equal((NoFigures.Misfits, 4), (t.Reason, t.Misfits));
        Assert.Null(t.YourDamage ?? t.LevelPart ?? t.DamagePart ?? t.SoloExp ?? t.Gain);
        Assert.Equal(NoFigures.NoKnownKills, PartyShare.Totals([new PartyKill(30, 3, [])], 0.45).Reason);
    }

    [Fact]
    public void Gain_needs_damage_and_an_unread_bonus_widens_it()
    {
        var kills = Enumerable.Range(87, 11).Select(share => new PartyKill(share, 9, [200])).ToList(); // d = 0.5 on average
        // The formula: (0.36 + 0.1) × 200 + 9 against 100 solo.
        Assert.True(PartyShare.Totals(kills, 0.45).Gain!.Value.Contains(0.01));
        var unread = PartyShare.Totals(kills.Select(k => k with { Bonus = null }).ToList(), 0.45);
        Assert.Equal(new ValueRange(0, kills.Sum(k => Math.Ceiling(k.Share * 0.6))), unread.Bonus);
        Assert.True(unread.Gain!.Value.Contains(0.01));
        Assert.Null(PartyShare.Totals(Enumerable.Repeat(new PartyKill(72, 7, [200]), 10).ToList(), 0.45).Gain);
    }

    [Theory] // you 40, partner 38, mobs of 200 EXP
    [InlineData(0.2)]
    [InlineData(0)] // no kill that is all yours: a level typed too high only shows in the floor
    public void A_level_3_off_is_reported(double oneShots)
    {
        foreach (var off in new[] { -3, 3 })
        {
            int reported = 0, byBand = 0;
            for (var seed = 1; seed <= 100; seed++)
            {
                var kills = Read(Simulate(seed, 60, 40, [38], [200], oneShots: oneShots));
                Assert.Equal(NoFigures.None, PartyShare.Totals(kills, PartyShare.R(40, [38])).Reason);
                var reason = PartyShare.Totals(kills, PartyShare.R(40, [38 + off])).Reason;
                if (reason != NoFigures.None) reported++;
                if (reason == NoFigures.Misfits) byBand++;
            }
            output.WriteLine($"{off:+0;-0} levels, all yours {oneShots:P0}: reported {reported}/100, over 5% outside the band {byBand}/100");
            Assert.True(reported >= 95, $"{off}: {reported}");
        }
    }

    [Fact] // The limit of any method: both edges of the band round to the same EXP.
    public void High_levels_can_hide_a_level_3_off()
    {
        Assert.True(Hidden(96, 122, 3));
        // Up to levels adding up to 217 (30 or less apart) it always moves an edge.
        for (var you = 10; you <= 200; you++)
        for (var other = Math.Max(10, you - 30); other <= Math.Min(you + 30, 217 - you); other++)
            Assert.False(Hidden(you, other, 3) || Hidden(you, other, -3), $"{you} and {other}");

        static bool Hidden(int you, int other, int off) =>
            PartyShare.Band(200, PartyShare.R(you, [other])) == PartyShare.Band(200, PartyShare.R(you, [other + off]));
    }

    [Fact] // Too high, with neither a kill you didn't touch nor one all yours: every amount is possible, nothing piles up.
    public void A_level_3_too_high_cannot_be_seen_without_kills_at_an_edge()
    {
        var (low, high) = PartyShare.Band(200, PartyShare.R(40, [38]));
        var kills = Enumerable.Range((int)low + 4, (int)(high - low) - 8).Select(a => new PartyKill(a, 8, [200])).ToList();
        var t = PartyShare.Totals(kills, PartyShare.R(40, [41]));
        Assert.Equal((NoFigures.None, 0), (t.Reason, t.Misfits));
    }
}
