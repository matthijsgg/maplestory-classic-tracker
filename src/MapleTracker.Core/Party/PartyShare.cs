using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Party;

/// <summary>A value known only to lie between two bounds.</summary>
public readonly record struct ValueRange(double Low, double High)
{
    public double Mid => (Low + High) / 2;

    /// <summary>Half the width: <see cref="Mid"/> ± this.</summary>
    public double Margin => (High - Low) / 2;

    public bool Contains(double value) => value >= Low - 1e-9 && value <= High + 1e-9;
}

/// <summary>One party kill as read from the screen.</summary>
/// <param name="Share">Your EXP for it, without the bonus.</param>
/// <param name="Bonus">Its bonus line; null when that wasn't read.</param>
/// <param name="MobExp">The EXP (event multiplier applied) of every mob it can have been. Empty: mob unknown.</param>
public sealed record PartyKill(long Share, long? Bonus, IReadOnlyList<double> MobExp);

/// <summary>What the kills say about where the floor (the share for a kill you did no damage to) lies.</summary>
public enum FloorSign
{
    /// <summary>No amount piles up: nothing to go on.</summary>
    None,

    /// <summary>The lowest amount piles up on the floor these levels give.</summary>
    Seen,

    /// <summary>The lowest or highest amount piles up inside the band, where only chance could put it: these levels are most likely wrong.</summary>
    Elsewhere,
}

/// <summary>A set of members that can have been eligible.</summary>
/// <param name="Members">Indexes into the lit members given. Empty: nobody but you.</param>
/// <param name="R">Your level ÷ the levels of everyone in the set and you.</param>
/// <param name="Misfits">Kills it doesn't explain (at most <see cref="PartyShare.MaxMisfits"/> of them).</param>
/// <param name="Floor"><see cref="FloorSign.Elsewhere"/>: possible, but only if chance made the amounts pile up.</param>
public sealed record EligibleSet(IReadOnlyList<int> Members, double R, int Misfits, FloorSign Floor);

/// <summary>Why a stretch has no party figures.</summary>
public enum NoFigures
{
    None,

    /// <summary>No kill with a known mob.</summary>
    NoKnownKills,

    /// <summary>Over <see cref="PartyShare.MaxMisfits"/> of the kills can't be: a wrong level, eligible set or mob.</summary>
    Misfits,

    /// <summary>The kills can be, but the amounts pile up where these levels have no floor: see <see cref="FloorSign.Elsewhere"/>.</summary>
    FloorElsewhere,
}

/// <summary>
/// Totals of a stretch. The figures cover the <see cref="Used"/> kills only:
/// LevelPart + DamagePart + Bonus = the EXP received for them (LevelPart.Low goes with DamagePart.High), and
/// <see cref="LeftOutExp"/> is what the other kills gave.
/// </summary>
public sealed record PartyTotals
{
    public required int Kills { get; init; }

    /// <summary>Kills the figures are based on.</summary>
    public required int Used { get; init; }

    /// <summary>Kills without a known mob.</summary>
    public required int Unnamed { get; init; }

    /// <summary>Kills no mob they can have been explains.</summary>
    public required int Misfits { get; init; }

    /// <summary>The used kills' EXP without bonus.</summary>
    public required long Share { get; init; }

    /// <summary>The used kills' bonus. A range only when bonus lines weren't read.</summary>
    public required ValueRange Bonus { get; init; }

    /// <summary>EXP read, bonus included, of the kills that aren't used.</summary>
    public required long LeftOutExp { get; init; }

    /// <summary>Not <see cref="NoFigures.None"/>: the figures below are all null.</summary>
    public required NoFigures Reason { get; init; }

    /// <summary>What your level gave: the share less the damage part, so the rounding of each kill is in here.</summary>
    public ValueRange? LevelPart { get; init; }

    public ValueRange? DamagePart { get; init; }

    /// <summary>Your part (0–1) of the damage, weighted by the mobs' EXP.</summary>
    public ValueRange? YourDamage { get; init; }

    /// <summary>EXP the same damage would have given solo.</summary>
    public ValueRange? SoloExp { get; init; }

    /// <summary>EXP received ÷ <see cref="SoloExp"/> − 1. Null when your damage may be under <see cref="PartyShare.MinDamageForGain"/>.</summary>
    public ValueRange? Gain { get; init; }
}

