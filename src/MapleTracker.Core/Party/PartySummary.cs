using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Party;

/// <summary>What stands in the way of party figures, for all of the party's kills or for some of them.</summary>
public enum PartyProblem
{
    None,

    /// <summary>In a party, but no kill was shared (with these levels) yet.</summary>
    NoKillsYet,

    /// <summary>In a party, and nobody else is on the map.</summary>
    Away,

    /// <summary>Your own level isn't known for sure.</summary>
    YourLevel,

    /// <summary>It isn't known which of the panel's rows is you.</summary>
    WhoIsYou,

    /// <summary>A name in the party panel couldn't be recognised.</summary>
    NamesNotRead,

    /// <summary>The level of someone on the map isn't known.</summary>
    MemberLevel,

    /// <summary>The kills can't be explained with the levels known: one is wrong or out of date.</summary>
    LevelDoesNotFit,

    /// <summary>The game data has no monsters for the map (or isn't there), so the kills have no known EXP.</summary>
    NoMonsters,
}

/// <summary>
/// The figures of all stretches with known levels, added up. They cover the <see cref="Used"/> kills only:
/// <see cref="LevelPart"/> + <see cref="DamagePart"/> + <see cref="Bonus"/> = the EXP received for them.
/// </summary>
/// <param name="Share">The used kills' EXP without the bonus.</param>
/// <param name="YourDamage">Your part (0–1) of the damage, weighted by the monsters' EXP.</param>
/// <param name="SoloExp">EXP the same damage would have given solo.</param>
/// <param name="Gain">EXP received ÷ <paramref name="SoloExp"/> − 1. Null when your damage may be too little to compare (<see cref="PartyShare.MinDamageForGain"/>).</param>
/// <param name="MarginKnown">
/// False: show "≈" without a ±. In a party of 3 or more a wrong level can go unnoticed until about
/// <see cref="PartySummary.KillsForMargin"/> kills, and the figures are then off by more than their range.
/// </param>
public sealed record PartyFigures(int Used, long Share, ValueRange LevelPart, ValueRange DamagePart, ValueRange Bonus,
    ValueRange YourDamage, ValueRange SoloExp, ValueRange? Gain, bool MarginKnown)
{
    /// <summary>EXP received for the used kills, bonus included.</summary>
    public ValueRange Exp => new(Share + Bonus.Low, Share + Bonus.High);
}

/// <summary>
/// The session's party kills as shown (docs/PARTY-STATS-PLAN.md, P4). Without names, ids or anybody's level, so it may be saved.
/// </summary>
public sealed record PartySummary
{
    /// <summary>In a party of 3 or more, the figures get a ± from this many kills with the same people and levels.</summary>
    public const int KillsForMargin = 120;

    /// <summary>In a party now, as the panel last showed.</summary>
    public required bool InParty { get; init; }

    /// <summary>The most people of your party on your map at once, you included; 0 when never seen.</summary>
    public required int Members { get; init; }

    /// <summary>Party kills read: yours and the party's.</summary>
    public required int Kills { get; init; }

    /// <summary>Kills without a known monster.</summary>
    public required int Unnamed { get; init; }

    public int Used => Figures?.Used ?? 0;

    /// <summary>Kills with a monster (as far as known) that the figures don't cover: see <see cref="Problem"/>.</summary>
    public int LeftOut => Kills - Used - Unnamed;

    /// <summary>
    /// The part (0–1) of the party kills whose message was read. Null when not known: the EXP bar showed only a percentage.
    /// </summary>
    public required double? ReadShare { get; init; }

    /// <summary>Null when no stretch gave any.</summary>
    public required PartyFigures? Figures { get; init; }

    /// <summary>Why there are no figures, or none for some of the kills.</summary>
    public required PartyProblem Problem { get; init; }

    /// <summary><see cref="Problem"/> stands in the way now, not only for earlier kills.</summary>
    public required bool ProblemNow { get; init; }

    /// <summary>Whether to show the figures: not while they lack most of the kills and something keeps them from catching up.</summary>
    public bool ShowsFigures => Figures is not null && !(ProblemNow && Used * 2 < Kills);

