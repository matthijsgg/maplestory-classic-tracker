using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Tracking;

public enum Tier
{
    S,
    A,
    B,
    C,
    D,
}

/// <summary>
/// One map on the tier list. <see cref="Rate"/> is what it is ranked by (<see cref="MapTierQuery"/>); the other
/// rates are there for the table's columns. <see cref="Approximate"/>: some of its data comes from older sessions
/// without per-map data.
/// </summary>
public sealed record MapTierRow(
    string Map,
    Tier Tier,
    double Rate,
    TimeSpan PlayTime,
    double KillsPerHour,
    bool Approximate,
    bool IncludesCurrent)
{
    public double ExpPerHour { get; init; }

    /// <summary>
    /// The share of a level gained per hour, in percent, each line weighed by the EXP its own level needed: the rate
    /// that compares maps played at different levels. Null when no line has a level or an EXP requirement.
    /// </summary>
    public double? LevelPercentPerHour { get; init; }

    /// <summary>Mesos picked up per hour (without items).</summary>
    public double MesosPerHour { get; init; }

    /// <summary>Mesos picked up per EXP point gained.</summary>
    public double? MesosPerExp { get; init; }

    /// <summary>The lowest and highest level the map's data was recorded at; null without levels.</summary>
    public int? LevelLow { get; init; }
    public int? LevelHigh { get; init; }
}

/// <param name="Ranked">Maps with enough data, best first, with their tier.</param>
/// <param name="NotEnoughData">Maps with under <see cref="MapTierList.MinPlayTime"/> played, most played first.</param>
/// <param name="LeftOutNoLevel">Play time in the date range left out because it has no level, while the level filter is on.</param>
/// <param name="NoLevelShare">Ranked by the share of a level: maps with enough play time but no level or EXP
/// requirement to weigh it by, most played first.</param>
public sealed record MapTierResult(
    IReadOnlyList<MapTierRow> Ranked,
    IReadOnlyList<MapTierRow> NotEnoughData,
    TimeSpan LeftOutNoLevel)
{
    public IReadOnlyList<MapTierRow> NoLevelShare { get; init; } = [];
}

/// <summary>What the tier list counts.</summary>
/// <param name="Mesos">Mesos/h instead of EXP/h.</param>
/// <param name="LevelFrom">Only data recorded at this level or higher; null together with <paramref name="LevelTo"/>: all levels.</param>
/// <param name="Days">Only sessions started in the last this many days; 0 for all.</param>
/// <param name="MesosWithItems">Mesos/h: also the looted items' value (NPC or FM per category, as saved), minus potions.</param>
/// <param name="LeaveOutConsumables">Items' value without the potions and food looted (Remove consumables from profit).</param>
/// <param name="LevelShare">Rank by the share of a level per hour (<see cref="MapTierRow.LevelPercentPerHour"/>)
/// instead of raw EXP/h; ignored with <paramref name="Mesos"/>. Maps without a level then rank last.</param>
public sealed record MapTierQuery(
    bool Mesos = false,
    int? LevelFrom = null,
    int? LevelTo = null,
    int Days = 0,
    bool MesosWithItems = false,
    bool LeaveOutConsumables = false,
    bool LevelShare = false)
{
    public bool FiltersLevel => LevelFrom is not null || LevelTo is not null;
}

/// <summary>
/// The Maps tab: EXP/h or mesos/h per map, from every session's per-map lines plus the current session.
/// <list type="bullet">
/// <item>A map's rate is all it gave ÷ all time played on it (auto-pause matters here), so a 5-minute visit
/// doesn't weigh as much as a 2-hour one.</item>
/// <item>Tiers are relative to the best map listed: S ≥ 90% of it, A ≥ 70%, B ≥ 50%, C ≥ 30%, D below. There are
/// no fixed numbers, as a good EXP/h depends on level and class.</item>
/// <item>Raw EXP/h of different levels can't be compared, so the level filter keeps only data from a level
/// range, which leaves out data without a level. Ranked by the share of a level per hour instead, each line is
/// weighed by the EXP its own level needed, so maps played at other levels compare more fairly.</item>
/// </list>
/// </summary>
public static class MapTierList
{
    /// <summary>Maps with less play time than this are listed under "not enough data".</summary>
    public static readonly TimeSpan MinPlayTime = TimeSpan.FromMinutes(10);

    /// <summary>How many levels below yours the default level filter reaches.</summary>
    public const int DefaultLevelSpan = 5;

    /// <summary>The default level filter: your level and the 5 below it; null while your level isn't set.</summary>
    public static (int From, int To)? DefaultLevels(int? level) =>
        level is { } l ? (Math.Max(1, l - DefaultLevelSpan), l) : null;

