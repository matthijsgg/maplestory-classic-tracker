using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Party;

/// <summary>
/// A run of party kills on one map with the same people, levels and eligible members: what <see cref="PartyShare.Totals(IReadOnlyList{PartyKill}, IReadOnlyList{double})"/>
/// takes. It ends when someone joins, leaves, levels or goes AFK, or when you level. Only made when every level is known.
/// <para>Holds other players' ids and levels: for the screen and the roster, never for sessions.jsonl, logs or exports.</para>
/// </summary>
public sealed class PartyStretch
{
    public required string Map { get; init; }
    public required DateTimeOffset From { get; init; }
    public required DateTimeOffset To { get; init; }
    public required int YourLevel { get; init; }

    /// <summary>The other members on the map.</summary>
    public required IReadOnlyList<PartyMemberState> Lit { get; init; }

    /// <summary>The kills, each with every mob it can have been.</summary>
    public required IReadOnlyList<PartyKill> Kills { get; init; }

    /// <summary>Every set of <see cref="Lit"/> that can have been eligible, likeliest first. Empty: the levels don't explain the kills.</summary>
    public required IReadOnlyList<EligibleSet> Eligible { get; init; }

    /// <summary>The EXP of the map's mobs, multiplier applied.</summary>
    internal IReadOnlyList<double> MapExps { get; init; } = [];

    /// <summary>The kills can be explained, and not only by chance (<see cref="FloorSign.Elsewhere"/>).</summary>
    public bool LevelsFit => Eligible.Any(s => s.Floor != FloorSign.Elsewhere);

    /// <summary>The stretches among one map's classified kills.</summary>
    internal static IEnumerable<PartyStretch> Of(string map, IReadOnlyList<KillRecord> kills, IReadOnlyList<MobInfo> mobs)
    {
        var solo = kills.Where(k => k.Regime != KillRegime.Shared).GroupBy(k => k.Amount).ToDictionary(g => g.Key, g => g.Count());
        var (multiplier, _) = PartyNaming.BestMultiplier(solo, mobs);
        var exps = mobs.Select(m => m.Exp * multiplier).Distinct().ToList();
        foreach (var episode in kills.Where(k => k is { Regime: KillRegime.Shared, Levels: not null }).GroupBy(k => k.Episode))
        {
            var run = episode.ToList();
            var levels = run[0].Levels!;
            var sets = levels.Eligible(run.Select(k => k.Amount).ToList(), exps, levelled: false);
            var common = sets[0]; // the sets every kill since the start has in common; none left: someone went AFK or came back
            for (int start = 0, i = 1; i <= run.Count; i++)
            {
                if (i < run.Count && (sets[start] == 0) == (sets[i] == 0) && (sets[i] == 0 || (common & sets[i]) != 0))
                {
                    common &= sets[i];
                    continue;
                }
                yield return Make(run.GetRange(start, i - start), common);
                start = i;
                if (i < run.Count) common = sets[i];
            }

            PartyStretch Make(List<KillRecord> part, uint possible)
            {
                var lit = levels.Lit.Select(m => m.Level!.Value).ToList();
                var rs = Enumerable.Range(1, (1 << lit.Count) - 1).Where(set => (possible & (1u << set)) != 0)
                    .Select(set => PartyShare.R(levels.You, lit.Where((_, i) => (set & (1 << i)) != 0))).ToList();
                var known = new Dictionary<long, IReadOnlyList<double>>();
                IReadOnlyList<double> Exps(long amount) => known.TryGetValue(amount, out var e) ? e : known[amount] =
                    exps.Where(e => rs.Any(r => PartyShare.Damage(amount, e, r) is not null)).ToList() is { Count: > 0 } some ? some : exps;
                var read = part.Select(k => new PartyKill(k.Amount, k.Bonus, Exps(k.Amount))).ToList();
                return new PartyStretch
                {
                    Map = map, From = part[0].At, To = part[^1].At, YourLevel = levels.You, Lit = levels.Lit, Kills = read, MapExps = exps,
                    Eligible = PartyShare.Eligible(read, levels.You, lit)
                        .Where(s => s.Members.Count > 0 && (possible & (1u << s.Members.Sum(m => 1 << m))) != 0).ToList(),
                };
            }
        }
    }
}

/// <summary>A level that would explain the kills in place of the one used.</summary>
public sealed record LevelCandidate(string MemberId, int Level);

/// <summary>What the latest stretch says about the levels used (<see cref="PartyRoster.Apply"/>).</summary>
/// <param name="Since">The stretch's first kill.</param>
/// <param name="Used">The other members and the levels used.</param>
/// <param name="Fits">False: a level is wrong or out of date.</param>
/// <param name="Higher">When they don't fit: every single higher level of one member with which they do.</param>
public sealed record PartyLevelCheck(DateTimeOffset Since, IReadOnlyList<PartyMemberState> Used, bool Fits, IReadOnlyList<LevelCandidate> Higher)
{
    /// <summary>Fewer kills than this say nothing about the levels.</summary>
    public const int MinKills = PartyLevels.Window;

    public static PartyLevelCheck? Of(PartyStretch? stretch)
    {
        if (stretch is null || stretch.Kills.Count < MinKills) return null;
        if (stretch.LevelsFit) return new PartyLevelCheck(stretch.From, stretch.Lit, true, []);

        var higher = new List<LevelCandidate>();
        for (var m = 0; m < stretch.Lit.Count; m++)
        for (var level = stretch.Lit[m].Level!.Value + 1; level <= PartyRoster.MaxLevel; level++)
            if (Explains(stretch, m, level)) higher.Add(new LevelCandidate(stretch.Lit[m].Id!, level));
        return new PartyLevelCheck(stretch.From, stretch.Lit, false, higher);
    }

    /// <summary>With this level of this member, and any of the others eligible, the kills fit.</summary>
    private static bool Explains(PartyStretch stretch, int member, int level)
    {
        var others = stretch.Lit.Where((_, i) => i != member).Select(m => m.Level!.Value).ToList();
        for (var set = 0; set < 1 << others.Count; set++)
        {
            var r = PartyShare.R(stretch.YourLevel, others.Where((_, i) => (set & (1 << i)) != 0).Append(level));
            // Only the mobs that can give the amount with this r, so that a floor shows.
            var exps = stretch.Kills.Select(k => k.Share).Distinct().ToDictionary(share => share,
                share => (IReadOnlyList<double>)(stretch.MapExps.Where(e => PartyShare.Damage(share, e, r) is not null).ToList()
                    is { Count: > 0 } some ? some : stretch.MapExps));
            if (PartyShare.Judge(stretch.Kills.Select(k => k with { MobExp = exps[k.Share] }).ToList(), r) is { } fit &&
                fit.Floor != FloorSign.Elsewhere)
                return true;
        }
        return false;
    }
}