    /// <summary>
    /// The figures of all stretches together; null when none has any.
    /// <para>
    /// <b>How ranges are combined:</b> the low ends add up to the low end and the high ends to the high end, as if every stretch
    /// were off to the same side. Errors of different stretches don't cancel reliably: the same people hit the same monsters, whose
    /// EXP is rounded the same way each time. So the range is rather too wide than too narrow. Your damage is the average of the
    /// stretches' weighted by their monsters' EXP; where a kill can be two monsters that weight is a range too, and the lowest
    /// and highest average with any weights in it are taken.
    /// </para>
    /// </summary>
    public static PartyFigures? Combine(IReadOnlyList<PartyStretch> stretches) => Combine(stretches, out _, out _);

    internal static PartyFigures? Combine(IReadOnlyList<PartyStretch> stretches, out int unnamed, out int unfit)
    {
        (unnamed, unfit) = (0, 0);
        var parts = new List<(PartyStretch Stretch, PartyTotals Totals, double LowWeight, double HighWeight)>();
        foreach (var s in stretches)
        {
            if (!s.LevelsFit)
            {
                unfit += s.Kills.Count;
                continue;
            }
            var rs = s.Eligible.Select(e => e.R).ToList();
            var t = s.Totals();
            unnamed += t.Unnamed;
            unfit += t.Kills - t.Unnamed - t.Used;
            if (t.YourDamage is null) continue;
            var (low, high) = Weight(s.Kills, rs);
            parts.Add((s, t, low, high));
        }
        if (parts.Count == 0) return null;

        ValueRange Sum(Func<PartyTotals, ValueRange> of) => new(parts.Sum(p => of(p.Totals).Low), parts.Sum(p => of(p.Totals).High));
        var share = parts.Sum(p => p.Totals.Share);
        var bonus = Sum(t => t.Bonus);
        var solo = Sum(t => t.SoloExp!.Value);
        var damage = new ValueRange(
            Average(parts.Select(p => (p.Totals.YourDamage!.Value.Low, p.LowWeight, p.HighWeight)).ToList(), -1),
            Average(parts.Select(p => (p.Totals.YourDamage!.Value.High, p.LowWeight, p.HighWeight)).ToList(), +1));
        var used = parts.Sum(p => p.Totals.Used);
        var tooFew = parts.Where(p => p.Stretch.Lit.Count >= 2)
            .GroupBy(p => p.Stretch.YourLevel + ";" + string.Join(";", p.Stretch.Lit.Select(m => $"{m.Id}:{m.Level}").Order(StringComparer.Ordinal)))
            .Select(g => g.Sum(p => p.Totals.Used)).Where(n => n < KillsForMargin).Sum();
        return new PartyFigures(used, share, Sum(t => t.LevelPart!.Value), Sum(t => t.DamagePart!.Value), bonus, damage, solo,
            damage.Low < PartyShare.MinDamageForGain || solo.Low <= 0 ? null
                : new ValueRange((share + bonus.Low) / solo.High - 1, (share + bonus.High) / solo.Low - 1),
            MarginKnown: tooFew <= PartyShare.MaxMisfits * used);
    }

    /// <summary>The least and the most EXP the monsters of these kills can have been worth together.</summary>
    private static (double Low, double High) Weight(IReadOnlyList<PartyKill> kills, IReadOnlyList<double> rs)
    {
        var known = new Dictionary<(long, IReadOnlyList<double>, IReadOnlyList<double>), (double Low, double High)>();
        double low = 0, high = 0;
        foreach (var k in kills)
        {
            var own = k.R ?? rs; // someone may have been AFK just at this kill
            if (!known.TryGetValue((k.Share, k.MobExp, own), out var range))
            {
                var exps = k.MobExp.Where(e => own.Any(r => PartyShare.Damage(k.Share, e, r) is not null)).ToList();
                known[(k.Share, k.MobExp, own)] = range = exps.Count > 0 ? (exps.Min(), exps.Max()) : (0, 0);
            }
            low += range.Low;
            high += range.High;
        }
        return (low, high);
    }

