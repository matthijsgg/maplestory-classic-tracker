using MapleTracker.Core.Party;

namespace MapleTracker.Core.Tracking;

/// <summary>
/// Names the kills on one map from the mobs that live there (docs/PARTY-EXP-PLAN.md, 3.4).
/// <list type="bullet">
/// <item>The multiplier (EXP event) is the one that makes the most non-shared kills match a mob's EXP exactly.</item>
/// <item>Non-shared kills that match exactly are named for sure. Others (shared damage with someone outside the
/// party lowers the EXP) can only be lower than the mob's EXP: named "≈" when one or two mobs fit.</item>
/// <item>Shared kills, per party episode: with r = your level / the eligible members' levels, mob X gives a share in
/// the band round(E·0.8r) … round(E·(0.8r + 0.2)). Kills where you did no damage all give the bottom, the floor,
/// so floors repeat, and two mobs' floors are in the ratio of their EXP. r is the value whose floors and bands
/// explain the episode's amounts best; without enough kills (or no good fit) the bands are the widest, 1 … E.
/// Once a party member's kill (a yellow EXP line) has been read in the episode, only those can be floors: a kill
/// you made took your damage, so it is above the floor. (A party member's repeated amount is not always a floor: with
/// small shares, kills where you did some damage repeat too.)
/// Shares under <see cref="SmallShare"/> EXP are named against bands one EXP wider at each end: rounding moves such small
/// bands' edges by a whole EXP (a party of 4 or more gives shares of a few EXP).
/// With every lit member's level known (<see cref="PartyLevels"/>) r isn't estimated: every set of them can have been
/// eligible, and a mob fits when it does with any. Kills no set explains (a level is wrong) are named from the estimate.
/// A kill is named when one mob's band holds it, "X or Y" for two, else not at all. Never one picked at random.</item>
/// </list>
/// </summary>
internal static class PartyNaming
{
    /// <summary>An episode needs this many kills before r is estimated.</summary>
    public const int MinEpisodeKills = 10;

    /// <summary>An amount seen this often in an episode is taken as a floor.</summary>
    public const int FloorRepeats = 3;

    /// <summary>Shares below this are rounded too much to say anything about r: an episode with many is left unnamed.</summary>
    public const long MinFloor = 3;

    /// <summary>Shares below this are named with a band one EXP wider at each end (rounding).</summary>
    public const long SmallShare = 4;

    /// <summary>Shares below this round the bonus too much to read its percentage from.</summary>
    public const long MinShareForRatio = 20;

    /// <summary>The share of the episode's kills r's bands must explain.</summary>
    private const double MinExplained = 0.9;

    private static readonly double[] Multipliers = [1, 1.1, 1.2, 1.25, 1.3, 1.5, 2, 2.5, 3, 4];

