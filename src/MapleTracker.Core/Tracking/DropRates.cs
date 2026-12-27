using MapleTracker.Core.GameData;

namespace MapleTracker.Core.Tracking;

/// <summary>How often one monster dropped one item, from the stretches counted.</summary>
/// <param name="Drops">Times it dropped, worked out for this monster: not a whole number when <paramref name="Shared"/>.</param>
/// <param name="Rate">Pickups per kill (0.05: 1 in 20).</param>
/// <param name="Low">The rate is most likely (95%) between this and <paramref name="High"/>.</param>
/// <param name="Shared">
/// Some of the drops may have come from another monster killed in the same stretch: the rate is an estimate from how the
/// mix of kills differed between stretches.
/// </param>
public sealed record DropRate(string Item, double Drops, double Rate, double Low, double High, bool Shared);

/// <param name="Kills">The kills counted.</param>
/// <param name="Drops">Most often first.</param>
public sealed record MonsterDropRates(string Mob, double Kills, IReadOnlyList<DropRate> Drops);

/// <param name="PartyKills">Kills left out because they were made in a party, or that can't be told.</param>
/// <param name="UnclearKills">Kills left out because the monster of too many kills around them wasn't known.</param>
public sealed record DropRateResult(IReadOnlyList<MonsterDropRates> Monsters, long PartyKills, long UnclearKills);

/// <summary>
/// Drop rates per monster from <see cref="DropStretch"/>es, one player's or many players' together.
/// <para>
/// The game never says which monster dropped an item, only that you picked it up. So per item:
/// <list type="number">
/// <item>Which monsters can drop it: the one it is named after ("Wild Boar Tooth"), else those the drop table lists and
/// those seen dropping it where nothing else was killed, else every monster killed when it dropped.</item>
/// <item>When only one of those was killed in a stretch, its drops there are that monster's.</item>
/// <item>Otherwise the drops are divided. Each stretch has another mix of kills, so the rates under which all the counts
/// are the most likely can be worked out (expectation–maximisation for Poisson counts). When the mix hardly differs,
/// nothing can tell the monsters apart, and the range (<see cref="DropRate.Low"/>–<see cref="DropRate.High"/>) is wide.</item>
/// </list>
/// </para>
/// Monsters that give the same EXP can't be told apart: where they live together, their kills count as one monster,
/// "X or Y", with the rate of the two together.
/// These are rates of what was <em>picked up</em>: what is left lying counts as not dropped, so only
/// <see cref="DropStretch.FullLoot"/> stretches give the true rates. Party stretches are left
/// out, because others pick drops up too.
/// </summary>
public static class DropRates
{
    /// <summary>The item name meso drops are listed under.</summary>
    public const string Mesos = "Mesos";

    /// <summary>A stretch is left out when the monster of more than this share of its kills isn't known.</summary>
    public const double MaxUnnamed = 0.25;

    /// <summary>Pickups in stretches with one monster needed to take it as dropping an item the table doesn't list for it.</summary>
    public const int SeenAloneToKnow = 2;

    private const double Z = 1.96; // 95%
    private const int MaxRounds = 500;

    /// <summary>A stretch an item dropped in: which monsters (by index) were killed how often, and how often it dropped.</summary>
    private sealed record Seen(int[] Mobs, double[] Kills, long Count)
    {
        public double Expected(double[] rate)
        {
            var sum = 0.0;
            for (var i = 0; i < Mobs.Length; i++) sum += Kills[i] * rate[Mobs[i]];
            return sum;
        }
    }

    private sealed record Stretch(Dictionary<string, double> Kills, Dictionary<string, long> Drops);

