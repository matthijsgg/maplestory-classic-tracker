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
public sealed record PartyKill(long Share, long? Bonus, IReadOnlyList<double> MobExp)
{
    /// <summary>Every r it can have had, when that is known per kill (<see cref="PartyStretch"/>): someone may have been AFK just then.</summary>
    public IReadOnlyList<double>? R { get; init; }
}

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

    /// <summary>See <see cref="InsideLimits"/>.</summary>
    private const double MinSpread = 0.1;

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
    /// dropped, and the ranges span the rest. When every kill has its own r (<see cref="PartyKill.R"/>), those are used instead.
    /// The margin holds about 95% of the time, not always: see <see cref="Extreme"/>.
    /// </summary>
    public static PartyTotals Totals(IReadOnlyList<PartyKill> kills, IReadOnlyList<double> rs)
    {
        ArgumentOutOfRangeException.ThrowIfZero(rs.Count, nameof(rs));
        var known = kills.Where(k => k.MobExp.Count > 0).ToList();
        var own = known.Count > 0 && known.All(k => k.R is not null);
        var fitting = rs.Distinct().Where(r => known.Count(k => !Fits(k, r)) <= MaxMisfits * known.Count).ToList();
        var left = fitting.Where(r => Floor(known, r) != FloorSign.Elsewhere).ToList();
        var ownMisfits = own ? known.Count(k => !k.R!.Any(r => Fits(k, r))) : 0;
        // One set of kills for every r, so that the parts add up.
        var used = own ? ownMisfits > MaxMisfits * known.Count ? [] : known.Where(k => k.R!.Any(r => Fits(k, r))).ToList()
            : left.Count == 0 ? [] : known.Where(k => left.All(r => Fits(k, r))).ToList();

        var share = used.Sum(k => k.Share);
        var bonus = (double)used.Sum(k => k.Bonus ?? 0);
        var unread = used.Where(k => k.Bonus is null).Sum(k => Math.Max(1, Math.Ceiling(k.Share * HighestBonus)));
        var totals = new PartyTotals
        {
            Kills = kills.Count,
            Used = used.Count,
            Unnamed = kills.Count - known.Count,
            Misfits = own ? ownMisfits : left.Count > 0 ? known.Count - used.Count : rs.Min(r => known.Count(k => !Fits(k, r))),
            Share = share,
            Bonus = new ValueRange(bonus, bonus + unread),
            LeftOutExp = kills.Sum(k => k.Share + (k.Bonus ?? 0)) - share - (long)bonus,
            Reason = known.Count == 0 ? NoFigures.NoKnownKills
                : used.Count > 0 ? NoFigures.None
                : !own && fitting.Count > 0 && left.Count == 0 ? NoFigures.FloorElsewhere
                : NoFigures.Misfits,
        };
        if (totals.Reason != NoFigures.None) return totals;

        var spans = own ? [Span(used, null)] : left.Select(r => Span(used, r)).ToList();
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

    /// <summary>One mob and r a kill can have had, with your damage in EXP (d × E).</summary>
    /// <param name="Edge">The range reaches d = 0 or 1, which many kills have exactly.</param>
    private readonly record struct Option(double Exp, double Low, double High, bool Edge)
    {
        public double Value(int side) => !Edge ? (Low + High) / 2 : side > 0 ? High : Low;
    }

    /// <summary>Kills with the same amount that can have been the same.</summary>
    private sealed record Group(long Share, int Kills, Option[] Edges, Option[] Inside);

    private static (ValueRange Damage, ValueRange Solo) Span(IReadOnlyList<PartyKill> kills, double? r)
    {
        var groups = kills.GroupBy(k => (k.Share, Mobs: string.Join(",", k.MobExp), Rs: r is null ? string.Join(",", k.R!) : "")).Select(g =>
        {
            var first = g.First();
            var options = first.MobExp.Distinct().SelectMany(e => (r is { } one ? [one] : first.R!).Select(x => (Exp: e, D: Damage(first.Share, e, x))))
                .Where(x => x.D is not null)
                .Select(x => new Option(x.Exp, x.D!.Value.Low * x.Exp, x.D.Value.High * x.Exp, x.D.Value.Low <= 0 || x.D.Value.High >= 1))
                .Distinct().ToList();
            return new Group(first.Share, g.Count(), options.Where(o => o.Edge).ToArray(), options.Where(o => !o.Edge).ToArray());
        }).ToList();
        var limits = InsideLimits(groups);
        return (new ValueRange(Extreme(groups, limits, ratio: true, -1), Extreme(groups, limits, ratio: true, +1)),
            new ValueRange(Extreme(groups, limits, ratio: false, -1), Extreme(groups, limits, ratio: false, +1)));
    }

    /// <summary>
    /// How many kills of an amount can at most have been inside a band (neither none nor all of your damage), when another mob or
    /// r puts the amount on an edge. Kills on an edge pile up on one amount; the others spread, so about as many of them must have given the
    /// amounts beside it. Assumed is that your part of the damage, when not all or nothing, varies from kill to kill by about
    /// <see cref="MinSpread"/>; if it were the same within 0.02 on every kill, the margin could be too small.
    /// Mobs with so little EXP that the spread can still be one amount have no limit.
    /// </summary>
    private static Dictionary<long, int> InsideLimits(List<Group> groups)
    {
        var counts = groups.GroupBy(g => g.Share).ToDictionary(g => g.Key, g => g.Sum(x => x.Kills));
        var limits = new Dictionary<long, int>();
        foreach (var at in groups.GroupBy(g => g.Share))
        {
            var inside = at.SelectMany(g => g.Inside).ToList();
            if (inside.Count == 0) continue;
            // So many amounts wide are kills spread evenly over MinSpread. One amount holds 1 of those at most, those beside it the rest.
            var width = 0.2 * MinSpread * inside.Min(o => o.Exp);
            if (width < 1.2) continue;
            var factor = Math.Max(1, 1 / (width - 1));
            var beside = counts.GetValueOrDefault(at.Key - 1) + counts.GetValueOrDefault(at.Key + 1);
            // Two standard deviations for chance, in the kills beside it and in its own.
            limits[at.Key] = (int)(factor * beside + 2 * Math.Sqrt(factor * factor * beside + factor * beside + 1));
        }
        return limits;
    }

    /// <summary>
    /// The lowest (side −1) or highest (+1) damage: in EXP, or as a part of all mobs' EXP (<paramref name="ratio"/>).
    /// <list type="bullet">
    /// <item>Of the possible mobs and r, always those that take it furthest: which mob gives an amount is no matter of chance.
    /// Only a pile of kills is not taken for something kills can't pile up on (<see cref="InsideLimits"/>).</item>
    /// <item>Kills that can have had none or all of your damage count with the end of their range. Many have exactly 0 or 1,
    /// all rounded the same way, so their errors add up instead of cancelling.</item>
    /// <item>The others' errors do cancel. Kills with the same amount are taken to err alike and the amounts apart from each
    /// other: two standard deviations of that, never more than all kills at the end of their range.</item>
    /// </list>
    /// </summary>
    private static double Extreme(List<Group> groups, Dictionary<long, int> limits, bool ratio, int side)
    {
        // The highest Σx ÷ ΣE is found by taking the highest x − λE per kill, λ being the ratio so far (Dinkelbach).
        var lambda = 0.0;
        var chosen = new List<(long Share, Option Option, int Kills)>();
        for (var round = 0; round < 50; round++)
        {
            chosen.Clear();
            // What a choice adds.
            double Worth(Option o) => side * (o.Value(side) - lambda * o.Exp);
            foreach (var at in groups.GroupBy(g => g.Share))
            {
                var room = limits.GetValueOrDefault(at.Key, int.MaxValue) - at.Where(g => g.Edges.Length == 0).Sum(g => g.Kills);
                foreach (var g in at.OrderByDescending(g => g.Edges.Length == 0 || g.Inside.Length == 0 ? 0 : g.Inside.Max(Worth) - g.Edges.Max(Worth)))
                {
                    var inside = g.Edges.Length == 0 ? g.Kills
                        : g.Inside.Length == 0 || g.Inside.Max(Worth) <= g.Edges.Max(Worth) ? 0
                        : Math.Clamp(room, 0, g.Kills);
                    if (g.Edges.Length > 0) room -= inside; // the others are taken off already
                    if (inside > 0) chosen.Add((g.Share, g.Inside.MaxBy(Worth), inside));
                    if (inside < g.Kills) chosen.Add((g.Share, g.Edges.MaxBy(Worth), g.Kills - inside));
                }
            }
            if (!ratio) break;
            var next = chosen.Sum(c => c.Kills * c.Option.Value(side)) / chosen.Sum(c => c.Kills * c.Option.Exp);
            if (Math.Abs(next - lambda) < 1e-12) break;
            lambda = next;
        }

        var variance = chosen.Where(c => !c.Option.Edge).GroupBy(c => (c.Share, c.Option))
            .Sum(g => Math.Pow(g.Sum(c => c.Kills) * (g.Key.Option.High - g.Key.Option.Low) / 2, 2) / 3);
        var limit = chosen.Sum(c => c.Kills * (side > 0 ? c.Option.High : c.Option.Low));
        var total = chosen.Sum(c => c.Kills * c.Option.Value(side)) + side * 2 * Math.Sqrt(variance);
        total = side > 0 ? Math.Min(total, limit) : Math.Max(total, limit);
        return ratio ? total / chosen.Sum(c => c.Kills * c.Option.Exp) : total;
    }
}
