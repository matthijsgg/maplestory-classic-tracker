using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Party;

/// <summary>
/// A run of party kills on one map with the same people and levels, and as far as the kills show the same eligible members: what
/// party figures are made of (<see cref="Totals"/>). It ends when someone joins, leaves, levels or goes AFK, or when you level.
/// Only made when every level is known.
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

    /// <summary>
    /// The kills, each with every mob it can have been and every r it can have had: also those of a short break of someone, which
    /// may not show, and near the ends those of the stretch beside it.
    /// </summary>
    public required IReadOnlyList<PartyKill> Kills { get; init; }

    /// <summary>Every set of <see cref="Lit"/> that can have been eligible, likeliest first. Empty: the levels don't explain the kills.</summary>
    public required IReadOnlyList<EligibleSet> Eligible { get; init; }

    /// <summary>The EXP of the map's mobs, multiplier applied.</summary>
    internal IReadOnlyList<double> MapExps { get; init; } = [];

    /// <summary>The kills can be explained, and not only by chance (<see cref="FloorSign.Elsewhere"/>).</summary>
    public bool LevelsFit => Eligible.Any(s => s.Floor != FloorSign.Elsewhere);

    /// <summary>The figures. None (with the reason) when the levels don't fit.</summary>
    public PartyTotals Totals()
    {
        // Per kill nearly any level can be explained by someone being AFK just then: only the stretch as a whole shows a wrong one.
        if (LevelsFit) return PartyShare.Totals(Kills, Eligible.Select(s => s.R).ToList());
        return new PartyTotals
        {
            Kills = Kills.Count, Used = 0, Unnamed = MapExps.Count == 0 ? Kills.Count : 0, Misfits = 0, Share = 0, Bonus = new ValueRange(0, 0),
            LeftOutExp = Kills.Sum(k => k.Share + (k.Bonus ?? 0)),
            Reason = MapExps.Count == 0 ? NoFigures.NoKnownKills : Eligible.Count > 0 ? NoFigures.FloorElsewhere : NoFigures.Misfits,
        };
    }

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
            var amounts = run.Select(k => k.Amount).ToList();
            var sets = levels.Eligible(amounts, exps, levelled: false);
            var briefly = levels.EligibleBriefly(amounts, exps);
            var options = new Dictionary<(long, uint), (IReadOnlyList<double> Exps, IReadOnlyList<double> Rs)>();
            var common = sets[0]; // the sets every kill since the start has in common; none left: someone went AFK or came back
            for (int start = 0, i = 1; i <= run.Count; i++)
            {
                if (i < run.Count && (sets[start] == 0) == (sets[i] == 0) && (sets[i] == 0 || (common & sets[i]) != 0))
                {
                    common &= sets[i];
                    continue;
                }
                yield return Make(start, i - start, common);
                start = i;
                if (i < run.Count) common = sets[i];
            }

            PartyStretch Make(int start, int count, uint possible)
            {
                var part = run.GetRange(start, count);
                // Every mob on the map, also those that don't fit: a floor among only the ones that do is no evidence.
                var eligible = PartyShare.Eligible(part.Select(k => new PartyKill(k.Amount, k.Bonus, exps)).ToList(), levels.You,
                        levels.Lit.Select(m => m.Level!.Value).ToList())
                    .Where(s => s.Members.Count > 0 && (possible & (1u << s.Members.Sum(m => 1 << m))) != 0).ToList();
                return new PartyStretch
                {
                    Map = map, From = part[0].At, To = part[^1].At, YourLevel = levels.You, Lit = levels.Lit, MapExps = exps, Eligible = eligible,
                    Kills = part.Select((k, i) =>
                    {
                        var (mobExps, rs) = Options(k.Amount, sets[start + i] | briefly[start + i]);
                        return new PartyKill(k.Amount, k.Bonus, mobExps) { R = rs };
                    }).ToList(),
                };
            }

            (IReadOnlyList<double> Exps, IReadOnlyList<double> Rs) Options(long amount, uint possible)
            {
                if (options.TryGetValue((amount, possible), out var found)) return found;
                var rs = levels.Rs(possible);
                var fitting = exps.Where(e => rs.Any(r => PartyShare.Damage(amount, e, r) is not null)).ToList();
                return options[(amount, possible)] = (fitting.Count > 0 ? fitting : exps, rs);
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
            if (PartyShare.Judge(stretch.Kills.Select(k => new PartyKill(k.Share, k.Bonus, stretch.MapExps)).ToList(), r) is { } fit &&
                fit.Floor != FloorSign.Elsewhere)
                return true;
        }
        return false;
    }
}
