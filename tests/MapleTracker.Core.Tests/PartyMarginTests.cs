using MapleTracker.Core.Party;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;
using Xunit.Abstractions;

namespace MapleTracker.Core.Tests;

/// <summary>Does the shown range of your damage hold the truth, also when someone goes AFK unseen (docs/PARTY-STATS-PLAN.md, P2)?</summary>
public class PartyMarginTests(ITestOutputHelper output)
{
    private const int You = 40;
    private static readonly int[] Others = [38, 43, 47, 33, 36];

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 26, 13, 0, 0, TimeSpan.Zero));

    private static double Damage(string play, Random rng, long exp) => play switch
    {
        "mixed" => rng.NextDouble() switch { < 0.35 => 0, < 0.45 => 1, _ => rng.NextDouble() },
        "always a touch" => 0.01 + 0.11 * rng.NextDouble(),
        "always half" => 0.45 + 0.1 * rng.NextDouble(),
        "nearly all" => 0.85 + 0.12 * rng.NextDouble(),
        "small mobs alone, big ones a bit" => exp < 100 ? rng.Next(2) : 0.3 * rng.NextDouble(),
        _ => throw new ArgumentOutOfRangeException(nameof(play)),
    };

    /// <summary>200 kills, 3 s apart; the last of the others is AFK, but lit, for 20 of every 60.</summary>
    private (int Inside, int Shown, double Width) Run(int size, long[] exps, string play, bool afk, int seeds)
    {
        var (inside, shown, width) = (0, 0, 0.0);
        var mobs = exps.Select(e => new MobInfo($"Mob {e}", e)).ToList();
        var levels = Others[..(size - 1)];
        for (var seed = 0; seed < seeds; seed++)
        {
            var rng = new Random(seed);
            var k = new KillTracker(_time);
            var truth = new List<(DateTimeOffset At, double D, long Exp)>();
            for (var i = 0; i < 200; i++)
            {
                _time.Advance(TimeSpan.FromSeconds(3));
                k.PartyPanel(new PartyPanelState(size, size)
                {
                    YourLevel = You, Others = levels.Select((l, m) => new PartyMemberState($"id{m}", true, l)).ToList(),
                });
                var exp = exps[rng.Next(exps.Length)];
                var d = Damage(play, rng, exp);
                var r = PartyShare.R(You, afk && i % 60 >= 40 ? levels[..^1] : levels);
                var share = Math.Max(1, PartyNaming.RoundHalfUp(exp * (0.8 * r + 0.2 * d)));
                truth.Add((_time.GetUtcNow(), d, exp));
                k.Kill(share, "Map", Math.Max(1, PartyNaming.RoundHalfUp(share * 0.1)), partner: d == 0);
            }
            foreach (var stretch in k.PartyStretches(_ => mobs).Where(s => s.Kills.Count >= 10))
            {
                if (stretch.Totals().YourDamage is not { } range) continue;
                var real = truth.Where(t => t.At >= stretch.From && t.At <= stretch.To).ToList();
                shown++;
                width += range.High - range.Low;
                if (range.Contains(real.Sum(t => t.D * t.Exp) / real.Sum(t => t.Exp))) inside++;
            }
        }
        return (inside, shown, width / Math.Max(1, shown));
    }

    [Theory]
    [InlineData("mixed")]
    [InlineData("always a touch")]
    [InlineData("always half")]
    [InlineData("nearly all")]
    [InlineData("small mobs alone, big ones a bit")]
    public void The_true_damage_is_inside_the_range_also_when_someone_goes_afk(string play)
    {
        foreach (var exps in new long[][] { [24, 41, 88, 150], [120, 200], [200] })
        for (var size = 2; size <= 6; size++)
        foreach (var afk in size > 2 ? new[] { false, true } : [false])
        {
            var (inside, shown, width) = Run(size, exps, play, afk, 40);
            output.WriteLine($"{play}, {string.Join("/", exps)}, {size} members{(afk ? ", AFK" : "")}: {inside}/{shown}, {width:P1} wide");
            Assert.True(shown >= 40, $"only {shown} shown");
            Assert.True(inside >= 0.95 * shown, $"{play}, {string.Join("/", exps)}, {size}, AFK {afk}: {inside}/{shown}");
        }
    }

    [Fact]
    public void A_pile_of_kills_is_not_taken_for_damage_that_would_have_spread()
    {
        // 38 is the floor of 200 EXP mobs, but also some damage on 120 EXP ones. Those would have given 37 and 39 too.
        var r = PartyShare.R(You, [38, 43, 47]);
        Assert.Equal((38, 23), (PartyShare.Band(200, r).Low, PartyShare.Band(120, r).Low));
        var spread = Enumerable.Range(39, 30).Select(a => new PartyKill(a, 4, [200])).ToList();
        PartyTotals With(int each, params long[] shares) =>
            PartyShare.Totals([.. spread, .. shares.SelectMany(a => Enumerable.Repeat(new PartyKill(a, 4, [120, 200]), each))], r);
        var pile = With(30, 38).YourDamage!.Value;
        var even = With(10, 37, 38, 39).YourDamage!.Value;
        output.WriteLine($"pile {pile.Low:P1}-{pile.High:P1}, even {even.Low:P1}-{even.High:P1}");
        Assert.True(pile.High < even.High - 0.05);
    }

    [Fact]
    public void A_wrong_level_gives_no_figures_though_each_kill_could_be_explained()
    {
        var k = new KillTracker(_time);
        for (var i = 0; i < 60; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(3));
            k.PartyPanel(new PartyPanelState(2, 2) { YourLevel = You, Others = [new PartyMemberState("a", true, 38)] });
            k.Kill(i % 2 == 0 ? 60 : 60 + i % 40, "Map", 8, partner: i % 2 == 0); // the floor for 200 EXP is 82
        }
        foreach (var stretch in k.PartyStretches(_ => [new MobInfo("Mob", 200)]))
        {
            if (stretch.LevelsFit) continue;
            var t = stretch.Totals();
            Assert.NotEqual(NoFigures.None, t.Reason);
            Assert.Null(t.YourDamage);
            Assert.Equal(stretch.Kills.Sum(x => x.Share + x.Bonus!.Value), t.LeftOutExp);
        }
        Assert.Contains(k.PartyStretches(_ => [new MobInfo("Mob", 200)]), s => !s.LevelsFit);
    }
}
