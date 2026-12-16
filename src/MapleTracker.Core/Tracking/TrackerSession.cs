using MapleTracker.Core.Settings;
using MapleTracker.Core.Parsing;
using MapleTracker.Core.Pricing;

namespace MapleTracker.Core.Tracking;

/// <param name="IsConsumable">A potion or food (<see cref="PriceBook.IsConsumable"/>).</param>
/// <param name="Counted">Counts towards profit: false for a consumable while "Remove consumables from profit" is on.</param>
/// <param name="Value">What it counts for in profit: NPC or FM by its category's choice (<see cref="ItemValuation"/>); null when unpriced.</param>
/// <param name="AtNpcForLackOfFm">FM was chosen for its category, but no FM price is known: valued at NPC.</param>
/// <param name="FreeMarketNote">Where the FM price comes from ("typed in", "maplefm.gg · 2 days ago").</param>
public sealed record DropLine(string Item, long Count, long? NpcValue, long? FreeMarketValue, bool IsConsumable = false,
    bool Counted = true, long? Value = null, bool AtNpcForLackOfFm = false, string? FreeMarketNote = null)
{
    /// <summary>A real item name, not only as read: drops that matched no name aren't shown in the Drops panel.</summary>
    public bool Known { get; init; } = true;

    /// <summary>"NPC" or "FM" when both prices are known; null otherwise.</summary>
    public string? BetterChannel => NpcValue is { } n && FreeMarketValue is { } f ? (f > n ? "FM" : "NPC") : null;
}

/// <param name="UnpricedPotions">Potions and food used (bought, not looted) without a known buy price: they cost 0.</param>
/// <param name="DropsValue">The drops counted, each at NPC or FM by its category's choice: what profit uses.</param>
/// <param name="AtNpcForLackOfFm">Drops valued at NPC because FM was chosen and no FM price is known.</param>
public sealed record ProfitStats(
    long MesosPickedUp,
    long DropsNpcValue,
    long? DropsFreeMarketValue,
    long PotionCost,
    long Profit,
    double ProfitPerHour,
    int UnpricedItems,
    int UnpricedPotions = 0,
    long DropsValue = 0,
    int AtNpcForLackOfFm = 0);

