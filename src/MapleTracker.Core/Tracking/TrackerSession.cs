using MapleTracker.Core.Parsing;
using MapleTracker.Core.Pricing;

namespace MapleTracker.Core.Tracking;

public sealed record DropLine(string Item, long Count, long? NpcValue, long? FreeMarketValue)
{
    /// <summary>"NPC" or "FM" when both prices are known; null otherwise.</summary>
    public string? BetterChannel => NpcValue is { } n && FreeMarketValue is { } f ? (f > n ? "FM" : "NPC") : null;
}

public sealed record ProfitStats(
    long MesosPickedUp,
    long DropsNpcValue,
    long? DropsFreeMarketValue,
    long PotionCost,
    long Profit,
    double ProfitPerHour,
    int UnpricedItems);

public sealed record SessionSnapshot(
    DateTimeOffset At,
    TimeSpan PlayTime,
    ExpStats Exp,
    MesoStats Mesos,
    IReadOnlyList<DropLine> Drops,
    ProfitStats Profit,
    IReadOnlyDictionary<string, long> PotionsUsed,
    string? MapName,
    int? Hp, int? HpMax, int? Mp, int? MpMax,
    KillStats? Kills = null,
    IReadOnlyList<MapLine>? ByMap = null,
    int? Level = null);

/// <summary>Everything tracked in one play session. Fed by the screen readers, read by the overlay.</summary>
public sealed class TrackerSession
{
    private readonly TimeProvider _time;
    private readonly PriceBook _prices;
    private readonly PickupLogTracker _pickupLog;
    private readonly object _lock = new();

    /// <param name="level">The character's level, shared by all sessions; null to not track levels.</param>
    public TrackerSession(PriceBook prices, PickupPatterns? patterns = null, TimeProvider? time = null,
        CharacterLevel? level = null)
    {
        Level = level;
        _time = time ?? TimeProvider.System;
        _prices = prices;
        _pickupLog = new PickupLogTracker(new PickupLogParser(patterns), _time);
        StartedAt = _time.GetUtcNow();
        Exp = new ExpTracker(_time);
        Mesos = new MesoTracker(_time);
        Drops = new DropTracker(_time);
        Kills = new KillTracker(_time);
        Maps = new MapStats(_time);
    }

    public DateTimeOffset StartedAt { get; }
    public ExpTracker Exp { get; }
    public MesoTracker Mesos { get; }
    public DropTracker Drops { get; }
    public ConsumableTracker Potions { get; } = new();
    public KillTracker Kills { get; }
    public MapStats Maps { get; }
    public CharacterLevel? Level { get; }

    /// <summary>The mobs on a map with their EXP, to name kills. Null until mob data (meowdb) is available.</summary>
    public Func<string, IReadOnlyList<MobInfo>?>? MobsForMap { get; set; }

    public string? MapName { get; private set; }
    private (int? Hp, int? HpMax, int? Mp, int? MpMax) _vitals;

    public void FeedStatus(long? exp, decimal? percent, int? hp, int? hpMax, int? mp, int? mpMax)
    {
        lock (_lock)
        {
            if (exp is { } e && percent is { } p)
            {
                var (gained, played, levelUps) = (Exp.GainedSession, Exp.PlayTime, Exp.LevelUps);
                Exp.Feed(e, p);
                var gain = Exp.GainedSession - gained;
                Kills.BarGain(gain, MapName);

                // A level-up's gain still belongs to the level it finished.
                var map = CurrentMap;
                map.PlayTime += Exp.PlayTime - played;
                map.Exp += gain;
                for (var i = levelUps; i < Exp.LevelUps; i++) Level?.LevelUp();
                if (Exp.SettledRequirement is { } req)
                {
                    // An unsplit line keeps the requirement of the level it started at.
                    if (CurrentMap is var current && current.Level == Level?.Level) current.ExpRequirement = req;
                    Level?.Learned(req);
                }
            }
            if (hp is not null) _vitals = (hp, hpMax, _vitals.Mp, _vitals.MpMax);
            if (mp is not null) _vitals = (_vitals.Hp, _vitals.HpMax, mp, mpMax);
        }
    }