    public static MapTierResult Build(IEnumerable<SessionRecord> history, SessionRecord? current, MapTierQuery q, DateTimeOffset now)
    {
        var since = q.Days > 0 ? now.AddDays(-q.Days) : DateTimeOffset.MinValue;
        var lines = new List<(SessionMapRecord Line, bool Current)>();
        var leftOut = TimeSpan.Zero;
        var sessions = history.Select(s => (Session: s, Current: false));
        if (current is not null) sessions = sessions.Append((current, true));
        foreach (var (session, isCurrent) in sessions)
        {
            if (session.Started < since) continue;
            foreach (var line in session.ByMap ?? [])
            {
                if (line.Map == KillTracker.UnknownMap || string.IsNullOrWhiteSpace(line.Map)) continue;
                if (q.FiltersLevel)
                {
                    if (line.Level is not { } level)
                    {
                        leftOut += TimeSpan.FromMinutes(line.PlayMinutes);
                        continue;
                    }
                    if (level < (q.LevelFrom ?? int.MinValue) || level > (q.LevelTo ?? int.MaxValue)) continue;
                }
                lines.Add((line, isCurrent));
            }
        }

        var rows = lines
            .GroupBy(l => l.Line.Map, MapNames.Comparer)
            .Select(g =>
            {
                var play = TimeSpan.FromMinutes(g.Sum(l => l.Line.PlayMinutes));
                var hours = play.TotalHours;
                var gained = g.Sum(l => Gain(l.Line, q));
                var name = g.Select(l => l.Line.Map).Aggregate(MapNames.Better);
                var exp = g.Sum(l => l.Line.ExpGained);
                var mesos = g.Sum(l => l.Line.MesosPickedUp);
                var share = LevelPercentPerHour(g.Select(l => l.Line));
                var levels = g.Select(l => l.Line.Level).OfType<int>().ToList();
                var rate = q.LevelShare && !q.Mesos ? share ?? 0 : hours > 0 ? gained / hours : 0;
                return new MapTierRow(name, Tier.D, rate, play,
                    hours > 0 ? g.Sum(l => l.Line.Kills) / hours : 0,
                    g.Any(l => l.Line.Approximate), g.Any(l => l.Current))
                {
                    ExpPerHour = hours > 0 ? exp / hours : 0,
                    LevelPercentPerHour = share,
                    MesosPerHour = hours > 0 ? mesos / hours : 0,
                    MesosPerExp = ExpInsight.MesosPerExp(mesos, exp),
                    LevelLow = levels.Count > 0 ? levels.Min() : null,
                    LevelHigh = levels.Count > 0 ? levels.Max() : null,
                };
            })
            .ToList();

        var byShare = q.LevelShare && !q.Mesos;
        var enough = rows.Where(r => r.PlayTime >= MinPlayTime).ToList();
        var ranked = enough.Where(r => !byShare || r.LevelPercentPerHour is not null).OrderByDescending(r => r.Rate).ToList();
        var best = ranked.Count > 0 ? ranked[0].Rate : 0;
        ranked = ranked.Select(r => r with { Tier = TierOf(r.Rate, best) }).ToList();
        var few = rows.Where(r => r.PlayTime < MinPlayTime).OrderByDescending(r => r.PlayTime).ToList();
        var noShare = byShare ? enough.Where(r => r.LevelPercentPerHour is null).OrderByDescending(r => r.PlayTime).ToList() : [];
        return new MapTierResult(ranked, few, leftOut) { NoLevelShare = noShare };
    }

    /// <summary>
    /// Percent of a level per hour over <paramref name="lines"/>: each line's EXP as a share of what its level needed
    /// (the requirement saved with it, else the EXP table), over the time of the lines that have one.
    /// </summary>
    public static double? LevelPercentPerHour(IEnumerable<SessionMapRecord> lines)
    {
        double share = 0, hours = 0;
        foreach (var l in lines)
        {
            var need = l.ExpRequirement is > 0 ? l.ExpRequirement : l.Level is { } level ? ExpTable.ToNext(level) : null;
            if (need is not > 0 || l.PlayMinutes <= 0) continue;
            share += l.ExpGained / (double)need.Value;
            hours += l.PlayMinutes / 60;
        }
        return hours > 0 ? share * 100 / hours : null;
    }

    public static Tier TierOf(double rate, double best)
    {
        if (best <= 0) return Tier.D;
        var share = rate / best;
        return share >= 0.9 ? Tier.S : share >= 0.7 ? Tier.A : share >= 0.5 ? Tier.B : share >= 0.3 ? Tier.C : Tier.D;
    }

    /// <summary>
    /// What a line counts for: EXP, or mesos (with items and potions when asked). Items count as valued when the line
    /// was saved (NPC or FM per category); lines from before that count at NPC.
    /// </summary>
    private static double Gain(SessionMapRecord l, MapTierQuery q)
    {
        if (!q.Mesos) return l.ExpGained;
        if (!q.MesosWithItems) return l.MesosPickedUp;
        var items = l.ItemsValue ?? l.ItemsNpcValue;
        if (q.LeaveOutConsumables) items -= l.ConsumablesValue ?? l.ConsumablesNpcValue;
        return l.MesosPickedUp + items - l.PotionCost;
    }
}
