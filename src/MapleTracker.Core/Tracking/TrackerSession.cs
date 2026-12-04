using MapleTracker.Core.Monsters;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Parsing;
using MapleTracker.Core.Pricing;

namespace MapleTracker.Core.Tracking;

/// <param name="IsConsumable">A potion or food (<see cref="PriceBook.IsConsumable"/>).</param>
/// <param name="Counted">Counts towards profit: false for a consumable while "Remove consumables from profit" is on.</param>
public sealed record DropLine(string Item, long Count, long? NpcValue, long? FreeMarketValue, bool IsConsumable = false,
    bool Counted = true)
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
    int? Level = null,
    IdleState? Idle = null);

/// <summary>
/// Auto-pause (<see cref="ActivityMonitor"/>): whether the session is idle now (and since when), all idle time
/// taken off, and whether auto-pause was on for the whole session.
/// </summary>
public sealed record IdleState(bool IsIdle, DateTimeOffset? Since, TimeSpan Total, bool AutoPauseOn);

/// <summary>Everything tracked in one play session. Fed by the screen readers, read by the overlay.</summary>
public sealed class TrackerSession
{
    private readonly TimeProvider _time;
    private readonly PriceBook _prices;
    private readonly PickupLogTracker _pickupLog;
    private readonly object _lock = new();
    private readonly ProfitSettings _profit;

    /// <param name="level">The character's level, shared by all sessions; null to not track levels.</param>
    /// <param name="autoPause">Auto-pause settings, read live; null: never idle.</param>
    /// <param name="profit">How profit is counted, read live; null: everything counts.</param>
    public TrackerSession(PriceBook prices, PickupPatterns? patterns = null, TimeProvider? time = null,
        CharacterLevel? level = null, AutoPauseSettings? autoPause = null, ProfitSettings? profit = null)
    {
        _profit = profit ?? new ProfitSettings();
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
        Activity = new ActivityMonitor(autoPause ?? new AutoPauseSettings { Enabled = false }, _time);
        // Restocking on a map with a shop that sells the item: that shop's price is what it costs from now on.
        Potions.Restocked += (item, _) => _prices.Consumables?.Restocked(item, MapName);
    }

    public DateTimeOffset StartedAt { get; }
    public ExpTracker Exp { get; }
    public MesoTracker Mesos { get; }
    public DropTracker Drops { get; }
    public ConsumableTracker Potions { get; } = new();
    public KillTracker Kills { get; }
    public MapStats Maps { get; }
    public CharacterLevel? Level { get; }
    public ActivityMonitor Activity { get; }

    // At the last activity: the play time, and the map line it went to. Going idle takes the play time since off.
    private TimeSpan _playTimeAtActivity;
    private MapStats.Entry? _mapAtActivity;

    /// <summary>The mobs on a map with their EXP, to name kills. Null until mob data (meowdb) is available.</summary>
    public Func<string, IReadOnlyList<MobInfo>?>? MobsForMap { get; set; }

    /// <summary>
    /// The user's monster list. Without <see cref="MobsForMap"/>, a map's mobs are the monsters this session points to
    /// there: their drops looted, their EXP read (<see cref="MonsterBook.OnMap"/>).
    /// </summary>
    public MonsterBook? Monsters { get; set; }

    private Func<string, IReadOnlyList<MobInfo>?>? MobSource =>
        MobsForMap ?? (Monsters is { } book ? map => book.OnMap(Maps.LootedOn(map), Kills.NotSharedAmounts(map)) : null);

    public string? MapName { get; private set; }
    private (int? Hp, int? HpMax, int? Mp, int? MpMax) _vitals;

    /// <summary>
    /// The real item name a pickup's reading is of, out of every name the price book, the potion and food list and
    /// the monster list's drops know (<see cref="ItemNameMatcher"/>); null when none fits clearly.
    /// </summary>
    private string? ItemName(string reading) =>
        ItemNameMatcher.Snap(reading, _prices.Names.Concat(Monsters?.All.SelectMany(m => m.Drops) ?? []));

    public void FeedStatus(long? exp, decimal? percent, int? hp, int? hpMax, int? mp, int? mpMax)
    {
        lock (_lock)
        {
            UpdateIdle();
            if (exp is { } e && percent is { } p)
            {
                var (gained, played, levelUps) = (Exp.GainedSession, Exp.PlayTime, Exp.LevelUps);
                var (lost, deaths) = (Exp.LostSession, Exp.Deaths);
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
                if (gain > 0 || Exp.LevelUps != levelUps || Exp.LostSession != lost || Exp.Deaths != deaths) MarkActivity();
            }
            if (hp is not null) _vitals = (hp, hpMax, _vitals.Mp, _vitals.MpMax);
            if (mp is not null) _vitals = (_vitals.Hp, _vitals.HpMax, mp, mpMax);
        }
    }

    /// <summary>
    /// The level shown in the status bar's level boxes. A level counts once it is read the same twice in a row, so a
    /// box caught half redrawn never changes it.
    /// </summary>
    public void FeedLevel(int level)
    {
        lock (_lock)
        {
            if (level == _levelCandidate) Level?.Read(level);
            _levelCandidate = level;
        }
    }