    /// <summary>
    /// The pickup log as currently on screen, top to bottom, its last line at the log's bottom row
    /// (for callers that don't know rows).
    /// </summary>
    public IReadOnlyList<PickupEvent> FeedPickupLog(IReadOnlyList<string> lines) =>
        FeedPickupLog(lines.Select((text, i) => new PickupLogLine(i - lines.Count, text)).ToList());

    /// <summary>The pickup log as currently on screen. Returns the messages counted now.</summary>
    public IReadOnlyList<PickupEvent> FeedPickupLog(IReadOnlyList<PickupLogLine> lines)
    {
        lock (_lock)
        {
            var events = _pickupLog.Feed(lines);
            foreach (var ev in events)
            {
                switch (ev.Kind)
                {
                    case PickupKind.Mesos:
                        Mesos.AddPickup(ev.Amount);
                        if (ev.Amount > 0) CurrentMap.Mesos += ev.Amount;
                        break;
                    case PickupKind.Item:
                        Drops.Add(ev.ItemName!, ev.Amount, ev.Tab);
                        CurrentMap.Drops.Add(ev.ItemName!, ev.Amount, ev.Tab);
                        break;
                    case PickupKind.Exp:
                        // One message per kill. The EXP total itself comes from the status bar, which is exact.
                        Kills.Kill(ev.Amount, MapName);
                        if (ev.Amount > 0) CurrentMap.Kills++;
                        break;
                }
            }
            return events;
        }
    }

    public void FeedInventoryMesos(long mesos)
    {
        lock (_lock) Mesos.FeedInventory(mesos);
    }

    public void FeedPotionCount(string item, int count)
    {
        lock (_lock)
        {
            var before = Potions.Used.GetValueOrDefault(item);
            Potions.Feed(item, count);
            var used = Potions.Used.GetValueOrDefault(item) - before;
            if (used > 0)
            {
                var potions = CurrentMap.Potions;
                potions[item] = potions.GetValueOrDefault(item) + used;
            }
        }
    }

    /// <summary>Where gains go now: the current map at the current level.</summary>
    private MapStats.Entry CurrentMap => Maps.For(MapName, Level?.Level, Level?.Settings.SplitMapsByLevel ?? true);

    /// <summary>The map name as read. Another reading of the same map ("Groundl" for "Ground I") keeps the better spelling.</summary>
    public void FeedMapName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var read = name.Trim();
        lock (_lock)
            MapName = MapName is { } current && MapNames.Same(current, read) ? MapNames.Better(current, read) : read;
    }

    public SessionSnapshot Snapshot()
    {
        lock (_lock)
        {
            var exp = Exp.Stats();
            var mesos = Mesos.Stats(Exp.PlayTime);

            var drops = Drops.Entries.Select(d =>
            {
                var price = _prices.Get(d.Item);
                return new DropLine(d.Item, d.Count, price?.NpcSellPrice * d.Count, price?.FreeMarketPrice * d.Count);
            }).ToList();

            var potionCost = Potions.Used.Sum(kv => (_prices.Get(kv.Key)?.NpcBuyPrice ?? 0) * kv.Value);
            var npcValue = drops.Sum(d => d.NpcValue ?? 0);
            long? fmValue = drops.Any(d => d.FreeMarketValue is not null) ? drops.Sum(d => d.FreeMarketValue ?? 0) : null;
            var profit = mesos.PickedUp + npcValue - potionCost;
            var hours = Math.Max(Exp.PlayTime.TotalHours, 1.0 / 3600);
            var unpriced = drops.Count(d => d.NpcValue is null);

            return new SessionSnapshot(_time.GetUtcNow(), Exp.PlayTime, exp, mesos, drops,
                new ProfitStats(mesos.PickedUp, npcValue, fmValue, potionCost, profit, profit / hours, unpriced),
                new Dictionary<string, long>(Potions.Used), MapName,
                _vitals.Hp, _vitals.HpMax, _vitals.Mp, _vitals.MpMax,
                Kills.Stats(Exp.PlayTime, MobsForMap),
                Maps.Lines(_prices), Level?.Level);
        }
    }
}
