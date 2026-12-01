namespace MapleTracker.Core.Tracking;

/// <summary>A monster that lives on a map, with the EXP it gives a solo player (from meowdb, once allowed).</summary>
public sealed record MobInfo(string Name, long Exp);

/// <summary>
/// Kills on one map, by mob when the map's mobs are known.
/// <para><see cref="Mob"/> is null when the mob can't be told (no mob data yet, or party shares that fit
/// several mobs). <see cref="Probable"/>: named from a party share, not from an exact solo amount.
/// <see cref="Estimated"/>: kills whose message was missed, worked out from the status bar.</para>
/// </summary>
public sealed record KillLine(string Map, string? Mob, long Kills, long Exp, bool Probable, bool Estimated = false);

public sealed record KillStats(
    long Seen,
    long EstimatedMissed,
    long Exp,
    long OtherExp,
    double KillsPerHour,
    double? Multiplier,
    bool MobDataAvailable,
    IReadOnlyList<KillLine> Lines,
    IReadOnlyDictionary<string, IReadOnlyDictionary<long, long>> AmountsByMap)
{
    public long Total => Seen + EstimatedMissed;
}

/// <summary>
/// Counts kills from the "You received EXP (+N)" messages: Classic shows one per kill that gave you EXP
/// (in a party also kills by party members on the same map).
/// <list type="bullet">
/// <item>Messages fade quickly and some are missed. The status bar is exact, so EXP on the bar that no
/// message explains (after a few seconds' grace) is turned into estimated kills, using the typical amount
/// per kill on that map. Large unexplained jumps are not kills (quests, events) and are kept apart.</item>
/// <item>The amounts per map are kept, so mobs can be named whenever mob data becomes available, also for
/// kills made before. Without mob data, kills are not grouped.</item>
/// <item>Solo, a mob always gives the same EXP, so an exact match names it. A shared multiplier (an EXP event)
/// is detected. In a party the share varies; a mob is only named when the amount fits just one mob on the map.</item>
/// </list>
/// </summary>
public sealed class KillTracker(TimeProvider? time = null)
{
    public const string UnknownMap = "Unknown map";

    /// <summary>How long bar EXP may wait for its message before it counts as a missed kill.</summary>
    public static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(5);

    /// <summary>How long message EXP may wait for the bar to catch up.</summary>
    public static readonly TimeSpan CreditExpiry = TimeSpan.FromSeconds(20);

    /// <summary>Unexplained bar EXP bigger than this many kills' worth is not from kills.</summary>
    private const int MaxMissedInOneChunk = 4;

    /// <summary>A party member's share stays below the mob's EXP plus party bonus.</summary>
    private const double PartyShareLimit = 1.35;

    private static readonly double[] Multipliers = [1, 1.1, 1.2, 1.25, 1.3, 1.5, 2, 2.5, 3, 4];

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, MapKills> _maps = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(DateTimeOffset At, long Exp, string Map)> _barUnexplained = new();
    private readonly LinkedList<(DateTimeOffset At, long Exp)> _messageCredit = new();

    public long Seen { get; private set; }
    public long EstimatedMissed { get; private set; }
    public long OtherExp { get; private set; }

    /// <summary>One EXP message read from the pickup log: one kill.</summary>
    public void Kill(long exp, string? map)
    {
        if (exp <= 0) return;
        var now = _time.GetUtcNow();
        Settle(now);
        var m = Map(map);
        m.Amounts[exp] = m.Amounts.GetValueOrDefault(exp) + 1;
        Seen++;

        var rest = exp;
        while (rest > 0 && _barUnexplained.First is { } node)
        {
            var take = Math.Min(rest, node.Value.Exp);
            rest -= take;
            if (take == node.Value.Exp) _barUnexplained.RemoveFirst();
            else node.Value = node.Value with { Exp = node.Value.Exp - take };
        }
        if (rest > 0) _messageCredit.AddLast((now, rest));
    }

    /// <summary>EXP the status bar went up by since the last accepted reading.</summary>
    public void BarGain(long exp, string? map)
    {
        if (exp <= 0) return;
        var now = _time.GetUtcNow();
        Settle(now);
        var rest = exp;
        while (rest > 0 && _messageCredit.First is { } node)
        {
            var take = Math.Min(rest, node.Value.Exp);
            rest -= take;
            if (take == node.Value.Exp) _messageCredit.RemoveFirst();
            else node.Value = node.Value with { Exp = node.Value.Exp - take };
        }
        if (rest > 0) _barUnexplained.AddLast((now, rest, MapKey(map)));
    }