    /// <returns>Per kill (same order): the mob, or null, and whether it is only probable; and the multiplier.</returns>
    public static (List<(string? Mob, bool Probable)> Names, double Multiplier) Identify(
        IReadOnlyList<KillRecord> kills, IReadOnlyList<MobInfo> mobs)
    {
        var notShared = kills.Where(k => k.Regime != KillRegime.Shared).GroupBy(k => k.Amount)
            .ToDictionary(g => g.Key, g => g.Count());
        var (best, _) = BestMultiplier(notShared, mobs);

        var names = new (string? Mob, bool Probable)[kills.Count];
        for (var i = 0; i < kills.Count; i++)
        {
            var k = kills[i];
            if (k.Regime == KillRegime.Shared) continue;
            if (ExactMob(k.Amount, mobs, best) is { } exact)
            {
                names[i] = (exact, false);
                continue;
            }
            // Lowered by someone outside the party: at most the mob's EXP.
            var mob = Fitting(mobs.Where(m => k.Amount <= RoundHalfUp(m.Exp * best)).ToList());
            names[i] = (mob, mob is not null);
        }

        foreach (var episode in Enumerable.Range(0, kills.Count).Where(i => kills[i].Regime == KillRegime.Shared)
                     .GroupBy(i => kills[i].Episode))
        {
            var indexes = episode.ToList();
            var levels = kills[indexes[0]].Levels; // the same for the whole episode
            if (levels is not null)
            {
                indexes = NameByLevels(indexes, levels);
                if (indexes.Count == 0) continue;
            }
            var partners = indexes.Where(i => kills[i].Partner).Select(i => kills[i].Amount).ToHashSet();
            var rs = PlausibleR(indexes.Select(i => kills[i].Amount).ToList(), mobs, best, partners.Count > 0 ? partners : null);
            foreach (var i in indexes)
            {
                // A mob fits when its band holds the amount for any r the amounts allow.
                var amount = kills[i].Amount;
                var slack = amount < SmallShare ? 1 : 0;
                var fits = rs.Count == 0
                    ? mobs.Where(m => InBand(amount, m.Exp * best, null)).ToList()
                    : mobs.Where(m => rs.Any(r => InBand(amount, m.Exp * best, r, slack))).ToList();
                var mob = Fitting(fits);
                names[i] = (mob, mob is not null);
            }
        }
        return (names.ToList(), best);

        // Names the kills the levels explain; returns the others.
        List<int> NameByLevels(List<int> indexes, PartyLevels levels)
        {
            var sets = levels.Eligible(indexes.Select(i => kills[i].Amount).ToList(), mobs.Select(m => m.Exp * best).ToList(), levelled: true);
            var byAmount = indexes.Select(i => kills[i].Amount).Distinct()
                .ToDictionary(a => a, a => mobs.Where(m => levels.CanGive(a, m.Exp * best)).ToList());
            var rest = new List<int>();
            foreach (var (i, set) in indexes.Zip(sets))
            {
                if (set == 0 || byAmount[kills[i].Amount].Count == 0)
                {
                    rest.Add(i);
                    continue;
                }
                var mob = Fitting(byAmount[kills[i].Amount]);
                names[i] = (mob, mob is not null);
            }
            return rest;
        }
    }

    /// <summary>
    /// The multiplier (EXP event) under which the most of these kills (amount → count) give a mob's EXP exactly, and
    /// how many do. 1 and 0 when none does.
    /// </summary>
    public static (double Multiplier, long Exact) BestMultiplier(IReadOnlyDictionary<long, int> amounts, IReadOnlyList<MobInfo> mobs)
    {
        var best = 1.0;
        long bestExact = 0;
        foreach (var x in Multipliers)
        {
            var exact = amounts.Where(a => ExactMob(a.Key, mobs, x) is not null).Sum(a => (long)a.Value);
            if (exact > bestExact)
            {
                best = x;
                bestExact = exact;
            }
        }
        return (best, bestExact);
    }

    /// <summary>One mob: its name. Two: "X or Y". Otherwise none. Mobs with the same name count once.</summary>
    private static string? Fitting(List<MobInfo> fits)
    {
        var distinct = fits.Select(m => m.Name).Distinct().ToList();
        return distinct.Count switch
        {
            1 => distinct[0],
            2 => $"{distinct[0]} or {distinct[1]}",
            _ => null,
        };
    }

    /// <summary>The share band of a mob giving <paramref name="exp"/> (multiplier applied), for r; the widest when r is null.</summary>
    public static (long Low, long High) Band(double exp, double? r) => r is { } rr
        ? (Math.Max(1, RoundHalfUp(exp * 0.8 * rr)), Math.Max(1, RoundHalfUp(exp * (0.8 * rr + 0.2))))
        : (1, Math.Max(1, RoundHalfUp(exp)));

    private static bool InBand(long amount, double exp, double? r, int slack = 0)
    {
        var (low, high) = Band(exp, r);
        return amount >= low - slack && amount <= high + slack;
    }

