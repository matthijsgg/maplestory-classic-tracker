using MapleTracker.Core.Party;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Tests;

/// <summary>How the party figures read, and that they fit (docs/PARTY-STATS-PLAN.md, P4).</summary>
public class PartyTextTests
{
    private static string Number(double v) => v.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>200K EXP of monsters, 63K for the level and 20K bonus.</summary>
    private static PartySummary Summary(double from, double to, bool margin = true, int used = 500, int kills = 500,
        PartyProblem problem = PartyProblem.None, bool now = false)
    {
        var damage = new ValueRange(40_000 * from, 40_000 * to);
        var share = 63_000 + (long)Math.Round(damage.Mid);
        var solo = new ValueRange(200_000 * from, 200_000 * to);
        return new PartySummary
        {
            InParty = true, Members = 3, Kills = kills, Unnamed = 0, ReadShare = 0.974, Problem = problem, ProblemNow = now,
            Figures = used == 0 ? null : new PartyFigures(used, share, new ValueRange(share - damage.High, share - damage.Low), damage,
                new ValueRange(20_000, 20_000), new ValueRange(from, to), solo,
                from < 0.05 ? null : new ValueRange((share + 20_000) / solo.High - 1, (share + 20_000) / solo.Low - 1), margin),
        };
    }

    [Theory]
    [InlineData(0.40, 0.42, "≈+21% · you ≈41%")]
    [InlineData(0.30, 0.50, "you 30–50%")]                  // the gain, −2 to +66%, is too wide
    [InlineData(0.50, 0.65, "−19 to +6% · you 50–65%")]
    [InlineData(0.40, 0.48, "+4–26% · you ≈44%")]
    [InlineData(0.60, 0.62, "≈−12% · you ≈61%")]
    [InlineData(0.10, 0.12, "+264–337% · you ≈11%")]
    [InlineData(0.01, 0.04, "you ≈3%")]                     // too little damage to compare
    [InlineData(0.20, 0.61, "can't tell your part of the damage")]
    public void The_hud_shows_a_number_a_range_or_what_is_missing(double from, double to, string expected) =>
        Assert.Equal(expected, PartyText.Hud(Summary(from, to)));

    [Fact]
    public void Without_a_known_margin_a_range_is_about_too()
    {
        Assert.Equal("≈+21% · you ≈41%", PartyText.Hud(Summary(0.40, 0.42, margin: false)));
        Assert.Equal("≈−19 to +6% · you ≈50–65%", PartyText.Hud(Summary(0.50, 0.65, margin: false)));
        Assert.Equal("too few kills to tell yet", PartyText.Hud(Summary(0.20, 0.61, used: 30, kills: 30)));
    }

    [Fact]
    public void Old_figures_give_way_to_something_that_can_be_done()
    {
        Assert.Equal("≈+21% · you ≈41%", PartyText.Hud(Summary(0.40, 0.42, used: 300, problem: PartyProblem.MemberLevel, now: true)));
        Assert.Equal("type levels in MapleTracker", PartyText.Hud(Summary(0.40, 0.42, used: 200, problem: PartyProblem.MemberLevel, now: true)));
        Assert.Equal("≈+21% · you ≈41%", PartyText.Hud(Summary(0.40, 0.42, used: 200, problem: PartyProblem.MemberLevel)));
    }

    [Fact]
    public void The_block_has_every_part_with_its_margin()
    {
        string Block(PartySummary s) => string.Join("\n", PartyText.Block(s, Number).Select(l => l.Label.Length > 0 ? $"{l.Label}: {l.Value}" : l.Value));
        Assert.Equal("""
            Party EXP: 99,400
            Level part: ≈63,000
            Damage part: ≈16,400
            Bonus: 20,000
            Your damage: ≈41% (±1%)
            Same damage solo: ≈82,000
            Party gave you: ≈+21% (±3%)
            Compared with doing the same damage alone, with the same monsters to hit.
            From 460 of 500 party kills; read 97% of kills. 40 left out: somebody's level wasn't known.
            """, Block(Summary(0.40, 0.42, used: 460, problem: PartyProblem.MemberLevel)), ignoreLineEndingDifferences: true);

        // 3 or more, under 120 kills: "≈" and no ±.
        var early = Block(Summary(0.40, 0.42, margin: false));
        Assert.Contains("Your damage: ≈41%\n", early);
        Assert.DoesNotContain("±", early);

        Assert.Equal("""
            Party EXP: –
            A level doesn't fit the kills: check it in MapleTracker → Party.
            500 party kills; read 97% of kills.
            """, Block(Summary(0, 0, used: 0, problem: PartyProblem.LevelDoesNotFit, now: true)), ignoreLineEndingDifferences: true);
        Assert.Contains("Party gave you: too little damage to tell", Block(Summary(0.01, 0.04)));
        Assert.Contains("how many weren't read isn't known", Block(Summary(0.4, 0.42) with { ReadShare = null }));
    }

    [Fact]
    public void A_range_is_rounded_outwards()
    {
        Assert.Equal("you 30–51%", PartyText.Hud(Summary(0.309, 0.501)));
        Assert.Contains(PartyText.Block(Summary(0.41, 0.41), Number), l => l.Value == "≈41% (±1%)"); // never ±0
    }

    // ---- widths, in the metrics of Segoe UI (from Selawik, made to the same widths); in units of the text size

    private const string Chars = " %'()+,./0123456789:MPTSWabcdefghijklmnopqrstuvwxyz·±–−≈";