    /// <param name="mobsForMap">The mobs on a map, or null when not known (no meowdb data).</param>
    public KillStats Stats(TimeSpan playTime, Func<string, IReadOnlyList<MobInfo>?>? mobsForMap = null)
    {
        Settle(_time.GetUtcNow());
        var lines = new List<KillLine>();
        double? multiplier = null;
        var anyData = false;
        foreach (var (name, m) in _maps)
        {
            var mobs = name == UnknownMap ? null : mobsForMap?.Invoke(name);
            if (mobs is { Count: > 0 })
            {
                anyData = true;
                var (named, k) = Identify(name, m, mobs);
                lines.AddRange(named);
                if (k != 1) multiplier = k;
            }
            else if (m.SeenKills > 0)
            {
                lines.Add(new KillLine(name, null, m.SeenKills, m.SeenExp, false));
            }
            if (m.Missed > 0) lines.Add(new KillLine(name, null, m.Missed, m.MissedExp, false, Estimated: true));
        }

        var total = Seen + EstimatedMissed;
        var hours = playTime.TotalHours;
        return new KillStats(Seen, EstimatedMissed,
            _maps.Values.Sum(m => m.SeenExp + m.MissedExp), OtherExp,
            hours >= 1.0 / 60 ? total / hours : 0, multiplier, anyData,
            MergeLines(lines),
            _maps.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<long, long>)new SortedDictionary<long, long>(kv.Value.Amounts)));
    }

    /// <summary>Lines with the same map, mob and certainty become one; biggest first.</summary>
    private static List<KillLine> MergeLines(List<KillLine> lines) =>
        lines.GroupBy(l => (l.Map, l.Mob, l.Probable, l.Estimated))
            .Select(g => new KillLine(g.Key.Map, g.Key.Mob, g.Sum(l => l.Kills), g.Sum(l => l.Exp), g.Key.Probable, g.Key.Estimated))
            .OrderByDescending(l => l.Kills)
            .ToList();

    /// <summary>
    /// Name the kills on one map. First the multiplier (EXP event) that makes the most kills match a mob's
    /// EXP exactly; those are solo kills. The rest are party shares, named only when just one mob fits.
    /// </summary>
    private static (List<KillLine> Lines, double Multiplier) Identify(string map, MapKills m, IReadOnlyList<MobInfo> mobs)
    {
        var best = 1.0;
        long bestExact = 0;
        foreach (var k in Multipliers)
        {
            var exact = m.Amounts.Where(a => ExactMob(a.Key, mobs, k) is not null).Sum(a => a.Value);
            if (exact > bestExact)
            {
                best = k;
                bestExact = exact;
            }
        }

        var lines = new List<KillLine>();
        foreach (var (amount, count) in m.Amounts)
        {
            if (ExactMob(amount, mobs, best) is { } exact)
            {
                lines.Add(new KillLine(map, exact.Name, count, amount * count, false));
                continue;
            }
            var fits = mobs.Where(x => amount <= x.Exp * best * PartyShareLimit).ToList();
            var mob = fits.Count == 1 ? fits[0].Name : mobs.Count == 1 ? mobs[0].Name : null;
            lines.Add(new KillLine(map, mob, count, amount * count, mob is not null));
        }
        return (lines, best);
    }

    private static MobInfo? ExactMob(long amount, IReadOnlyList<MobInfo> mobs, double k)
    {
        MobInfo? found = null;
        foreach (var mob in mobs)
        {
            var scaled = mob.Exp * k;
            if (amount != (long)Math.Floor(scaled) && amount != (long)Math.Round(scaled)) continue;
            if (found is not null && found.Exp != mob.Exp) return null; // two mobs give the same EXP: can't tell
            found = mob;
        }
        return found;
    }

    private void Settle(DateTimeOffset now)
    {
        while (_messageCredit.First is { } c && now - c.Value.At > CreditExpiry) _messageCredit.RemoveFirst();

        while (_barUnexplained.First is { } node && now - node.Value.At > SettleDelay)
        {
            _barUnexplained.RemoveFirst();
            var (_, exp, mapName) = node.Value;
            var m = _maps.GetValueOrDefault(mapName);
            if (m is null || m.Amounts.Count == 0 || exp > m.Amounts.Keys.Max() * MaxMissedInOneChunk ||
                exp * 2 < m.Amounts.Keys.Min())
            {
                OtherExp += exp; // quest, event, or rounding at a level-up: not kills
                continue;
            }
            var missed = Math.Max(1, (long)Math.Round(exp / (double)m.Typical));
            m.Missed += missed;
            m.MissedExp += exp;
            EstimatedMissed += missed;
        }
    }

    private static string MapKey(string? map) => string.IsNullOrWhiteSpace(map) ? UnknownMap : map.Trim();

    private MapKills Map(string? map)
    {
        var key = MapKey(map);
        if (!_maps.TryGetValue(key, out var m)) _maps[key] = m = new MapKills();
        return m;
    }

    private sealed class MapKills
    {
        public readonly Dictionary<long, long> Amounts = new();
        public long Missed, MissedExp;
        public long SeenKills => Amounts.Values.Sum();
        public long SeenExp => Amounts.Sum(a => a.Key * a.Value);

        /// <summary>The amount per kill seen most often (median by count).</summary>
        public long Typical
        {
            get
            {
                var half = (SeenKills + 1) / 2;
                long run = 0;
                foreach (var (amount, count) in Amounts.OrderBy(a => a.Key))
                    if ((run += count) >= half) return amount;
                return Amounts.Keys.Max();
            }
        }
    }
}
