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
    KillStats? Kills = null);

/// <summary>Everything tracked in one play session. Fed by the screen readers, read by the overlay.</summary>
public sealed class TrackerSession
{
    private readonly TimeProvider _time;
    private readonly PriceBook _prices;
    private readonly PickupLogParser _parser;
    private readonly PickupLogDeduplicator _dedup = new();
    private readonly object _lock = new();

    public TrackerSession(PriceBook prices, PickupPatterns? patterns = null, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _prices = prices;
        _parser = new PickupLogParser(patterns);
        StartedAt = _time.GetUtcNow();
        Exp = new ExpTracker(_time);
        Mesos = new MesoTracker(_time);
        Drops = new DropTracker(_time);
        Kills = new KillTracker(_time);
    }

    public DateTimeOffset StartedAt { get; }
    public ExpTracker Exp { get; }
    public MesoTracker Mesos { get; }
    public DropTracker Drops { get; }
    public ConsumableTracker Potions { get; } = new();
    public KillTracker Kills { get; }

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
                var before = Exp.GainedSession;
                Exp.Feed(e, p);
                Kills.BarGain(Exp.GainedSession - before, MapName);
            }
            if (hp is not null) _vitals = (hp, hpMax, _vitals.Mp, _vitals.MpMax);
            if (mp is not null) _vitals = (_vitals.Hp, _vitals.HpMax, mp, mpMax);
        }
    }

    /// <summary>The pickup log as currently on screen, top to bottom. Returns the events that were new.</summary>
    public IReadOnlyList<PickupEvent> FeedPickupLog(IReadOnlyList<string> lines)
    {
        lock (_lock)
        {
            var events = new List<PickupEvent>();
            foreach (var line in _dedup.Feed(lines))
            {
                if (_parser.Parse(line) is not { } ev) continue;
                events.Add(ev);
                switch (ev.Kind)
                {
                    case PickupKind.Mesos:
                        Mesos.AddPickup(ev.Amount);
                        break;
                    case PickupKind.Item:
                        Drops.Add(ev.ItemName!, ev.Amount, ev.Tab);
                        break;
                    case PickupKind.Exp:
                        // One message per kill. The EXP total itself comes from the status bar, which is exact.
                        Kills.Kill(ev.Amount, MapName);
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
        lock (_lock) Potions.Feed(item, count);
    }

    public void FeedMapName(string? name)
    {
        lock (_lock)
            if (!string.IsNullOrWhiteSpace(name)) MapName = name.Trim();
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
                Kills.Stats(Exp.PlayTime, MobsForMap));
        }
    }
}
