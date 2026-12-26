using MapleTracker.Core.Parsing;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;

namespace MapleTracker.Core.Tracking;

/// <summary>
/// What one session gained on one map at one character level. A session spread over several maps (or levels)
/// has one line per map and level, so the map tier list can compare maps and filter by level.
/// <para><see cref="Level"/> is null while the level isn't set; <see cref="ExpRequirement"/> is the EXP needed
/// for that level when it was learned. With <see cref="CharacterSettings.SplitMapsByLevel"/> off, a line can
/// cover several levels: <see cref="Level"/> is the first. <see cref="Kills"/> counts your own EXP messages read on the map, not your party's (kills
/// estimated from the status bar are not split by map).</para>
/// <para><see cref="ItemsNpcValue"/> and <see cref="ItemsFreeMarketValue"/> count every item looted; of that,
/// <see cref="ConsumablesNpcValue"/> and <see cref="ConsumablesFreeMarketValue"/> is the potions and food, kept apart
/// so the tier list and goals can leave them out (<see cref="Settings.ProfitSettings.LeaveOutConsumables"/>).
/// <see cref="ItemsValue"/> and <see cref="ConsumablesValue"/> are the same at NPC or FM per category, as profit counts
/// them (<see cref="ItemValuation"/>).</para>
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
    long? ConsumablesFreeMarketValue = null,
    long ItemsValue = 0,
    long ConsumablesValue = 0)
{
    /// <summary>Mesos + items (as profit counts them) − potions, as the Maps tab counts a map's mesos.</summary>
    public long Profit(bool leaveOutConsumables) =>
        Mesos + ItemsValue - (leaveOutConsumables ? ConsumablesValue : 0) - PotionCost;
}

/// <summary>An item picked up on a map: in how many pickups, and how many of it in all.</summary>
public sealed record LootLine(string Item, long Pickups, long Count);

/// <summary>
/// What was picked up on one map in a session. Next to the map's kills per monster (<see cref="MapMobKills"/>) it is what
/// drop rates per monster are worked out from.
/// </summary>
/// <param name="Unidentified">Pickups whose item name wasn't read for certain.</param>
public sealed record MapLoot(string Map, IReadOnlyList<LootLine> Items, long Unidentified, long MesoPickups);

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

    /// <summary>The lines with anything in them, items and potions valued with today's prices; longest first.</summary>
    /// <param name="choice">NPC, FM or Best per item (by its category); null: NPC.</param>
    public IReadOnlyList<MapLine> Lines(PriceBook prices, Func<string, ValueChoice>? choice = null) =>
        _entries.Where(e => !e.IsEmpty)
            .Select(e =>
            {
                long npc = 0, fm = 0, consumablesNpc = 0, consumablesFm = 0, value = 0, consumablesValue = 0;
                bool anyFm = false, anyConsumableFm = false;
                var unpriced = 0;
                foreach (var d in e.Drops.Entries)
                {
                    var price = prices.Get(d.Item);
                    var consumable = prices.IsConsumable(d.Item);
                    var worth = ItemValuation.Value(price?.NpcSellPrice * d.Count, price?.FreeMarketPrice * d.Count,
                        choice?.Invoke(d.Item) ?? ValueChoice.Npc).Amount ?? 0;
                    value += worth;
                    if (consumable) consumablesValue += worth;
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
                    anyFm ? fm : null, potions, e.Kills, unpriced, consumablesNpc, anyConsumableFm ? consumablesFm : null,
                    value, consumablesValue);
            })
            .OrderByDescending(l => l.PlayTime)
            .ToList();

    /// <summary>What was picked up per map, all levels together: for drop rates (<see cref="MapLoot"/>).</summary>
    public IReadOnlyList<MapLoot> Loot() =>
        _entries.GroupBy(e => e.Map, MapNames.Comparer)
            .Select(g => new MapLoot(g.Key,
                g.SelectMany(e => e.Drops.Entries).Where(d => d.Known).GroupBy(d => d.Item, StringComparer.OrdinalIgnoreCase)
                    .Select(d => new LootLine(d.Key, d.Sum(x => x.Pickups), d.Sum(x => x.Count)))
                    .OrderByDescending(d => d.Pickups).ToList(),
                g.SelectMany(e => e.Drops.Entries).Where(d => !d.Known).Sum(d => d.Pickups),
                g.Sum(e => e.MesoPickups)))
            .ToList();

    public sealed class Entry(string map, int? level, TimeProvider time)
    {
        public string Map { get; internal set; } = map;
        public int? Level { get; } = level;
        public long? ExpRequirement { get; set; }
        public TimeSpan PlayTime { get; set; }
        public long Exp { get; set; }
        public long Mesos { get; set; }

        /// <summary>Messages of mesos picked up.</summary>
        public long MesoPickups { get; set; }
        public long Kills { get; set; }
        public DropTracker Drops { get; } = new(time);
        public Dictionary<string, long> Potions { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal bool IsEmpty => PlayTime == TimeSpan.Zero && Exp == 0 && Mesos == 0 && Kills == 0 &&
                                 Drops.Entries.Count == 0 && Potions.Count == 0;
    }
}