    /// <summary>
    /// The lowest (side −1) or highest (+1) average of the values with any weights between their low and high: values past the
    /// average weigh their most and the others their least, which moves the average, until nothing changes.
    /// </summary>
    private static double Average(IReadOnlyList<(double Value, double Low, double High)> values, int side)
    {
        var average = values.Sum(v => v.Value * v.High) / values.Sum(v => v.High);
        while (true)
        {
            double sum = 0, weights = 0;
            foreach (var v in values)
            {
                var weight = side * (v.Value - average) > 0 ? v.High : v.Low;
                sum += v.Value * weight;
                weights += weight;
            }
            var next = sum / weights;
            if (side * (next - average) < 1e-12) return average;
            average = next;
        }
    }

    /// <param name="tally">The kills counted (<see cref="KillTracker.TallyParty"/>).</param>
    /// <param name="panel">The party panel as last seen; null: not in a party.</param>
    /// <param name="members">The roster's members, to say why a level isn't known; null when there is no roster.</param>
    /// <returns>Null when there is no party and was none this session.</returns>
    internal static PartySummary? From(PartyTally tally, PartyPanelState? panel, IReadOnlyList<PartyMember>? members)
    {
        var inParty = panel is { Members: > 1 };
        if (!inParty && tally.Kills == 0) return null;
        var now = Refine(Gap(panel), panel, members);
        var problem = now != PartyProblem.None ? now
            : tally.Figures is not null ? tally.Problem
            : tally.Kills == 0 || inParty && panel!.LitOthers > 0 && IsGap(tally.Problem)
                ? panel is { LitOthers: 0 } ? PartyProblem.Away : PartyProblem.NoKillsYet
            : tally.Problem;
        return new PartySummary
        {
            InParty = inParty,
            Members = Math.Max(tally.Members, inParty ? panel!.LitOthers + 1 : 0),
            Kills = tally.Kills,
            Unnamed = tally.Unnamed,
            ReadShare = tally.ReadShare,
            Figures = tally.Figures,
            Problem = problem,
            ProblemNow = now != PartyProblem.None,
        };
    }

    /// <summary>Something about the people that was missing at the kill, and may have been settled since.</summary>
    private static bool IsGap(PartyProblem p) =>
        p is PartyProblem.YourLevel or PartyProblem.WhoIsYou or PartyProblem.NamesNotRead or PartyProblem.MemberLevel;

    /// <summary>Why the levels of everyone on the map aren't known, by the panel alone. None when they are, or when nobody else is there.</summary>
    internal static PartyProblem Gap(PartyPanelState? panel) => panel switch
    {
        null or { LitOthers: 0 } => PartyProblem.None,
        { Others: null } => PartyProblem.NamesNotRead,
        // Without your own row found, the roster gives every row, you included.
        { Others: { } rows } when rows.Count >= panel.Members => PartyProblem.WhoIsYou,
        { Recognised: false } => PartyProblem.NamesNotRead,
        { YourLevel: null } => PartyProblem.YourLevel,
        { Others: { } others } when others.Any(m => m.Lit && m.Level is null) => PartyProblem.MemberLevel,
        _ => PartyProblem.None,
    };

    private static PartyProblem Refine(PartyProblem gap, PartyPanelState? panel, IReadOnlyList<PartyMember>? members)
    {
        if (members is null) return gap;
        // You are known, so your name just can't be read at the moment.
        if (gap == PartyProblem.WhoIsYou && members.Any(m => m.You)) return PartyProblem.NamesNotRead;
        if (gap != PartyProblem.MemberLevel) return gap;
        var asked = panel!.Others!.Where(m => m.Lit && m.Level is null).Select(m => members.FirstOrDefault(x => x.Id == m.Id)).ToList();
        return asked.All(m => m is { NeedsCheck: true }) ? PartyProblem.LevelDoesNotFit : gap;
    }
}

/// <summary>The party kills counted: the part of <see cref="PartySummary"/> that takes working through all kills.</summary>
internal sealed record PartyTally(int Kills, int Unnamed, int Members, double? ReadShare, PartyFigures? Figures, PartyProblem Problem)
{
    public static readonly PartyTally Empty = new(0, 0, 0, null, null, PartyProblem.None);
}
