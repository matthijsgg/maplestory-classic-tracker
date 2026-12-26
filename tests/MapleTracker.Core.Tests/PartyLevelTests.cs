using System.Diagnostics;
using System.Text.Json;
using MapleTracker.Core.Party;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;
using Xunit.Abstractions;

namespace MapleTracker.Core.Tests;

/// <summary>Party kills with the members' levels known (docs/PARTY-STATS-PLAN.md, P2).</summary>
public class PartyLevelTests(ITestOutputHelper output)
{
    private const string Map = "Dungeon: Ant Tunnel I";
    private static readonly int[] Levels = [28, 24, 31, 26, 33];
    private static readonly long[][] MobLists = [[10, 15, 19, 42], [40, 70], [60, 84, 120, 200], [18, 22, 33, 41, 50, 65, 90]];

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 26, 13, 0, 0, TimeSpan.Zero));

    private static List<MobInfo> Mobs(params long[] exps) => exps.Select(e => new MobInfo($"Mob {e}", e)).ToList();

    private static int?[] Known(params int[] levels) => levels.Select(l => (int?)l).ToArray();

    private static PartyPanelState Panel(int you, params (string? Id, int? Level)[] lit) => new(lit.Length + 1, lit.Length + 1)
    {
        YourLevel = you, Others = lit.Select(m => new PartyMemberState(m.Id, true, m.Level)).ToList(),
    };

    private sealed record Score(int One, int Either, int None, int Wrong)
    {
        public int Kills => One + Either + None + Wrong;
        public override string ToString() => $"one {100.0 * One / Kills,5:F1}%, X or Y {100.0 * Either / Kills,5:F1}%, none {100.0 * None / Kills,5:F1}%, wrong {Wrong,3}";
    }

    private Score Run(int size, long[] exps, int seeds, Func<int[], int?[]?> known, string play = "steady")
    {
        int one = 0, either = 0, none = 0, wrong = 0;
        var mobs = Mobs(exps);
        for (var seed = 1; seed <= seeds; seed++)
        {
            var k = new KillTracker(_time);
            var levels = Levels[..(size - 1)];
            var sim = new PartySimulator(_time, k, mobs, seed, Map)
            {
                MyLevel = 25, OtherLevels = levels, PartnerKills = true, OneShots = 0.2, KnownLevels = known(levels),
            };
            sim.Run(PartyPhase.NoParty, 20, BonusLines.Read);
            for (var i = 0; i < 2; i++)
            {
                sim.AfkOthers = [];
                sim.Run(PartyPhase.Shared, 40, BonusLines.Read);
                if (play.StartsWith("AFK")) sim.AfkOthers = [0];
                if (play == "levelled") sim.OtherLevels = levels.Select((l, m) => m == 0 ? l + 1 : l).ToList();
                sim.Run(PartyPhase.Shared, play == "AFK for 2 kills" ? 2 : 40, BonusLines.Read);
            }
            sim.Pause();
            foreach (var (truth, read) in sim.Kills.Zip(k.All(_ => mobs)).Where(x => x.First.Phase == PartyPhase.Shared))
            {
                if (read.Mob is null) none++;
                else if (!read.Mob.Split(" or ").Contains(truth.Mob.Name)) wrong++;
                else if (read.Mob.Contains(" or ")) either++;
                else one++;
                Assert.True(read.Mob is null || read.Probable);
            }
        }
        return new Score(one, either, none, wrong);
    }

    [Theory]
    [InlineData("steady")]
    [InlineData("AFK for 40 kills")]
    [InlineData("AFK for 2 kills")]
    [InlineData("levelled")] // one member gained a level that isn't known yet
    public void With_known_levels_no_kill_is_named_wrong_and_more_get_one_name(string play)
    {
        for (var size = play.StartsWith("AFK") ? 3 : 2; size <= 6; size++)
        {
            Score before = new(0, 0, 0, 0), after = before;
            foreach (var exps in MobLists)
            {
                var b = Run(size, exps, 20, _ => null, play);
                var a = Run(size, exps, 20, l => Known(l), play);
                output.WriteLine($"{play}, {size} members, {string.Join("/", exps),-20} {b}  ->  {a}");
                before = Add(before, b);
                after = Add(after, a);
            }
            output.WriteLine($"{play}, {size} members, all                  {before}  ->  {after}");
            Assert.Equal(0, after.Wrong);
            Assert.True(after.One > before.One, $"{play}, {size}");
            Assert.True(after.None < before.None, $"{play}, {size}");
        }

        static Score Add(Score x, Score y) => new(x.One + y.One, x.Either + y.Either, x.None + y.None, x.Wrong + y.Wrong);
    }

    [Fact]
    public void A_duos_kills_are_named_far_more_often_with_the_partners_level()
    {
        // 40 and 70 EXP: with the level known, their shares don't overlap at all.
        var score = Run(2, [40, 70], 20, l => Known(l));
        Assert.Equal(score.Kills, score.One);
    }

    [Fact]
    public void Without_levels_members_change_nothing()
    {
        foreach (var exps in MobLists)
        for (var size = 2; size <= 6; size++)
        foreach (var play in new[] { "steady", "AFK for 40 kills" })
            if (size > 2 || play == "steady")
                Assert.Equal(Run(size, exps, 5, _ => null, play), Run(size, exps, 5, l => l.Select(_ => (int?)null).ToArray(), play));
    }

    [Fact]
    public void An_unknown_level_counts_only_while_that_member_is_on_the_map()
    {
        // One unknown on the map: as without levels, since each known one may be AFK and the unknown one can have any level.
        foreach (var exps in MobLists)
        for (var size = 3; size <= 6; size++)
            Assert.Equal(Run(size, exps, 5, _ => null), Run(size, exps, 5, l => l.Select((x, i) => i == 0 ? null : (int?)x).ToArray()));

        // One unknown who is away: the others' levels are used.
        var k = new KillTracker(_time);
        for (var i = 0; i < 30; i++)
        {
            k.PartyPanel(new PartyPanelState(3, 2) { YourLevel = 40, Others = [new("a", true, 38), new("b", false, null)] });
            Kills(k, 1, 90 + i);
        }
        Assert.True(Assert.Single(k.PartyStretches(_ => Mobs(200))).LevelsFit);
    }

    [Fact]
    public void Unknown_level_of_yours_uses_none()
    {
        var k = new KillTracker(_time);
        k.PartyPanel(Panel(40, ("a", 38)) with { YourLevel = null });
        for (var i = 0; i < 30; i++) k.Kill(82, Map, 8, partner: true);
        Assert.Empty(k.PartyStretches(_ => Mobs(200)));
    }

    private void Kills(KillTracker k, int count, long share = 60)
    {
        for (var i = 0; i < count; i++)
        {
            k.Kill(share + i % 10, Map, 6, partner: true);
            _time.Advance(TimeSpan.FromSeconds(1));
        }
    }

    [Fact]
    public void Every_change_of_people_or_levels_starts_a_new_stretch_and_the_list_stays_one()
    {
        var k = new KillTracker(_time);
        void With(PartyPanelState panel)
        {
            for (var i = 0; i < 3; i++)
            {
                k.PartyPanel(panel);
                Kills(k, 1, 90);
            }
        }
        With(Panel(40, ("a", 38)));
        With(Panel(40, ("a", 39)));               // a levels
        With(Panel(41, ("a", 39)));               // you level
        With(Panel(41, ("a", 39), ("b", 30)));    // b joins
        With(Panel(41, ("b", 30), ("a", 39)));    // the same people in another order: no change
        With(Panel(41, ("a", 39), ("b", 30)) with { LitMembers = 2, Others = [new("a", true, 39), new("b", false, 30)] }); // b away
        With(Panel(41, ("c", 39)) with { Members = 3 }); // someone else of the same level

        var stretches = k.PartyStretches(_ => Mobs(200));
        Assert.Equal([3, 3, 3, 6, 3, 3], stretches.Select(s => s.Kills.Count));
        Assert.Equal([40, 40, 41, 41, 41, 41], stretches.Select(s => s.YourLevel));
        var stats = k.Stats(TimeSpan.FromHours(1), _ => Mobs(200));
        Assert.Equal(21, Assert.Single(stats.Lines).Kills);
        Assert.Equal(6, stats.Episodes!.Count);
    }

    [Fact]
    public void Kills_under_a_covered_panel_belong_to_the_stretch_only_when_nothing_changed()
    {
        var k = new KillTracker(_time);
        void Panels(PartyPanelState? p, int kills)
        {
            for (var i = 0; i < kills; i++)
            {
                if (p is not null) k.PartyPanel(p);
                Kills(k, 1, 90);
            }
        }
        Panels(Panel(40, ("a", 38)), 5);
        _time.Advance(TimeSpan.FromSeconds(10));
        Panels(null, 5);                          // the inventory over it
        Assert.Equal(5, Assert.Single(k.PartyStretches(_ => Mobs(200))).Kills.Count); // not known yet
        Panels(Panel(40, (null, null)), 2);       // a row not recognised
        Panels(Panel(40, ("a", 38)), 5);
        Assert.Equal(17, Assert.Single(k.PartyStretches(_ => Mobs(200))).Kills.Count);

        _time.Advance(TimeSpan.FromSeconds(10));
        Panels(null, 5);
        Panels(Panel(40, ("a", 39)), 5);          // levelled meanwhile, at an unknown kill
        Assert.Equal([17, 5], k.PartyStretches(_ => Mobs(200)).Select(s => s.Kills.Count));
    }

    [Fact]
    public void Someone_going_afk_starts_a_new_stretch_that_holds_the_true_set()
    {
        var (told, right, stretches) = (0, 0, 0);
        for (var seed = 1; seed <= 50; seed++)
        {
            var k = new KillTracker(_time);
            var sim = new PartySimulator(_time, k, Mobs(200), seed, Map)
            {
                MyLevel = 40, OtherLevels = [38, 43, 47], KnownLevels = Known(38, 43, 47), PartnerKills = true, OneShots = 0.2,
            };
            sim.Run(PartyPhase.Shared, 60, BonusLines.Read);
            sim.AfkOthers = [1, 2];
            sim.Run(PartyPhase.Shared, 60, BonusLines.Read);
            var found = k.PartyStretches(_ => Mobs(200));
            Assert.Equal(120, found.Sum(s => s.Kills.Count));
            Assert.All(found, s => Assert.True(s.LevelsFit));
            stretches += found.Count;
            Assert.Contains(found[0].Eligible, e => e.Members.SequenceEqual([0, 1, 2]));
            Assert.Contains(found[^1].Eligible, e => e.Members.SequenceEqual([0]));
            if (found.Count != 2) continue;
            told++;
            if (Math.Abs(found[0].Kills.Count - 60) <= 5) right++;
        }
        output.WriteLine($"{told} of 50 in exactly two stretches ({stretches} in all), the border within 5 kills in {right}");
        Assert.True(told >= 45 && right >= 45, $"{told}, {right}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void A_duo_partner_who_levelled_is_noticed_and_the_new_level_found(int gained)
    {
        var (fits, found) = (0, 0);
        for (var seed = 1; seed <= 50; seed++)
        {
            var k = new KillTracker(_time);
            var sim = new PartySimulator(_time, k, Mobs(200), seed, Map)
            {
                MyLevel = 40, OtherLevels = [38], KnownLevels = Known(38), PartnerKills = true, OneShots = 0.2,
            };
            sim.Run(PartyPhase.Shared, 60, BonusLines.Read);
            sim.OtherLevels = [38 + gained];
            sim.Run(PartyPhase.Shared, 60, BonusLines.Read);
            var check = PartyLevelCheck.Of(k.PartyStretches(_ => Mobs(200))[^1]);
            if (check is null) continue;
            if (check.Fits) fits++;
            else if (check.Higher is [var one] && one == new LevelCandidate("id0", 38 + gained)) found++;
            Assert.True(check.Fits || check.Higher.Any(h => h.Level == 38 + gained), $"seed {seed}");
        }
        output.WriteLine($"+{gained}: still fits {fits}, found {found} of 50");
        if (gained == 0) Assert.Equal(50, fits);
        else Assert.True(found >= 45, $"{found}");
    }

    [Fact]
    public void In_a_bigger_party_it_cant_be_told_who_levelled()
    {
        var k = new KillTracker(_time);
        var sim = new PartySimulator(_time, k, Mobs(200), 1, Map)
        {
            MyLevel = 40, OtherLevels = [41, 43], KnownLevels = Known(38, 43), PartnerKills = true, OneShots = 0.2,
        };
        sim.Run(PartyPhase.Shared, 120, BonusLines.Read);
        var check = PartyLevelCheck.Of(k.PartyStretches(_ => Mobs(200))[^1])!;
        Assert.False(check.Fits);
        Assert.Contains(new LevelCandidate("id0", 41), check.Higher);
        Assert.Contains(check.Higher, h => h.MemberId == "id1");
    }

    [Fact]
    public void Names_fingerprints_and_levels_stay_out_of_the_saved_session()
    {
        const string name = "ZzyzxPartner", print = "print-Qq7Qq7", typed = "187";
        var roster = new PartyRoster((a, b) => a == b ? FingerprintMatch.Same : FingerprintMatch.Different, _time);
        for (var i = 0; i < 5; i++)
        {
            roster.Resolve([new PartyRow("me", true, "ZzyzxMe"), new PartyRow(print, true, name)]);
            _time.Advance(TimeSpan.FromSeconds(5));
        }
        var (me, partner) = (roster.Members[0].Id, roster.Members[1].Id);
        roster.SetYou(me, true);
        roster.SetLevel(partner, int.Parse(typed));

        var level = new CharacterLevel(new CharacterSettings { Level = 163 }, _time);
        var s = new TrackerSession(new PriceBook(), time: _time, level: level) { MobsForMap = _ => Mobs(200, 300) };
        s.FeedMapName(Map);
        for (var i = 0; i < 60; i++)
        {
            var p = roster.Resolve([new PartyRow("me", true, "ZzyzxMe"), new PartyRow(print, true, name)]);
            s.FeedPartyPanel(p.Members, p.Lit, p.Others);
            s.Kills.Kill(75 + i % 40, Map, 9, partner: i % 2 == 0);
            _time.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(60, Assert.Single(s.PartyStretches()).Kills.Count); // the levels were in use
        s.CheckPartyLevels();

        var record = SessionRecord.From(s.StartedAt, s.Snapshot(), dropData: s.DropStretches());
        Assert.NotEmpty(record.DropData!);
        var saved = JsonSerializer.Serialize(record, SessionLog.Json);
        // What the app writes to its logs: the whole snapshot, the kills, the roster's own objects as text.
        var logged = JsonSerializer.Serialize(s.Snapshot()) + string.Join("\n", s.DescribeRecentKills(60)) + s.Snapshot().Kills +
            string.Join("\n", roster.Members) + new PartyRow(print, true, name);
        foreach (var text in new[] { saved, logged })
        foreach (var secret in new[] { name, "ZzyzxMe", print, "Fingerprint", "TypedLevel" })
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        // "187" could be part of another number (an id, an EXP total): as a value of its own only.
        foreach (var text in new[] { saved, logged }) Assert.DoesNotMatch($@"(?<![\w.]){typed}(?![\w.])", text);
        Assert.DoesNotContain(partner, saved);
        Assert.DoesNotContain(partner, JsonSerializer.Serialize(s.Snapshot()));
    }

    [Fact]
    public void Long_sessions_stay_quick()
    {
        const int kills = 6000;
        double Time(bool known, out double check)
        {
            var k = new KillTracker(_time);
            var mobs = Mobs(18, 22, 33, 41, 50, 65, 90);
            var sim = new PartySimulator(_time, k, mobs, 1, Map)
            {
                MyLevel = 25, OtherLevels = Levels, PartnerKills = true, KnownLevels = known ? Known(Levels) : null,
            };
            sim.Run(PartyPhase.Shared, kills, BonusLines.Read);
            double Best(Action act) => Enumerable.Range(0, 7).Min(_ =>
            {
                k.Kill(10, Map, 1); // so that everything is worked out again
                var sw = Stopwatch.StartNew();
                act();
                return sw.Elapsed.TotalMilliseconds;
            });
            var stats = Best(() => k.Stats(TimeSpan.FromHours(3), _ => mobs));
            check = Best(() => PartyLevelCheck.Of(k.PartyStretches(_ => mobs).LastOrDefault()));
            return stats;
        }
        var before = Time(false, out _);
        var after = Time(true, out var check);
        output.WriteLine($"{kills} kills in a party of 6, 7 mobs: {before:F1} ms without levels, {after:F1} ms with; level check {check:F1} ms");
        Assert.True(after < before + 100, $"{before:F1} -> {after:F1} ms"); // a second between readings; loose for a busy PC
    }
}
