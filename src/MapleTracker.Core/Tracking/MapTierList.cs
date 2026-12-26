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
/// One map on the tier list. <see cref="Rate"/> is what it is ranked by (EXP/h or mesos/h, <see cref="MapTierQuery"/>);
/// <see cref="ExpPerHour"/> and <see cref="MesosPerHour"/> are both there for the table. <see cref="Approximate"/>:
/// some of its data comes from older sessions without per-map data.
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

    /// <summary>Some of the EXP was worked out from the bar's percentage (<see cref="SessionRecord.ExpApproximate"/>).</summary>
    public bool ExpApproximate { get; init; }

    /// <summary>Mesos/h as the query counts mesos (with <see cref="MapTierQuery.MesosWithItems"/>: profit/h).</summary>
    public double MesosPerHour { get; init; }

    /// <summary>The lowest and highest level the map's data was recorded at; null without levels.</summary>
    public int? LevelLow { get; init; }
    public int? LevelHigh { get; init; }
}

/// <param name="Ranked">Maps with enough data, best first, with their tier.</param>
/// <param name="NotEnoughData">Maps with under <see cref="MapTierList.MinPlayTime"/> played, most played first.</param>
/// <param name="LeftOutNoLevel">Play time in the date range left out because it has no level, while the level filter is on.</param>
public sealed record MapTierResult(
    IReadOnlyList<MapTierRow> Ranked,
    IReadOnlyList<MapTierRow> NotEnoughData,
    TimeSpan LeftOutNoLevel);

/// <summary>What the tier list counts.</summary>
/// <param name="Mesos">Mesos/h instead of EXP/h.</param>
/// <param name="LevelFrom">Only data recorded at this level or higher; null together with <paramref name="LevelTo"/>: all levels.</param>
/// <param name="Days">Only sessions started in the last this many days; 0 for all.</param>
/// <param name="MesosWithItems">Mesos/h: also the looted items' value (NPC or FM per category, as saved), minus potions.</param>
/// <param name="LeaveOutConsumables">Items' value without the potions and food looted (Remove consumables from profit).</param>
public sealed record MapTierQuery(
    bool Mesos = false,
    int? LevelFrom = null,
    int? LevelTo = null,
    int Days = 0,
    bool MesosWithItems = false,
    bool LeaveOutConsumables = false)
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
/// range, which leaves out data without a level.</item>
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

    /// <param name="correctMap">
    /// The game's name for a saved map name (<c>GameDataStore.CorrectMapName</c>), or null when it can't tell: a misread
    /// name saved in an older session ("D unoeon: Ant Tunnel I") then counts with its map, not as a map of its own.
    /// </param>
    public static MapTierResult Build(IEnumerable<SessionRecord> history, SessionRecord? current, MapTierQuery q, DateTimeOffset now,
        Func<string, string?>? correctMap = null)
    {
        string MapOf(SessionMapRecord line) => correctMap?.Invoke(line.Map) ?? line.Map;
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
            .GroupBy(l => MapOf(l.Line), MapNames.Comparer)
            .Select(g =>
            {
                var play = TimeSpan.FromMinutes(g.Sum(l => l.Line.PlayMinutes));
                var hours = play.TotalHours;
                var exp = hours > 0 ? g.Sum(l => l.Line.ExpGained) / hours : 0;
                var mesos = hours > 0 ? g.Sum(l => Gain(l.Line, q with { Mesos = true })) / hours : 0;
                var name = g.Select(l => MapOf(l.Line)).Aggregate(MapNames.Better);
                var levels = g.Select(l => l.Line.Level).OfType<int>().ToList();
                return new MapTierRow(name, Tier.D, q.Mesos ? mesos : exp, play,
                    hours > 0 ? g.Sum(l => l.Line.Kills) / hours : 0,
                    g.Any(l => l.Line.Approximate), g.Any(l => l.Current))
                {
                    ExpPerHour = exp,
                    ExpApproximate = g.Any(l => l.Line.ExpApproximate),
                    MesosPerHour = mesos,
                    LevelLow = levels.Count > 0 ? levels.Min() : null,
                    LevelHigh = levels.Count > 0 ? levels.Max() : null,
                };
            })
            .ToList();

        var ranked = rows.Where(r => r.PlayTime >= MinPlayTime).OrderByDescending(r => r.Rate).ToList();
        var best = ranked.Count > 0 ? ranked[0].Rate : 0;
        ranked = ranked.Select(r => r with { Tier = TierOf(r.Rate, best) }).ToList();
        var few = rows.Where(r => r.PlayTime < MinPlayTime).OrderByDescending(r => r.PlayTime).ToList();
        return new MapTierResult(ranked, few, leftOut);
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