    private int? _levelCandidate;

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
            if (events.Count > 0) MarkActivity();
            foreach (var ev in events)
            {
                switch (ev.Kind)
                {
                    case PickupKind.Mesos:
                        Mesos.AddPickup(ev.Amount);
                        if (ev.Amount > 0) CurrentMap.Mesos += ev.Amount;
                        break;
                    case PickupKind.Item:
                        var real = ItemName(ev.ItemName!);
                        var item = real ?? ev.ItemName!;
                        Drops.Add(item, ev.Amount, ev.Tab, known: real is not null);
                        CurrentMap.Drops.Add(item, ev.Amount, ev.Tab, known: real is not null);
                        break;
                    case PickupKind.Exp:
                        // One message per kill. The EXP total itself comes from the status bar, which is exact.
                        Kills.Kill(ev.Amount, MapName);
                        if (ev.Amount > 0) CurrentMap.Kills++;
                        break;
                    case PickupKind.ExpBonus:
                        // The party bonus line under a kill's EXP line (the tracker counts that line first).
                        Kills.Bonus(ev.Amount, MapName);
                        break;
                }
            }
            foreach (var exp in _pickupLog.ExpWithoutBonus) Kills.NoBonus(exp, MapName);
            return events;
        }
    }

    /// <summary>
    /// The party panel under the minimap: its rows and how many have a lit HP bar (you included). Null members:
    /// looked for and not found, which means you are not in a party.
    /// </summary>
    public void FeedPartyPanel(int? members, int litMembers = 0)
    {
        lock (_lock) Kills.PartyPanel(members is { } n ? new PartyPanelState(n, litMembers) : null);
    }

    /// <summary>The last kills read, as classified now: "Exp 40+4 shared" (diagnostics).</summary>
    public IReadOnlyList<string> DescribeRecentKills(int count)
    {
        lock (_lock) return Kills.Recent(count).Select(k => k.Describe()).ToList();
    }

    /// <summary>How often the bar showed a party bonus whose yellow line wasn't read (diagnostics screenshots).</summary>
    public long BonusUnreadCount
    {
        get
        {
            lock (_lock) return Kills.BonusUnreadCount;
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

    /// <summary>Goes idle when nothing happened for a while (taking the play time since then off), or back.</summary>
    private void UpdateIdle()
    {
        switch (Activity.Check())
        {
            case IdleChange.Started:
                var idle = Exp.PlayTime - _playTimeAtActivity;
                Exp.TakeOffPlayTime(idle);
                if ((_mapAtActivity ?? CurrentMap) is { } map) map.PlayTime = map.PlayTime > idle ? map.PlayTime - idle : TimeSpan.Zero;
                Exp.Paused = true;
                break;
            case IdleChange.Ended:
                Exp.Paused = false;
                break;
        }
    }

    private void MarkActivity()
    {
        if (Activity.Activity()) Exp.Paused = false;
        _playTimeAtActivity = Exp.PlayTime;
        _mapAtActivity = CurrentMap;
    }

    /// <summary>Where gains go now: the current map at the current level.</summary>
    private MapStats.Entry CurrentMap => Maps.For(MapName, Level?.Level, Level?.Settings.SplitMapsByLevel ?? true);

    /// <summary>The map name as read. Another reading of the same map ("Groundl" for "Ground I") keeps the better spelling.</summary>
    public void FeedMapName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var read = name.Trim();
        lock (_lock)
        {
            if (MapName is { } current && MapNames.Same(current, read))
            {
                MapName = MapNames.Better(current, read);
                return;
            }
            MapName = read;
            MarkActivity();
        }
    }

    public SessionSnapshot Snapshot()
    {
        lock (_lock)
        {
            UpdateIdle();
            var exp = Exp.Stats();
            var mesos = Mesos.Stats(Exp.PlayTime);

            var leaveOut = _profit.LeaveOutConsumables;
            var drops = Drops.Entries.Select(d =>
            {
                var price = _prices.Get(d.Item);
                var consumable = _prices.IsConsumable(d.Item);
                return new DropLine(d.Item, d.Count, price?.NpcSellPrice * d.Count, price?.FreeMarketPrice * d.Count,
                    consumable, Counted: !(consumable && leaveOut));
            }).ToList();

            var potionCost = Potions.Used.Sum(kv => (_prices.Get(kv.Key)?.NpcBuyPrice ?? 0) * kv.Value);
            var counted = drops.Where(d => d.Counted).ToList();
            var npcValue = counted.Sum(d => d.NpcValue ?? 0);
            long? fmValue = counted.Any(d => d.FreeMarketValue is not null) ? counted.Sum(d => d.FreeMarketValue ?? 0) : null;
            var profit = mesos.PickedUp + npcValue - potionCost;
            var hours = Math.Max(Exp.PlayTime.TotalHours, 1.0 / 3600);
            var unpriced = counted.Count(d => d.NpcValue is null);

            return new SessionSnapshot(_time.GetUtcNow(), Exp.PlayTime, exp, mesos, drops,
                new ProfitStats(mesos.PickedUp, npcValue, fmValue, potionCost, profit, profit / hours, unpriced),
                new Dictionary<string, long>(Potions.Used), MapName,
                _vitals.Hp, _vitals.HpMax, _vitals.Mp, _vitals.MpMax,
                Kills.Stats(Exp.PlayTime, MobSource),
                Maps.Lines(_prices), Level?.Level,
                new IdleState(Activity.IsIdle, Activity.IdleSince, Activity.IdleTime, !Activity.WasOff));
        }
    }
}