    /// <param name="vocabulary">The game data's item names; null when not loaded: then only the kills tell.</param>
    /// <param name="table">What monsters drop; null: <see cref="DropTable.BuiltIn"/>.</param>
    public static DropRateResult Build(IEnumerable<DropStretch> stretches, DropVocabulary? vocabulary = null, DropTable? table = null)
    {
        table ??= DropTable.BuiltIn;
        long party = 0, unclear = 0;
        var used = new List<Stretch>();
        var spelling = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // items' names, as first seen
        foreach (var s in stretches.Where(s => s.Version == DropStretch.CurrentVersion).DistinctBy(s => s.Id))
        {
            var named = s.Kills.Values.Sum();
            if (named <= 0) continue;
            if (s.Party != DropStretch.Solo)
            {
                party += s.KillsRead;
                continue;
            }
            if (s.UnnamedKills > MaxUnnamed * s.KillsRead)
            {
                unclear += s.KillsRead;
                continue;
            }
            // The few unnamed kills are most likely of the same monsters, in the same mix.
            var scale = s.KillsRead / (double)named;
            var drops = s.Drops.Where(d => d.Times > 0).GroupBy(d => d.Item, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Sum(d => d.Times), StringComparer.OrdinalIgnoreCase);
            if (s.MesoDrops > 0) drops[Mesos] = s.MesoDrops;
            foreach (var item in drops.Keys) spelling.TryAdd(item, item);
            used.Add(new Stretch(s.Kills.Where(k => k.Value > 0).ToDictionary(k => k.Key, k => k.Value * scale), drops));
        }

        var kills = used.SelectMany(s => s.Kills).GroupBy(k => k.Key).ToDictionary(g => g.Key, g => g.Sum(k => k.Value));
        var rates = kills.Keys.ToDictionary(m => m, _ => new List<DropRate>());
        foreach (var item in spelling.Values)
            foreach (var (mob, rate) in ForItem(item, used, kills, vocabulary, table))
                rates[mob].Add(rate);

        return new DropRateResult(
            kills.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.Ordinal)
                .Select(k => new MonsterDropRates(k.Key, k.Value,
                    rates[k.Key].OrderByDescending(r => r.Rate).ThenBy(r => r.Item, StringComparer.OrdinalIgnoreCase).ToList()))
                .ToList(),
            party, unclear);
    }

    private static IEnumerable<(string Mob, DropRate Rate)> ForItem(string item, List<Stretch> stretches,
        Dictionary<string, double> kills, DropVocabulary? vocabulary, DropTable table)
    {
        var mobs = Droppers(item, stretches, kills.Keys, vocabulary, table);
        if (mobs.Count == 0) yield break;

        // The stretches it dropped in: the kills of the monsters it can be from, and how often it dropped.
        var seen = stretches.Where(s => s.Drops.ContainsKey(item)).Select(s =>
        {
            var there = Enumerable.Range(0, mobs.Count).Where(m => s.Kills.ContainsKey(mobs[m])).ToArray();
            return new Seen(there, there.Select(m => s.Kills[mobs[m]]).ToArray(), s.Drops[item]);
        }).Where(s => s.Mobs.Length > 0).ToList();
        var total = mobs.Select(m => kills[m]).ToArray();

        // Each monster's drops for sure, and those it may share with others.
        var alone = new double[mobs.Count];
        var maybe = new double[mobs.Count];
        foreach (var s in seen)
        {
            var from = s.Mobs.Length == 1 ? alone : maybe;
            foreach (var m in s.Mobs) from[m] += s.Count;
        }

        var rate = Solve(seen, total);
        var error = maybe.Any(x => x > 0) ? StandardErrors(seen, rate) : null;
        for (var m = 0; m < mobs.Count; m++)
        {
            var drops = rate[m] * total[m];
            if (alone[m] == 0 && drops < 0.5) continue; // the others explain every one of them
            // It can't be less than its own for sure, nor more than everything it may have dropped.
            var low = PoissonLow(alone[m]) / total[m];
            var high = PoissonHigh(alone[m] + maybe[m]) / total[m];
            if (maybe[m] > 0 && error?[m] is { } e)
            {
                low = Math.Max(low, rate[m] - Z * e);
                high = Math.Min(high, rate[m] + Z * e);
            }
            yield return (mobs[m], new DropRate(item, drops, rate[m], Math.Min(low, rate[m]), Math.Max(high, rate[m]), maybe[m] > 0));
        }
    }

    /// <summary>The monsters killed that can drop the item (see the class summary).</summary>
    private static List<string> Droppers(string item, List<Stretch> stretches, IReadOnlyCollection<string> killed,
        DropVocabulary? vocabulary, DropTable table)
    {
        var dropped = stretches.Where(s => s.Drops.ContainsKey(item)).ToList();
        if (item != Mesos)
        {
            if (vocabulary?.NamedAfter(item) is { } owner && killed.Where(m => PartyNaming.MobsIn(m).Any(x => DropVocabulary.Key(x) == owner)).ToList() is { Count: > 0 } own)
                return own;
            var known = killed.Where(m => PartyNaming.MobsIn(m).Any(x => table.DropsOf(x)?.Contains(item) == true)).ToHashSet();
            if (known.Count > 0) known.UnionWith(dropped.Where(s => s.Kills.Count == 1).GroupBy(s => s.Kills.Keys.Single())
                .Where(g => g.Sum(s => s.Drops[item]) >= SeenAloneToKnow).Select(g => g.Key));
            // Dropped where none of those was killed: the table misses something, so any monster there may drop it.
            foreach (var s in dropped.Where(s => !s.Kills.Keys.Any(known.Contains)).ToList()) known.UnionWith(s.Kills.Keys);
            return known.Order(StringComparer.Ordinal).ToList();
        }
        return dropped.SelectMany(s => s.Kills.Keys).Distinct().Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The rates per kill that make the counts most likely. Stretches without the item count through
    /// <paramref name="total"/>, every kill of each monster.
    /// </summary>
    private static double[] Solve(List<Seen> seen, double[] total)
    {
        var n = total.Length;
        var rate = Enumerable.Repeat(seen.Sum(s => s.Count) / total.Sum(), n).ToArray();
        for (var round = 0; round < MaxRounds; round++)
        {
            var drops = new double[n];
            foreach (var s in seen)
            {
                var expected = s.Expected(rate);
                if (expected <= 0) continue;
                for (var i = 0; i < s.Mobs.Length; i++) drops[s.Mobs[i]] += s.Count * s.Kills[i] * rate[s.Mobs[i]] / expected;
            }
            var moved = 0.0;
            for (var m = 0; m < n; m++)
            {
                var next = drops[m] / total[m];
                moved = Math.Max(moved, Math.Abs(next - rate[m]) * total[m]);
                rate[m] = next;
            }
            if (moved < 1e-4) break;
        }
        return rate;
    }

    /// <summary>
    /// How far each rate may be off, from the curvature of the likelihood. Null when the kills' mix never differed
    /// enough to tell the monsters apart.
    /// </summary>
    private static double?[]? StandardErrors(List<Seen> seen, double[] rate)
    {
        var n = rate.Length;
        var a = new double[n, 2 * n]; // the information matrix, with the unit matrix beside it to invert it
        for (var i = 0; i < n; i++) a[i, n + i] = 1;
        foreach (var s in seen)
        {
            var expected = s.Expected(rate);
            if (expected <= 0) continue;
            for (var i = 0; i < s.Mobs.Length; i++)
                for (var j = 0; j < s.Mobs.Length; j++)
                    a[s.Mobs[i], s.Mobs[j]] += s.Count * s.Kills[i] * s.Kills[j] / (expected * expected);
        }
        var size = Enumerable.Range(0, n).Max(i => a[i, i]);
        for (var c = 0; c < n; c++)
        {
            var pivot = Enumerable.Range(c, n - c).MaxBy(r => Math.Abs(a[r, c]));
            if (Math.Abs(a[pivot, c]) <= 1e-9 * size) return null;
            for (var j = 0; j < 2 * n; j++) (a[c, j], a[pivot, j]) = (a[pivot, j], a[c, j]);
            var p = a[c, c];
            for (var j = 0; j < 2 * n; j++) a[c, j] /= p;
            for (var r = 0; r < n; r++)
            {
                if (r == c || a[r, c] == 0) continue;
                var f = a[r, c];
                for (var j = 0; j < 2 * n; j++) a[r, j] -= f * a[c, j];
            }
        }
        return Enumerable.Range(0, n).Select(i => a[i, n + i] > 0 ? Math.Sqrt(a[i, n + i]) : (double?)null).ToArray();
    }

    // The true mean behind a count, 95% (Byar's approximation).
    private static double PoissonLow(double n) => n <= 0 ? 0 : n * Math.Pow(Math.Max(0, 1 - 1 / (9 * n) - Z / (3 * Math.Sqrt(n))), 3);

    private static double PoissonHigh(double n) => (n + 1) * Math.Pow(1 - 1 / (9 * (n + 1)) + Z / (3 * Math.Sqrt(n + 1)), 3);
}
