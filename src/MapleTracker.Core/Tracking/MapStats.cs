using MapleTracker.Core.Parsing;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;

namespace MapleTracker.Core.Tracking;

/// <summary>
/// What one session gained on one map at one character level. A session spread over several maps (or levels)
/// has one line per map and level, so the map tier list can compare maps and filter by level.
/// <para><see cref="Level"/> is null while the level isn't set; <see cref="ExpRequirement"/> is the EXP needed
/// for that level when it was learned. With <see cref="CharacterSettings.SplitMapsByLevel"/> off, a line can
/// cover several levels: <see cref="Level"/> is the first. <see cref="Kills"/> counts the EXP messages read on the map (kills
/// estimated from the status bar are not split by map).</para>
/// <para><see cref="ItemsNpcValue"/> and <see cref="ItemsFreeMarketValue"/> count every item looted; of that,
/// <see cref="ConsumablesNpcValue"/> and <see cref="ConsumablesFreeMarketValue"/> is the potions and food, kept apart
/// so the tier list and goals can leave them out (<see cref="Settings.ProfitSettings.LeaveOutConsumables"/>).</para>
/// </summary>
public sealed record MapLine(
    string Map,
    int? Level,
    long? ExpRequirement,
    TimeSpan PlayTime,
    long Exp,
    long Mesos,
    long ItemsNpcValue,
    long? ItemsFreeMarketValue,
    long PotionCost,
    long Kills,
    int UnpricedItems,
    long ConsumablesNpcValue = 0,
    long? ConsumablesFreeMarketValue = null);

/// <summary>
/// Adds up a session's gains per map and level, using the map name current when each gain arrives. Gains before
/// the map is known go under <see cref="KillTracker.UnknownMap"/>. Readings of one map name ("Ground I",
/// "Groundl") are one map. Not split by level, gains at a new level go on the map's existing line, which keeps
/// the level it started at.
/// </summary>
public sealed class MapStats(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly List<Entry> _entries = [];

    public Entry For(string? map, int? level, bool splitByLevel = true)
    {
        var name = string.IsNullOrWhiteSpace(map) ? KillTracker.UnknownMap : map.Trim();
        var e = _entries.FirstOrDefault(x => x.Level == level && MapNames.Comparer.Equals(x.Map, name));
        if (e is null && !splitByLevel) e = _entries.LastOrDefault(x => MapNames.Comparer.Equals(x.Map, name));
        if (e is null) _entries.Add(e = new Entry(name, level, _time));
        else e.Map = MapNames.Better(e.Map, name);
        return e;
    }

    /// <summary>The names of the items looted on a map (all its lines, whatever the level).</summary>
    public IReadOnlyList<string> LootedOn(string map) =>
        _entries.Where(e => MapNames.Comparer.Equals(e.Map, map)).SelectMany(e => e.Drops.Entries).Select(d => d.Item)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The lines with anything in them, items and potions valued with today's prices; longest first.</summary>
    public IReadOnlyList<MapLine> Lines(PriceBook prices) =>
        _entries.Where(e => !e.IsEmpty)
            .Select(e =>
            {
                long npc = 0, fm = 0, consumablesNpc = 0, consumablesFm = 0;
                bool anyFm = false, anyConsumableFm = false;
                var unpriced = 0;
                foreach (var d in e.Drops.Entries)
                {
                    var price = prices.Get(d.Item);
                    var consumable = prices.IsConsumable(d.Item);
                    if (price?.NpcSellPrice is { } n)
                    {
                        npc += n * d.Count;
                        if (consumable) consumablesNpc += n * d.Count;
                    }
                    else unpriced++;
                    if (price?.FreeMarketPrice is { } f)
                    {
                        fm += f * d.Count;
                        anyFm = true;
                        if (consumable)
                        {
                            consumablesFm += f * d.Count;
                            anyConsumableFm = true;
                        }
                    }
                }
                var potions = e.Potions.Sum(p => (prices.Get(p.Key)?.NpcBuyPrice ?? 0) * p.Value);
                return new MapLine(e.Map, e.Level, e.ExpRequirement, e.PlayTime, e.Exp, e.Mesos, npc,
                    anyFm ? fm : null, potions, e.Kills, unpriced, consumablesNpc, anyConsumableFm ? consumablesFm : null);
            })
            .OrderByDescending(l => l.PlayTime)
            .ToList();

    public sealed class Entry(string map, int? level, TimeProvider time)
    {
        public string Map { get; internal set; } = map;
        public int? Level { get; } = level;
        public long? ExpRequirement { get; set; }
        public TimeSpan PlayTime { get; set; }
        public long Exp { get; set; }
        public long Mesos { get; set; }
        public long Kills { get; set; }
        public DropTracker Drops { get; } = new(time);
        public Dictionary<string, long> Potions { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal bool IsEmpty => PlayTime == TimeSpan.Zero && Exp == 0 && Mesos == 0 && Kills == 0 &&
                                 Drops.Entries.Count == 0 && Potions.Count == 0;
    }
}
