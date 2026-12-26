using System.Diagnostics;
using System.Text.Json;
using MapleTracker.Core.Party;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;
using Xunit.Abstractions;

namespace MapleTracker.Core.Tests;

/// <summary>The party stats as shown and saved (docs/PARTY-STATS-PLAN.md, P4).</summary>
public class PartySummaryTests(ITestOutputHelper output)
{
    private const string Map = "Dungeon: Ant Tunnel I";
    private static readonly int[] Levels = [38, 43, 47, 35, 41];
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 26, 13, 0, 0, TimeSpan.Zero));

    private static List<MobInfo> Mobs(params long[] exps) => exps.Select(e => new MobInfo($"Mob {e}", e)).ToList();

    private static int?[] Known(IEnumerable<int> levels) => levels.Select(l => (int?)l).ToArray();

    /// <summary>What really happened in the kills the figures cover.</summary>
    private sealed record Truth(double Damage, double Solo, double Exp, double Share)
    {
        public static Truth Of(IReadOnlyCollection<SimKill> kills) => new(
            kills.Sum(k => k.Damage * k.Mob.Exp) / kills.Sum(k => k.Mob.Exp), kills.Sum(k => k.Damage * k.Mob.Exp),
            kills.Sum(k => k.Share + k.Bonus), kills.Sum(k => k.Share));
    }

    /// <summary>
    /// A session of several stretches as the tracker sees it: other monsters on another map, and every stretch either a level gained,
    /// somebody away and back, or (<paramref name="afk"/>) somebody AFK.
    /// </summary>
    private (PartyFigures? Figures, Truth Truth, IReadOnlyList<PartyStretch> Stretches) Session(int seed, int size, long[][] mobs, int stretches, int kills, bool afk)
    {
        var rng = new Random(seed);
        var tracker = new KillTracker(_time);
        var truth = new List<SimKill>();
        var you = 40;
        var others = Levels[..(size - 1)].ToList();
        for (var i = 0; i < stretches; i++)
        {
            var list = mobs[i % mobs.Length];
            var sim = new PartySimulator(_time, tracker, Mobs(list), seed * 100 + i, $"{Map} {i % mobs.Length}")
            {
                MyLevel = you, OtherLevels = others, KnownLevels = Known(others), PartnerKills = true, OneShots = rng.NextDouble() * 0.4,
                AfkOthers = afk && size > 2 && i % 2 == 1 ? [rng.Next(size - 1)] : [],
            };
            sim.Run(PartyPhase.Shared, kills, BonusLines.Read);
            sim.Pause();
            truth.AddRange(sim.Kills);
            if (rng.Next(2) == 0) you++;
            else others[rng.Next(others.Count)]++;
        }
        IReadOnlyList<MobInfo> OnMap(string map) => Mobs(mobs[int.Parse(map[^1..])]);
        var found = tracker.PartyStretches(OnMap);
        Assert.Equal(truth.Count, found.Sum(s => s.Kills.Count));
        var covered = new List<SimKill>();
        var at = 0;
        foreach (var s in found)
        {
            if (s.LevelsFit && PartyShare.Totals(s.Kills, s.Eligible.Select(e => e.R).ToList()).YourDamage is not null)
                covered.AddRange(truth.GetRange(at, s.Kills.Count));
            at += s.Kills.Count;
        }
        return (PartySummary.Combine(found), Truth.Of(covered), found);
    }

    public static TheoryData<int, string, int, int> Sessions
    {
        get
        {
            var data = new TheoryData<int, string, int, int>();
            for (var size = 2; size <= 6; size++)
            {
                data.Add(size, "200", 3, 60);
                data.Add(size, "60 84 120 200", 4, 60);
                data.Add(size, "10 15 19 42 | 40 70", 6, 40);
                data.Add(size, "100 | 18 22 33 41 50 65 90", 10, 15);
            }
            return data;
        }
    }

    private static long[][] Lists(string mobs) => mobs.Split(" | ").Select(m => m.Split(' ').Select(long.Parse).ToArray()).ToArray();

    [Theory]
    [MemberData(nameof(Sessions))]
    public void The_truth_lies_within_a_sessions_ranges(int size, string mobs, int stretches, int kills)
    {
        var (inside, runs) = Coverage(size, mobs, stretches, kills, afk: false);
        Assert.True(runs >= 95, $"figures in {runs}");
        Assert.True(inside >= 0.95 * runs, $"{inside} of {runs}");
        // Somebody AFK depends on how well the stretches notice it (PartyStretch), so that is only reported here.
        if (size > 2) Coverage(size, mobs, stretches, kills, afk: true);
    }

    private (int Inside, int Runs) Coverage(int size, string mobs, int stretches, int kills, bool afk)
    {
        int all = 0, runs = 0, you = 0, solo = 0, gain = 0, gains = 0, parts = 0;
        double width = 0, single = 0;
        for (var seed = 1; seed <= 100; seed++)
        {
            var (f, t, _) = Session(seed, size, Lists(mobs), stretches, kills, afk);
            if (f is null) continue;
            runs++;
            var inYou = f.YourDamage.Contains(t.Damage);
            var inSolo = f.SoloExp.Contains(t.Solo);
            if (inYou) you++;
            if (inSolo) solo++;
            var inGain = f.Gain is not { } g || g.Contains(t.Exp / t.Solo - 1);
            if (f.Gain is not null)
            {
                gains++;
                if (inGain) gain++;
            }
            var inParts = f.DamagePart.Contains(0.2 * t.Solo);
            if (inParts) parts++;
            if (inYou && inSolo && inGain && inParts) all++;
            width += (f.YourDamage.High - f.YourDamage.Low) * 100;
            if (f.YourDamage.High - f.YourDamage.Low <= PartyText.WidestNumber) single++;
        }
        output.WriteLine($"{size} members, {mobs}, {stretches} × {kills}{(afk ? ", AFK in turns" : "")}: damage {you}, solo {solo}, damage part {parts}, " +
                         $"gain {gain} of {gains}, all four {all} of {runs}; damage range {width / runs:F1} points wide, one number in {single}");
        return (all, runs);
    }

    [Fact]
    public void The_parts_add_up_to_the_exp_received_at_both_ends()
    {
        for (var seed = 1; seed <= 20; seed++)
        {
            var (f, t, _) = Session(seed, 3, Lists("60 84 120 200"), 4, 40, afk: true);
            Assert.Equal(f!.Exp.Low, f.LevelPart.Low + f.DamagePart.High + f.Bonus.Low, 6);
            Assert.Equal(f.Exp.High, f.LevelPart.High + f.DamagePart.Low + f.Bonus.High, 6);
            if (f.Used == 160) Assert.True(f.Exp.Contains(t.Exp));
        }
    }

    // ---- by hand

    private static PartyStretch Stretch(int you, int[] lit, params PartyKill[] kills) => new()
    {
        Map = Map, From = DateTimeOffset.UnixEpoch, To = DateTimeOffset.UnixEpoch, YourLevel = you, Kills = kills,
        Lit = lit.Select((l, i) => new PartyMemberState($"m{i}", true, l)).ToList(),
        Eligible = [new EligibleSet(Enumerable.Range(0, lit.Length).ToList(), PartyShare.R(you, lit), 0, FloorSign.None)],
    };

    private static PartyKill[] Same(int count, long share, long bonus, params double[] exps) =>
        Enumerable.Range(0, count).Select(_ => new PartyKill(share, bonus, exps)).ToArray();

    [Fact]
    public void Stretches_weigh_by_their_monsters_exp()
    {
        // r = 0.5: 80 + 20 d of 200 EXP. All yours with 200 EXP mobs, none with 100.
        var all = Stretch(40, [40], Same(50, 120, 12, 200));
        var none = Stretch(40, [40], Same(50, 40, 4, 100));
        var f = PartySummary.Combine([all, none])!;
        var (a, b) = (PartySummary.Combine([all])!, PartySummary.Combine([none])!);
        Assert.Equal((2 * a.YourDamage.Low + b.YourDamage.Low) / 3, f.YourDamage.Low, 9);
        Assert.Equal((2 * a.YourDamage.High + b.YourDamage.High) / 3, f.YourDamage.High, 9);
        Assert.True(f.YourDamage.Contains(2.0 / 3));
        Assert.Equal((100, 8000L, 800.0), (f.Used, f.Share, f.Bonus.Mid));
        Assert.Equal(a.SoloExp.Low + b.SoloExp.Low, f.SoloExp.Low, 6);
        Assert.Equal((f.Share + 800) / f.SoloExp.High - 1, f.Gain!.Value.Low, 9);
    }

    [Fact]
    public void Two_possible_monsters_make_the_weight_a_range_too()
    {
        // 41 to 47 EXP: each a 100 or an 80 with a part of the damage yours. Whatever they were, the average lies inside. (Not one
        // amount only: that would be taken for kills without your damage, see PartyShare.)
        var shares = Enumerable.Range(0, 35).Select(i => 41 + i % 7).ToArray();
        var all = Stretch(40, [40], Same(10, 120, 12, 200));
        var either = Stretch(40, [40], shares.Select(x => new PartyKill(x, 4, [100, 80])).ToArray());
        var f = PartySummary.Combine([all, either])!;
        for (var hundreds = 0; hundreds <= shares.Length; hundreds++)
            foreach (var order in new[] { shares.Order(), shares.OrderDescending() }) // the hundreds are the lowest, or the highest
            {
                var mobs = order.Select((x, i) => (Share: x, Exp: i < hundreds ? 100.0 : 80)).ToList();
                var exp = 2000 + mobs.Sum(m => m.Exp);
                var damage = 2000 + mobs.Sum(m => (m.Share - 0.4 * m.Exp) / 0.2);
                Assert.True(f.YourDamage.Contains(damage / exp), $"{hundreds}: {damage / exp} not in {f.YourDamage}");
            }
    }

    [Fact]
    public void A_party_of_3_gets_a_margin_from_120_kills_with_the_same_people_and_levels()
    {
        bool Margin(params PartyStretch[] s) => PartySummary.Combine(s)!.MarginKnown;
        PartyStretch Three(int kills, int level = 38) => Stretch(40, [level, 43], Same(kills, PartyShare.Band(200, PartyShare.R(40, [level, 43])).Low, 12, 200));
        var duo = Stretch(40, [40], Same(20, 80, 10, 200));
        Assert.True(Margin(duo));
        Assert.False(Margin(Three(119)));
        Assert.True(Margin(Three(120)));
        Assert.True(Margin(Three(70), duo, Three(50)));  // the same party in two stretches
        Assert.False(Margin(Three(70), Three(50, 39))); // somebody levelled in between
        Assert.True(Margin(Three(400), Three(10, 39))); // too few to matter
    }

    // ---- why there is nothing

    private PartyRoster Roster(params (string Print, int? Level)[] others)
    {
        var r = new PartyRoster((a, b) => a == b ? FingerprintMatch.Same : FingerprintMatch.Different, _time);
        for (var i = 0; i < 4; i++)
        {
            r.Resolve([new PartyRow("me", true), .. others.Select(o => new PartyRow(o.Print, true))]);
            _time.Advance(TimeSpan.FromSeconds(5));
        }
        foreach (var (print, level) in others) r.SetLevel(Id(r, print), level);
        return r;
    }

    private static string Id(PartyRoster r, string print) => r.Members.Single(m => m.Fingerprints.Contains(print)).Id;

    private TrackerSession Tracker(int? level = 40, long[]? mobs = null) =>
        new(new PriceBook(), time: _time, level: new CharacterLevel(new CharacterSettings { Level = level }, _time))
        {
            MobsForMap = _ => mobs is null ? null : Mobs(mobs),
        };

    private void Play(TrackerSession s, PartyRoster r, int kills, params PartyRow[] others)
    {
        for (var i = 0; i < kills; i++)
        {
            var p = r.Resolve([new PartyRow("me", true), .. others]);
            s.FeedPartyPanel(p.Members, p.Lit, p.Others);
            s.Kills.Kill(83 + i * 7 % 38, Map, 9, partner: i % 2 == 0); // you 40, partner 38, 200 EXP: 82 to 122
            _time.Advance(TimeSpan.FromSeconds(2));
        }
    }

    private static readonly PartyRow Bo = new("bo", true, "ZzyzxBo"), BoAway = new("bo", false, "ZzyzxBo");

    [Fact]
    public void A_solo_player_has_no_party_summary()
    {
        var s = Tracker(mobs: [200]);
        Assert.Null(s.PartySummary());
        s.FeedPartyPanel(1, 1); // a party of just you
        for (var i = 0; i < 40; i++)
        {
            // The panel covered from then on: EXP on the bar without a message looks like a party bonus nobody read.
            if (i < 20) s.FeedPartyPanel(null);
            s.Kills.Kill(200, Map);
            s.Kills.BarGain(i < 20 ? 200 : 220, Map);
            _time.Advance(TimeSpan.FromSeconds(10));
        }
        Assert.Contains(s.Kills.Recent(40), k => k.Regime == KillRegime.Shared); // it does happen
        Assert.Null(s.PartySummary(fresh: true));
        Assert.Null(SessionRecord.From(s.StartedAt, s.Snapshot(), party: s.PartySummary()).Party);
        Assert.False(s.InParty);
    }

    [Fact]
    public void What_is_missing_is_said_and_goes_away_once_settled()
    {
        var r = Roster(("bo", null));
        var s = Tracker(mobs: [200]);
        PartySummary Now() => s.PartySummary(r, fresh: true)!;
        void Is(PartyProblem problem, bool now)
        {
            Assert.Equal((problem, now), (Now().Problem, Now().ProblemNow));
            Assert.False(Now().ShowsFigures);
        }

        Play(s, r, 5, Bo);
        Is(PartyProblem.WhoIsYou, true);
        r.SetYou(Id(r, "me"), true);
        Play(s, r, 5, Bo);
        Is(PartyProblem.MemberLevel, true);
        Assert.Equal((10, 0, 10, 2), (Now().Kills, Now().Used, Now().LeftOut, Now().Members));
        r.SetLevel(Id(r, "bo"), 38);
        Play(s, r, 0, Bo);
        var p = r.Resolve([new PartyRow("me", true), Bo]);
        s.FeedPartyPanel(p.Members, p.Lit, p.Others);
        Is(PartyProblem.NoKillsYet, false); // the kills so far had no level: wait for new ones
        Play(s, r, 40, Bo);
        var shown = Now();
        Assert.True(shown.ShowsFigures);
        Assert.Equal((50, 40, 10), (shown.Kills, shown.Used, shown.LeftOut));
        Assert.True(shown.Problem is PartyProblem.WhoIsYou or PartyProblem.MemberLevel); // for the ones left out
        Assert.False(shown.ProblemNow);

        // Somebody new without a level: the figures stay while they cover most kills.
        Play(s, r, 10, Bo, new PartyRow(null, true));
        Assert.Equal((PartyProblem.NamesNotRead, true, true), (Now().Problem, Now().ProblemNow, Now().ShowsFigures));
        Play(s, r, 40, Bo, new PartyRow(null, true));
        Assert.False(Now().ShowsFigures);

        // Out of the party: what there was stays, and nothing can be done now.
        s.FeedPartyPanel(null);
        Assert.Equal((false, false, true), (Now().InParty, Now().ProblemNow, Now().ShowsFigures));
    }

    [Fact]
    public void Away_your_level_and_unknown_monsters_are_told_apart()
    {
        var r = Roster(("bo", 38));
        r.SetYou(Id(r, "me"), true);
        var s = Tracker(mobs: [200]);
        Play(s, r, 0);
        var p = r.Resolve([new PartyRow("me", true), BoAway]);
        s.FeedPartyPanel(p.Members, p.Lit, p.Others);
        Assert.Equal(PartyProblem.Away, s.PartySummary(r)!.Problem);

        var noLevel = Tracker(level: null, mobs: [200]);
        Play(noLevel, r, 5, Bo);
        Assert.Equal(PartyProblem.YourLevel, noLevel.PartySummary(r)!.Problem);

        var noData = Tracker(mobs: null);
        Play(noData, r, 5, Bo);
        Assert.Equal((PartyProblem.NoMonsters, false), (noData.PartySummary(r)!.Problem, noData.PartySummary(r)!.ProblemNow));
    }

    [Fact]
    public void A_wrong_level_gives_no_figures_but_the_reason()
    {
        var r = Roster(("bo", 25)); // really 38
        r.SetYou(Id(r, "me"), true);
        var s = Tracker(mobs: [200]);
        Play(s, r, 60, Bo);
        var summary = s.PartySummary(r, fresh: true)!;
        Assert.Null(summary.Figures);
        Assert.Equal(PartyProblem.LevelDoesNotFit, summary.Problem);
        Assert.Equal("a level doesn't fit", PartyText.Hud(summary));
        // Once the roster asks, its level isn't used, but that isn't "type a level".
        Assert.False(s.CheckPartyLevels()!.Fits);
        r.Apply(new PartyLevelCheck(_time.GetUtcNow(), [new PartyMemberState(Id(r, "bo"), true, 25)], false, []));
        Play(s, r, 5, Bo);
        Assert.Equal((PartyProblem.LevelDoesNotFit, true), (s.PartySummary(r, fresh: true)!.Problem, s.PartySummary(r)!.ProblemNow));
    }

    [Fact]
    public void The_share_of_kills_read_counts_missed_party_kills_only()
    {
        var k = new KillTracker(_time);
        var sim = new PartySimulator(_time, k, Mobs(200), 1, Map)
        {
            MyLevel = 40, OtherLevels = [38], KnownLevels = Known([38]), PartnerKills = true, DropMessages = 0.2,
        };
        sim.Run(PartyPhase.NoParty, 100, BonusLines.Read); // a fifth of these is missed too
        sim.Pause();
        sim.Run(PartyPhase.Shared, 200, BonusLines.Read);
        sim.Pause();
        var tally = k.TallyParty(_ => Mobs(200));
        var truth = sim.Kills.Where(x => x.Phase == PartyPhase.Shared).ToList();
        Assert.Equal(truth.Count(x => x.MessageSeen), tally.Kills);
        Assert.Equal(truth.Count(x => x.MessageSeen) / 200.0, tally.ReadShare!.Value, 0.03);

        k.BarIsExact = false; // from level 57: what is missed isn't known
        sim.Run(PartyPhase.Shared, 5, BonusLines.Read);
        Assert.Null(k.TallyParty(_ => Mobs(200)).ReadShare);
    }

    [Fact]
    public void Worked_out_at_most_every_few_seconds()
    {
        var r = Roster(("bo", 38));
        r.SetYou(Id(r, "me"), true);
        var asked = 0;
        var s = new TrackerSession(new PriceBook(), time: _time, level: new CharacterLevel(new CharacterSettings { Level = 40 }, _time))
        {
            MobsForMap = _ =>
            {
                asked++;
                return Mobs(200);
            },
        };
        Play(s, r, 30, Bo);
        asked = 0;
        for (var i = 0; i < 20; i++)
        {
            s.PartySummary(r);
            _time.Advance(TimeSpan.FromSeconds(1)); // nothing new: once a minute is enough
        }
        Assert.Equal(1, asked);
        for (var i = 0; i < 20; i++)
        {
            s.Kills.Kill(90, Map, 9, partner: true);
            s.PartySummary(r);
            _time.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.InRange(asked, 4, 6);
        Assert.Equal(50, s.PartySummary(r, fresh: true)!.Kills);
    }

    [Fact]
    public void Long_sessions_stay_quick()
    {
        foreach (var (size, steady) in new[] { (2, true), (6, true), (6, false) })
        {
            var mobs = Mobs(18, 22, 33, 41, 50, 65, 90);
            var k = new KillTracker(_time);
            var levels = Levels[..(size - 1)];
            var sim = new PartySimulator(_time, k, mobs, 1, Map) { MyLevel = 40, OtherLevels = levels, KnownLevels = Known(levels), PartnerKills = true };
            for (var i = 0; i < 60; i++)
            {
                sim.Run(PartyPhase.Shared, 100, BonusLines.Read);
                if (!steady) sim.AfkOthers = i % 2 == 0 ? [i % 5] : [];
            }
            var best = Enumerable.Range(0, 5).Min(_ =>
            {
                k.Kill(20, Map, 2); // so that everything is worked out again
                var sw = Stopwatch.StartNew();
                Assert.NotNull(k.TallyParty(_ => mobs).Figures);
                return sw.Elapsed.TotalMilliseconds;
            });
            output.WriteLine($"6,000 kills, party of {size}{(steady ? "" : ", somebody AFK in turns")}: {best:F0} ms");
            Assert.True(best < 1000, $"{best:F0} ms"); // every 5 s; loose for a busy PC
        }
    }

    // ---- saved

    [Fact]
    public void A_session_is_saved_with_ranges_and_nobodys_name_id_or_level()
    {
        const string name = "ZzyzxBo";
        var r = Roster(("print-Qq7", 187));
        r.SetYou(Id(r, "me"), true);
        var row = new PartyRow("print-Qq7", true, name);
        var s = Tracker(level: 163, mobs: [200]);
        for (var i = 0; i < 60; i++)
        {
            var p = r.Resolve([new PartyRow("me", true, "ZzyzxMe"), row]);
            s.FeedPartyPanel(p.Members, p.Lit, p.Others);
            s.Kills.Kill(76 + i % 39, Map, 9, partner: i % 2 == 0);
            _time.Advance(TimeSpan.FromSeconds(1));
        }
        var summary = s.PartySummary(r)!;
        Assert.NotNull(summary.Figures);
        var record = SessionRecord.From(s.StartedAt, s.Snapshot(), dropData: s.DropStretches(), party: summary);
        Assert.Equal((2, 60, 60), (record.Party!.Members, record.Party.Kills, record.Party.Used));

        var saved = JsonSerializer.Serialize(record, SessionLog.Json);
        Assert.Contains("yourDamagePercent", saved);
        var texts = new[] { saved, JsonSerializer.Serialize(summary) + summary, string.Join("\n", PartyText.Saved(record.Party, v => $"{v}")),
            string.Join("\n", PartyText.Block(summary, v => $"{v}")), PartyText.Hud(summary) };
        foreach (var text in texts)
        {
            foreach (var secret in new[] { name, "ZzyzxMe", "print-Qq7", Id(r, "me"), Id(r, "print-Qq7") })
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(@"(?<![\w.,])187(?![\w.,])", text);
        }

        // Read back, the same figures (rounded outwards).
        var back = JsonSerializer.Deserialize<SessionRecord>(saved, SessionLog.Json)!.Party!;
        Assert.Equal(record.Party, back);
        var (f, g) = (summary.Figures!, back.Figures()!);
        Assert.True(g.YourDamage.Low <= f.YourDamage.Low && g.YourDamage.High >= f.YourDamage.High && g.YourDamage.High - f.YourDamage.High < 0.0011);
        Assert.True(g.SoloExp.Low <= f.SoloExp.Low && g.SoloExp.High >= f.SoloExp.High);
        Assert.Equal(f.Share, g.Share);
    }

    [Fact]
    public void Lines_from_older_and_newer_versions_load()
    {
        var folder = Directory.CreateTempSubdirectory("party").FullName;
        try
        {
            var file = Path.Combine(folder, "sessions.jsonl");
            File.WriteAllLines(file,
            [
                """{"started":"2026-12-01T10:00:00+00:00","ended":"2026-12-01T11:00:00+00:00","expGained":5,"kills":{"seen":3,"partnerKills":1}}""",
                """{"started":"2026-12-02T10:00:00+00:00","ended":"2026-12-02T11:00:00+00:00","party":{"members":3,"kills":40,"used":0,"problem":"somethingNew","later":1}}""",
                """{"started":"2026-12-03T10:00:00+00:00","ended":"2026-12-03T11:00:00+00:00","party":{"members":2,"kills":40,"used":0,"problem":"MemberLevel"}}""",
            ]);
            var read = new SessionHistory(file).Read();
            Assert.Equal((3, 0), (read.Sessions.Count, read.SkippedLines));
            Assert.Null(read.Sessions[0].Party);
            Assert.Null(read.Sessions[1].Party!.Problem);
            Assert.Null(read.Sessions[1].Party!.Figures());
            Assert.Equal(["up to 2 together · 40 party kills", "No figures. Somebody's level wasn't known."], PartyText.Saved(read.Sessions[2].Party!, v => $"{v}"));

            var s = Tracker(mobs: [200]);
            Assert.DoesNotContain("\"party\"", JsonSerializer.Serialize(SessionRecord.From(s.StartedAt, s.Snapshot()), SessionLog.Json));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_party_line_is_on_in_settings_from_before_it()
    {
        Assert.True(JsonSerializer.Deserialize<AppSettings>("""{"Overlay":{"Hud":true}}""")!.Overlay.PartyLine);
    }
}