    /// <summary>
    /// The values of r that fit one episode: candidates from each repeated amount taken as some mob's floor, scored by
    /// how many kills the bands explain plus how many sit exactly on a floor. Small shares leave r loosely fixed
    /// (r = 0.50 and 0.55 can both fit), so every candidate scoring close to the best is kept, and a kill is only named
    /// for what all of them agree on. Empty when there are too few kills or no r explains at least
    /// <see cref="MinExplained"/> of them, or the shares are mostly tiny: then the bands are the widest.
    /// </summary>
    /// <param name="floorsFrom">The amounts of party members' kills, when any were read: only those can be floors.</param>
    public static IReadOnlyList<double> PlausibleR(IReadOnlyList<long> amounts, IReadOnlyList<MobInfo> mobs, double multiplier,
        IReadOnlySet<long>? floorsFrom = null)
    {
        if (amounts.Count < MinEpisodeKills) return [];
        var counts = amounts.GroupBy(a => a).ToDictionary(g => g.Key, g => g.Count());
        // Shares of 1 or 2 EXP are rounded too much to tell mobs' floors apart (1 is every small mob's floor).
        if (amounts.Count(a => a < MinFloor) >= 0.2 * amounts.Count) return [];
        bool CanBeFloor(long amount) => floorsFrom is null || floorsFrom.Contains(amount);
        var repeated = counts.Where(c => c.Value >= FloorRepeats && CanBeFloor(c.Key)).Select(c => c.Key).ToList();
        if (repeated.Count == 0) return [];

        var scored = new List<(double R, double Score)>();
        foreach (var floor in repeated)
        foreach (var mob in mobs)
        {
            var exp = mob.Exp * multiplier;
            // Rounding leaves r a range: try a few points across it.
            for (var d = -0.45; d <= 0.45 + 1e-9; d += 0.15)
            {
                var r = (floor + d) / (0.8 * exp);
                if (r <= 0 || r > 1) continue;
                var (explained, onFloor) = (0, 0);
                foreach (var (amount, n) in counts)
                {
                    var inBand = false;
                    var isFloor = false;
                    foreach (var m in mobs)
                    {
                        var (low, high) = Band(m.Exp * multiplier, r);
                        if (amount < low || amount > high) continue;
                        inBand = true;
                        if (amount == low) isFloor = true;
                    }
                    if (inBand) explained += n;
                    if (isFloor && n >= FloorRepeats && CanBeFloor(amount)) onFloor += n;
                }
                if (explained >= MinExplained * amounts.Count) scored.Add((r, explained + onFloor));
            }
        }
        if (scored.Count == 0) return [];
        var best = scored.Max(x => x.Score);
        var slack = Math.Max(2, PlausibleSlack * amounts.Count);
        return scored.Where(x => x.Score >= best - slack).Select(x => x.R).Distinct().Order().ToList();
    }

    /// <summary>Candidates for r scoring within this share of the episode's kills of the best are kept.</summary>
    private const double PlausibleSlack = 0.2;

    /// <summary>
    /// The mob that gives exactly this EXP. Mobs that give the same EXP can't be told apart: "X or Y", always in the same
    /// order (Lupin and Fire Boar both give 56 on Warrior's Rocky Mountain). Null when none does, or mobs of different EXP
    /// round to it.
    /// </summary>
    public static string? ExactMob(long amount, IReadOnlyList<MobInfo> mobs, double k)
    {
        var found = new List<MobInfo>();
        foreach (var mob in mobs)
        {
            var scaled = mob.Exp * k;
            // The game rounds halves up (7.5 → 8); some versions drop the fraction instead.
            if (amount != (long)Math.Floor(scaled) && amount != RoundHalfUp(scaled)) continue;
            if (found.Count > 0 && found[0].Exp != mob.Exp) return null;
            found.Add(mob);
        }
        return found.Count == 0 ? null : JoinNames(found.Select(m => m.Name));
    }

    private const string Or = " or ";

    private static string JoinNames(IEnumerable<string> names) =>
        string.Join(Or, names.Distinct().Order(StringComparer.Ordinal));

    /// <summary>The mobs a name stands for: "X or Y" is two.</summary>
    public static string[] MobsIn(string name) => name.Split(Or);

    public static long RoundHalfUp(double value) => (long)Math.Round(value, MidpointRounding.AwayFromZero);
}