/// <summary>A potion or food used this session: how many, how many of those were looted (free), and what the rest cost.</summary>
/// <param name="Cost">Bought units × buy price; null when no buy price is known.</param>
public sealed record PotionLine(string Item, long Used, long Free, long? Cost);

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
    IdleState? Idle = null,
    IReadOnlyList<PotionLine>? Potions = null);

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
        Potions = new ConsumableTracker(_time);
        Potions.Restocked += OnRestocked;
        Potions.NotUsed += (item, gone) => PotionNotUsed?.Invoke(item, gone);
    }

    public DateTimeOffset StartedAt { get; }
    public ExpTracker Exp { get; }
    public MesoTracker Mesos { get; }
    public DropTracker Drops { get; }
    public ConsumableTracker Potions { get; }
    public KillTracker Kills { get; }
    public MapStats Maps { get; }
    public CharacterLevel? Level { get; }
    public ActivityMonitor Activity { get; }

    // At the last activity: the play time, and the map line it went to. Going idle takes the play time since off.
    private TimeSpan _playTimeAtActivity;
    private MapStats.Entry? _mapAtActivity;

    /// <summary>
    /// The monsters on a map (as the minimap reads, "Region: Map") with their EXP, to name kills: the game data's
    /// (<see cref="GameData.GameDataStore.MobsOnMap"/>). Null, or a null answer, while not known.
    /// </summary>
    public Func<string, IReadOnlyList<MobInfo>?>? MobsForMap { get; set; }

    /// <summary>
    /// A minimap reading spelled as the game data spells it (<see cref="GameData.GameDataStore.CorrectMapName"/>).
    /// Null, or a null answer, keeps the reading as it is.
    /// </summary>
    public Func<string, string?>? CorrectMapName { get; set; }

    public string? MapName { get; private set; }
    private (int? Hp, int? HpMax, int? Mp, int? MpMax) _vitals;

    /// <summary>
    /// The real item name a pickup's reading is of (<see cref="ItemNameMatcher"/>); null when none fits clearly. An
    /// uncertain reading goes to what is likely here before anything else: an exact name first, then, loosely, what
    /// this map's monsters drop and the items already picked up this session, then any name the price book, the potion
    /// and food list and the game data know that can drop on this map (<see cref="DropVocabulary"/>).
    /// </summary>
    private string? ItemName(string reading)
    {
        var names = _prices.Names;
        var trimmed = reading.Trim();
        if (names.FirstOrDefault(n => string.Equals(n.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)) is { } exact) return exact.Trim();
        var vocabulary = _prices.GameData?.Vocabulary;
        var mobs = MapName is { } map ? MobsForMap?.Invoke(map) : null;
        // Items picked up this session were seen here, whatever the drop table says.
        var likely = (vocabulary?.OwnDrops(mobs) ?? []).Concat(Drops.Entries.Where(e => e.Known).Select(e => e.Item));
        if (ItemNameMatcher.SnapAmong(reading, likely) is { } near) return near;
        return ItemNameMatcher.Snap(reading, vocabulary?.Fitting(names, mobs) ?? names);
    }

    // Readings that matched nothing, tried again once per map and game data (it may have loaded since).
    private readonly HashSet<string> _retried = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gives drops still listed as read a real name when one fits now (best effort: unmatched drops aren't shown).</summary>
    private void RetryUnmatched()
    {
        var state = $"{MapName}|{_prices.GameData is not null}|{(MapName is { } m ? MobsForMap?.Invoke(m)?.Count : null)}";
        string? Retry(string reading) => _retried.Add(state + "|" + reading) ? ItemName(reading) : null;
        var renamed = Drops.Resolve(Retry);
        if (renamed.Count > 0) CurrentMap.Drops.Resolve(renamed.GetValueOrDefault);
    }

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
                        Picked(item, ev.Amount);
                        CurrentMap.Drops.Add(item, ev.Amount, ev.Tab, known: real is not null);
                        break;
                    case PickupKind.Exp:
                        // One message per kill. The EXP total itself comes from the status bar, which is exact.
                        Kills.Kill(ev.Amount, MapName);
                        if (ev.Amount > 0) CurrentMap.Kills++;
                        break;
                    case PickupKind.ExpPartner:
                        // A party member's kill (its EXP line is yellow): it gave you EXP, but it isn't your kill, so the
                        // kill tracker counts it apart and the map's kills (the tier list's kills/h) leave it out.
                        Kills.Kill(ev.Amount, MapName, partner: true);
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

    /// <summary>
    /// An item's count as a quick slot shows it (the inventory's total, so feed it once per item even when two slots
    /// hold it). A count that drops is use; see <see cref="ConsumableTracker"/>. The map line counts the bought units.
    /// </summary>
    public void FeedPotionCount(string item, int count)
    {
        lock (_lock)
        {
            var paid = Potions.Paid(item);
            Potions.Feed(item, count);
            var bought = Potions.Paid(item) - paid;
            if (bought > 0)
            {
                var potions = CurrentMap.Potions;
                potions[item] = potions.GetValueOrDefault(item) + bought;
            }
        }
    }

    /// <summary>A count fell by more than could have been drunk since it was last seen (sold, dropped): not use. For diag.log.</summary>
    public event Action<string, int>? PotionNotUsed;

    /// <summary>How soon after a quick slot count went up a pickup of that item can still be what made it go up.</summary>
    public static readonly TimeSpan LootWindow = TimeSpan.FromSeconds(10);

    private readonly List<(string Item, long Count, DateTimeOffset At)> _recentRises = [];

    /// <summary>
    /// An item's count went up. On a map where a shop sells it, it was bought there (that shop's price counts from now
    /// on). Elsewhere it waits a little for a pickup of that item: the pickup log can be read after the count.
    /// </summary>
    private void OnRestocked(string item, int more)
    {
        if (_prices.Consumables?.SoldOn(item, MapName) == true)
        {
            _prices.Consumables.Restocked(item, MapName);
            return;
        }
        _recentRises.Add((item, more, _time.GetUtcNow()));
    }

    /// <summary>
    /// A pickup of an item: loot, which costs nothing when drunk. A rise of its count seen just before is this loot;
    /// otherwise the count isn't showing it yet (out of sight, or read later), so the count expected goes up now.
    /// </summary>
    private void Picked(string item, long amount)
    {
        var shown = Take(_recentRises, item, amount, _time.GetUtcNow());
        if (shown > 0) Potions.AddFree(item, shown);
        if (amount - shown > 0) Potions.Looted(item, amount - shown);
    }

    /// <summary>Takes up to <paramref name="wanted"/> units of the item from recent entries (oldest first); drops stale ones.</summary>
    private static long Take(List<(string Item, long Count, DateTimeOffset At)> recent, string item, long wanted, DateTimeOffset now)
    {
        recent.RemoveAll(r => now - r.At > LootWindow);
        long taken = 0;
        for (var i = 0; i < recent.Count && taken < wanted; i++)
        {
            if (!string.Equals(recent[i].Item, item, StringComparison.OrdinalIgnoreCase)) continue;
            var take = Math.Min(recent[i].Count, wanted - taken);
            taken += take;
            recent[i] = recent[i] with { Count = recent[i].Count - take };
        }
        recent.RemoveAll(r => r.Count <= 0);
        return taken;
    }

    /// <summary>NPC, FM or Best for this item, by its category (NPC for an item the game data doesn't know).</summary>
    private ValueChoice ChoiceFor(string item) => _prices.CategoryOf(item) is { } category ? _profit.Choice(category) : ValueChoice.Npc;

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

    /// <summary>
    /// The map name as read, spelled as the game data spells it when it knows the map. Another reading of the same map
    /// ("Groundl" for "Ground I") keeps the better spelling.
    /// </summary>
    /// <summary>
    /// A minimap reading's key to confirm it by (<see cref="MapNames.Confirmed"/>): of the map the game data says it
    /// is (<see cref="CorrectMapName"/>), else of the reading itself.
    /// </summary>
    public string MapReadingKey(string read) => MapNames.Key(CorrectMapName?.Invoke(read.Trim()) ?? read);

    public void FeedMapName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var read = name.Trim();
        read = CorrectMapName?.Invoke(read) ?? read;
        lock (_lock)
        {
            if (MapName is { } current && MapNames.Same(current, read))
            {
                MapName = MapNames.Better(current, read);
                return;
            }
            if (MapName is { } before && CorrectMapName?.Invoke(before) is { } corrected && MapNames.Same(corrected, read))
            {
                // Read before the game data was there: the same map, now spelled right.
                MapName = read;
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
            RetryUnmatched();
            var exp = Exp.Stats();
            var mesos = Mesos.Stats(Exp.PlayTime);

            var leaveOut = _profit.LeaveOutConsumables;
            var now = _time.GetUtcNow();
            var drops = Drops.Entries.Select(d =>
            {
                var price = _prices.Get(d.Item);
                var consumable = _prices.IsConsumable(d.Item);
                var (npc, fm) = (price?.NpcSellPrice * d.Count, price?.FreeMarketPrice * d.Count);
                var value = ItemValuation.Value(npc, fm, ChoiceFor(d.Item));
                return new DropLine(d.Item, d.Count, npc, fm, consumable, Counted: !(consumable && leaveOut),
                    value.Amount, value.AtNpcForLackOfFm, fm is null ? null : _prices.FreeMarketNote(d.Item, now)) { Known = d.Known };
            }).ToList();

            var potions = Potions.Used.Select(kv =>
            {
                var paid = Potions.Paid(kv.Key);
                var buy = _prices.Get(kv.Key)?.NpcBuyPrice;
                return new PotionLine(kv.Key, kv.Value, kv.Value - paid, paid == 0 ? 0 : buy * paid);
            }).OrderByDescending(p => p.Used).ToList();
            var potionCost = potions.Sum(p => p.Cost ?? 0);
            var unpricedPotions = potions.Count(p => p.Cost is null);
            var counted = drops.Where(d => d.Counted).ToList();
            var npcValue = counted.Sum(d => d.NpcValue ?? 0);
            long? fmValue = counted.Any(d => d.FreeMarketValue is not null) ? counted.Sum(d => d.FreeMarketValue ?? 0) : null;
            var dropsValue = counted.Sum(d => d.Value ?? 0);
            var profit = mesos.PickedUp + dropsValue - potionCost;
            var hours = Math.Max(Exp.PlayTime.TotalHours, 1.0 / 3600);
            var unpriced = counted.Count(d => d.Value is null);

            return new SessionSnapshot(_time.GetUtcNow(), Exp.PlayTime, exp, mesos, drops,
                new ProfitStats(mesos.PickedUp, npcValue, fmValue, potionCost, profit, profit / hours, unpriced, unpricedPotions,
                    dropsValue, counted.Count(d => d.AtNpcForLackOfFm)),
                new Dictionary<string, long>(Potions.Used), MapName,
                _vitals.Hp, _vitals.HpMax, _vitals.Mp, _vitals.MpMax,
                Kills.Stats(Exp.PlayTime, MobsForMap),
                Maps.Lines(_prices, ChoiceFor), Level?.Level,
                new IdleState(Activity.IsIdle, Activity.IdleSince, Activity.IdleTime, !Activity.WasOff),
                potions);
        }
    }
}