/// <summary>
/// The party EXP formula with known levels (docs/PARTY-STATS-PLAN.md):
/// share = max(1, round(E × (0.8 r + 0.2 d))), with r your level ÷ everyone's eligible and d your part of the damage.
/// Everything that rounding, two possible mobs or several possible r leave open is returned as a range.
/// <para>Not in the ranges, because EXP can't show it: a wrong level too small to misfit, and damage by someone outside the
/// party, which lowers the share as if you had done less.</para>
/// </summary>
public static class PartyShare
{
    /// <summary>Over this part of the kills misfitting, a stretch has no figures.</summary>
    public const double MaxMisfits = 0.05;

    /// <summary>Under this part of the damage, the gain over solo means nothing.</summary>
    public const double MinDamageForGain = 0.05;

    /// <summary>The highest bonus any source gives (6 members), used only as the limit for a bonus line that wasn't read.</summary>
    public const double HighestBonus = 0.6;

    /// <summary>An amount must be seen this often to be a pile.</summary>
    private const int PileKills = 5;

    /// <summary>
    /// Piles are only looked for in mobs of this much EXP: there one EXP is 5% of the damage or less, and
    /// kills you did damage to spread. With smaller mobs they pile up just as well.
    /// </summary>
    private const double PileMobExp = 100;

    /// <summary>Halves that floating point puts just beside .5 count as both ways of rounding.</summary>
    private const double Eps = 1e-7;