    private static readonly double[] Widths =
    [
        .274, .818, .23, .302, .302, .684, .217, .217, .39, .539, .539, .539, .539, .539, .539, .539, .539, .539, .539, .217,
        .898, .56, .524, .531, .934, .509, .588, .462, .589, .523, .313, .589, .566, .242, .242, .497, .242, .861, .566, .586, .588, .589, .348, .424, .339,
        .566, .479, .723, .459, .484, .452, .217, .684, .5, .684, .684,
    ];

    /// <summary>At 12 px: each letter's width rounded up to whole pixels, as Display text formatting may.</summary>
    private static double Width(string text) => text.Sum(c =>
    {
        var i = Chars.IndexOf(c);
        Assert.True(i >= 0, $"no width for '{c}'");
        return Math.Ceiling(Widths[i] * 12);
    });

    [Fact]
    public void Every_hud_line_fits_beside_its_label()
    {
        Assert.Equal(Chars.Length, Widths.Length);
        const double room = 250 - 34 - 8; // HudLayout.Width less "PARTY" at 10 px semibold (31) and its margin
        var lines = Enum.GetValues<PartyProblem>().Select(PartyText.Short).ToList();
        for (var from = 0; from <= 100; from += 1)
        for (var to = from; to <= 100; to += 1)
        foreach (var used in new[] { 30, 500 })
            lines.Add(PartyText.Hud(Summary(from / 100.0, to / 100.0, margin: false, used, used)));
        var widest = lines.MaxBy(Width)!;
        Assert.True(Width(widest) <= room, $"'{widest}' is {Width(widest):F0} wide, room for {room}");
    }

    // ---- the people

    private static PartyMember Member(string id, string? name = null, int? typed = null, int? inferred = null, bool you = false, bool check = false,
        params int[] candidates) => new()
        {
            Id = id, Name = name, TypedLevel = typed, InferredLevel = inferred, You = you, NeedsCheck = check, Candidates = candidates, Fingerprints = [id],
        };

    [Fact]
    public void Those_in_the_party_come_first_and_the_nameless_get_a_number()
    {
        PartyMember[] members = [Member("a", "Aria"), Member("b"), Member("c", "Cy"), Member("d", you: true)];
        var list = PartyPeople.List(members, [new("d", true), new(null, true), new("b", false)]);
        Assert.Equal(["d", "b", "c", "a"], list.Select(p => p.Member.Id));
        Assert.Equal(["Member 4 (name not read)", "Member 2 (name not read)", "Cy", "Aria"], list.Select(p => p.Title));
        Assert.Equal([(true, true), (true, false), (false, false), (false, false)], list.Select(p => (p.InParty, p.Here)));
        Assert.Equal(["c", "a"], PartyPeople.CanBe(list[0], list).Select(p => p.Member.Id)); // not b, who is in the party beside them
    }

    [Fact]
    public void Levels_are_asked_about_with_their_candidates()
    {
        PartyPerson One(PartyMember m) => Assert.Single(PartyPeople.List([m], []));
        Assert.Equal("Level not known yet", One(Member("a")).LevelNote);
        Assert.Equal("", One(Member("a", typed: 33)).LevelNote);

        var inferred = One(Member("a", typed: 33, inferred: 35));
        Assert.Equal(("≈ 35, typed 33", false), (inferred.LevelNote, inferred.Asks));
        Assert.Equal([new LevelAnswer("35 is right", 35)], inferred.Answers);

        var asked = One(Member("a", typed: 33, check: true, candidates: [35, 36]));
        Assert.True(asked.Asks);
        Assert.Equal("The kills don't fit the levels any more. Is 33 still right?", asked.LevelNote);
        Assert.Equal([new("35", 35), new("36", 36), new LevelAnswer("Still 33", 33)], asked.Answers);

        var many = One(Member("a", typed: 33, check: true, candidates: [35, 36, 37, 38, 39, 40, 41]));
        Assert.EndsWith("It could be 35 to 41: type it.", many.LevelNote);
        Assert.Equal([new LevelAnswer("Still 33", 33)], many.Answers);
    }

    [Fact]
    public void Merging_keeps_the_one_that_says_most()
    {
        var (blank, typed, you) = (Member("a"), Member("b", typed: 33), Member("c", you: true));
        Assert.Equal((typed, blank), PartyPeople.ToMerge(blank, typed));
        Assert.Equal((typed, blank), PartyPeople.ToMerge(typed, blank));
        Assert.Equal((you, typed), PartyPeople.ToMerge(typed, you));
        Assert.Equal((blank, blank), PartyPeople.ToMerge(blank, blank));
    }

    [Fact]
    public void The_roster_says_who_the_rows_were()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var r = new PartyRoster((a, b) => a == b ? FingerprintMatch.Same : FingerprintMatch.Different, time);
        Assert.Empty(r.InPanel);
        for (var i = 0; i < 3; i++)
        {
            r.Resolve([new PartyRow("me", true), new PartyRow("bo", false), new PartyRow(null, true)]);
            time.Advance(TimeSpan.FromSeconds(5));
        }
        r.Resolve([new PartyRow("me", true), new PartyRow("bo", false), new PartyRow(null, true)]);
        Assert.Equal([true, false, true], r.InPanel.Select(p => p.Lit));
        Assert.Equal([r.Members[0].Id, r.Members[1].Id, null], r.InPanel.Select(p => p.Id));
    }
}