    /// <summary>r: your level ÷ the levels of everyone eligible, you included. 1 when nobody else is.</summary>
    public static double R(int yourLevel, IEnumerable<int> others)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(yourLevel, 1);
        var sum = (double)yourLevel;
        foreach (var level in others)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(level, 1, nameof(others));
            sum += level;
        }
        return yourLevel / sum;
    }

    /// <summary>The lowest and highest share a mob can give. With r = 1 nobody shares, all damage is yours and the share is E.</summary>
    public static (long Low, long High) Band(double mobExp, double r)
    {
        Check(mobExp, r);
        return (Rounded(mobExp * (r >= 1 ? 1 : 0.8 * r) - Eps), Rounded(mobExp * (r >= 1 ? 1 : 0.8 * r + 0.2) + Eps));

        static long Rounded(double value) => Math.Max(1, PartyNaming.RoundHalfUp(value));
    }

    /// <summary>Your part of the damage (within 0–1), as far as rounding shows it. Null when this mob can't give this share.</summary>
    public static ValueRange? Damage(long share, double mobExp, double r)
    {
        var (low, high) = Band(mobExp, r);
        if (share < low || share > high) return null;
        if (r >= 1) return new ValueRange(1, 1);
        var (from, to) = Unclipped(share, mobExp, r);
        return new ValueRange(Math.Clamp(from, 0, 1), Math.Clamp(to, 0, 1));
    }

    /// <summary>
    /// Every set of the lit members that explains the kills (all of one stretch, so one set for all), likeliest first: the
    /// floor seen, then no sign, then the floor elsewhere. More than one: the kills don't tell. Members of the same level
    /// can't be told apart, so each gives a set.
    /// </summary>
    public static IReadOnlyList<EligibleSet> Eligible(IReadOnlyList<PartyKill> kills, int yourLevel, IReadOnlyList<int> litLevels)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(litLevels.Count, 5, nameof(litLevels));
        var known = kills.Where(k => k.MobExp.Count > 0).ToList();
        var sets = new List<EligibleSet>();
        for (var mask = 0; mask < 1 << litLevels.Count; mask++)
        {
            var members = Enumerable.Range(0, litLevels.Count).Where(i => (mask & (1 << i)) != 0).ToList();
            var r = R(yourLevel, members.Select(i => litLevels[i]));
            if (Judge(known, r) is { } fit) sets.Add(new EligibleSet(members, r, fit.Misfits, fit.Floor));
        }
        return sets.OrderBy(s => s.Floor switch { FloorSign.Seen => 0, FloorSign.None => 1, _ => 2 })
            .ThenBy(s => s.Members.Count).ToList();
    }

    /// <summary>How well this r explains the kills (all with a known mob); null when over <see cref="MaxMisfits"/> of them misfit.</summary>
    internal static (int Misfits, FloorSign Floor)? Judge(IReadOnlyList<PartyKill> known, double r)
    {
        var misfits = known.Count(k => !Fits(k, r));
        return misfits <= MaxMisfits * known.Count ? (misfits, Floor(known, r)) : null;
    }

    /// <summary>Totals of a stretch with one r.</summary>
    public static PartyTotals Totals(IReadOnlyList<PartyKill> kills, double r) => Totals(kills, [r]);

    /// <summary>
    /// Totals of a stretch in which r was one of <paramref name="rs"/> throughout. Values of r the kills speak against are
    /// dropped, and the ranges span the rest. The margin holds about 95% of the time, not always: see <see cref="Extreme"/>.
    /// </summary>
    public static PartyTotals Totals(IReadOnlyList<PartyKill> kills, IReadOnlyList<double> rs)
    {
        ArgumentOutOfRangeException.ThrowIfZero(rs.Count, nameof(rs));
        var known = kills.Where(k => k.MobExp.Count > 0).ToList();
        var fitting = rs.Distinct().Where(r => known.Count(k => !Fits(k, r)) <= MaxMisfits * known.Count).ToList();
        var left = fitting.Where(r => Floor(known, r) != FloorSign.Elsewhere).ToList();
        // One set of kills for every r, so that the parts add up.
        var used = left.Count == 0 ? [] : known.Where(k => left.All(r => Fits(k, r))).ToList();

        var share = used.Sum(k => k.Share);
        var bonus = (double)used.Sum(k => k.Bonus ?? 0);
        var unread = used.Where(k => k.Bonus is null).Sum(k => Math.Max(1, Math.Ceiling(k.Share * HighestBonus)));
        var totals = new PartyTotals
        {
            Kills = kills.Count,
            Used = used.Count,
            Unnamed = kills.Count - known.Count,
            Misfits = left.Count > 0 ? known.Count - used.Count : rs.Min(r => known.Count(k => !Fits(k, r))),
            Share = share,
            Bonus = new ValueRange(bonus, bonus + unread),
            LeftOutExp = kills.Sum(k => k.Share + (k.Bonus ?? 0)) - share - (long)bonus,
            Reason = known.Count == 0 ? NoFigures.NoKnownKills
                : used.Count > 0 ? NoFigures.None
                : fitting.Count > 0 && left.Count == 0 ? NoFigures.FloorElsewhere
                : NoFigures.Misfits,
        };
        if (totals.Reason != NoFigures.None) return totals;

        var spans = left.Select(r => Span(used, r)).ToList();
        var damage = new ValueRange(spans.Min(s => s.Damage.Low), spans.Max(s => s.Damage.High));
        var solo = new ValueRange(spans.Min(s => s.Solo.Low), spans.Max(s => s.Solo.High));
        return totals with
        {
            YourDamage = damage,
            SoloExp = solo,
            DamagePart = new ValueRange(0.2 * solo.Low, 0.2 * solo.High),
            LevelPart = new ValueRange(share - 0.2 * solo.High, share - 0.2 * solo.Low),
            Gain = damage.Low < MinDamageForGain ? null
                : new ValueRange((share + totals.Bonus.Low) / solo.High - 1, (share + totals.Bonus.High) / solo.Low - 1),
        };
    }

    private static void Check(double mobExp, double r)
    {
        if (!(mobExp > 0)) throw new ArgumentOutOfRangeException(nameof(mobExp));
        if (!(r > 0 && r <= 1)) throw new ArgumentOutOfRangeException(nameof(r));
    }

    private static bool Fits(PartyKill kill, double r) =>
        // A bonus means someone shared.
        !(r >= 1 && kill.Bonus > 0) && kill.MobExp.Any(e => Damage(kill.Share, e, r) is not null);

    /// <summary>d from the share before rounding; a share of 1 can have been anything below 1.5.</summary>
    private static (double From, double To) Unclipped(long share, double mobExp, double r)
    {
        var from = share <= 1 ? 0 : share - 0.5;
        return ((from / mobExp - 0.8 * r) / 0.2, ((share + 0.5) / mobExp - 0.8 * r) / 0.2);
    }

    /// <summary>
    /// Kills without your damage all give the floor, and those with only yours all give the top; the rest spread. So when
    /// the lowest or highest amount of a mob stands out from its neighbour, it should be on an edge of the band.
    /// </summary>
    private static FloorSign Floor(IReadOnlyList<PartyKill> known, double r)
    {
        var sign = FloorSign.None;
        foreach (var mob in known.Where(k => k.MobExp.Distinct().Count() == 1 && k.MobExp[0] >= PileMobExp).GroupBy(k => k.MobExp[0]))
        {
            var (low, high) = Band(mob.Key, r);
            var counts = mob.Where(k => k.Share >= low && k.Share <= high).GroupBy(k => k.Share).ToDictionary(g => g.Key, g => g.Count());
            if (counts.Count == 0) continue;
            var (min, max) = (counts.Keys.Min(), counts.Keys.Max());
            // Band's low and high allow for both ways of rounding a half, so an edge can be two amounts.
            if (Pile(min, +1) && !OnEdge(min) || Pile(max, -1) && !OnEdge(max)) return FloorSign.Elsewhere;
            if (Pile(min, +1) && OnFloor(min)) sign = FloorSign.Seen;

            bool Pile(long amount, int next) => counts[amount] >= PileKills
                && counts[amount] >= 4 * (counts.GetValueOrDefault(amount + next) + 1);
            bool OnFloor(long amount) => Damage(amount, mob.Key, r)!.Value.Low <= 0;
            bool OnEdge(long amount) => OnFloor(amount) || Damage(amount, mob.Key, r)!.Value.High >= 1;
        }
        return sign;
    }

    /// <summary>One mob a kill can have been, with your damage in EXP (d × E).</summary>
    /// <param name="Edge">The range reaches d = 0 or 1, which many kills have exactly.</param>
    private readonly record struct Option(long Share, double Exp, double Low, double High, bool Edge);

    private static (ValueRange Damage, ValueRange Solo) Span(IReadOnlyList<PartyKill> kills, double r)
    {
        var options = kills.Select(k => k.MobExp.Distinct()
            .Select(e => (Exp: e, D: Damage(k.Share, e, r)))
            .Where(x => x.D is not null)
            .Select(x => new Option(k.Share, x.Exp, x.D!.Value.Low * x.Exp, x.D.Value.High * x.Exp,
                x.D.Value.Low <= 0 || x.D.Value.High >= 1))
            .ToArray()).ToList();
        return (new ValueRange(Extreme(options, ratio: true, -1), Extreme(options, ratio: true, +1)),
            new ValueRange(Extreme(options, ratio: false, -1), Extreme(options, ratio: false, +1)));
    }

    /// <summary>
    /// The lowest (side −1) or highest (+1) damage: in EXP, or as a part of all mobs' EXP (<paramref name="ratio"/>).
    /// <list type="bullet">
    /// <item>Of two possible mobs, always the one that takes it furthest: which mob gives an amount is no matter of chance.</item>
    /// <item>Kills that can have had none or all of your damage count with the end of their range. Many have exactly 0 or 1,
    /// all rounded the same way, so their errors add up instead of cancelling.</item>
    /// <item>The others' errors do cancel. Kills with the same amount are taken to err alike and the amounts apart from each
    /// other: two standard deviations of that, never more than all kills at the end of their range.</item>
    /// </list>
    /// </summary>
    private static double Extreme(List<Option[]> kills, bool ratio, int side)
    {
        // The highest Σx ÷ ΣE is found by taking the highest x − λE per kill, λ being the ratio so far (Dinkelbach).
        var lambda = 0.0;
        var chosen = new Option[kills.Count];
        for (var round = 0; round < 50; round++)
        {
            for (var i = 0; i < kills.Count; i++)
                chosen[i] = kills[i].Length == 1 ? kills[i][0] : kills[i].MaxBy(o => side * (Value(o) - lambda * o.Exp));
            if (!ratio) break;
            var next = chosen.Sum(Value) / chosen.Sum(o => o.Exp);
            if (Math.Abs(next - lambda) < 1e-12) break;
            lambda = next;
        }

        var variance = chosen.Where(o => !o.Edge).GroupBy(o => (o.Share, o.Exp))
            .Sum(g => Math.Pow(g.Count() * (g.First().High - g.First().Low) / 2, 2) / 3);
        var limit = chosen.Sum(o => side > 0 ? o.High : o.Low);
        var total = chosen.Sum(Value) + side * 2 * Math.Sqrt(variance);
        total = side > 0 ? Math.Min(total, limit) : Math.Max(total, limit);
        return ratio ? total / chosen.Sum(o => o.Exp) : total;

        double Value(Option o) => !o.Edge ? (o.Low + o.High) / 2 : side > 0 ? o.High : o.Low;
    }
}
