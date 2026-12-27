using System.Text.Json.Serialization;
using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Tracking;

/// <summary>
/// What was killed and what was picked up in one stretch of play on one map: the raw counts drop rates are worked out
/// from (<see cref="DropRates"/>). Saved with the session (<see cref="SessionRecord.DropData"/>).
/// <para>
/// Made to be shared later, without changing what was saved: each stretch stands on its own. It holds counts, never
/// rates, so any number of players' stretches can be put together and the rates worked out again; an
/// <see cref="Id"/> that is fixed once the session is saved, so none counts twice however often it is sent; and what decides
/// whether two stretches may be compared (<see cref="GameData"/>, <see cref="Tracker"/>, <see cref="Party"/>,
/// <see cref="ExpMultiplier"/>). It says nothing about who played: no character, account or PC, and only the day.
/// </para>
/// Monsters, items and maps go by the names in the game data build <see cref="GameData"/>, in English.
/// </summary>
public sealed record DropStretch
{
    /// <summary>The meaning of the fields. Raise it when a field's meaning changes, not when one is added.</summary>
    public const int CurrentVersion = 1;

    public const string Solo = "solo", InParty = "party", Unknown = "unknown";

    public int Version { get; init; } = CurrentVersion;

    /// <summary>A random id for the session, and the stretch's number in it.</summary>
    public string Id { get; init; } = "";

    /// <summary>The UTC day, "2026-12-26".</summary>
    public string Day { get; init; } = "";

    /// <summary>The MapleTracker version that read it: a version found to misread something can be left out.</summary>
    public string Tracker { get; init; } = "";

    /// <summary>The game data build the names are from; null when not known.</summary>
    public string? GameData { get; init; }

    public string Map { get; init; } = "";

    /// <summary>The character's level at the start; null when not known.</summary>
    public int? Level { get; init; }

    /// <summary>The EXP event's multiplier (1: none). An EXP event often comes with a drop event.</summary>
    public double ExpMultiplier { get; init; } = 1;

    /// <summary>
    /// <see cref="Solo"/>, <see cref="InParty"/> when any kill's EXP was shared (others may have picked drops up), or
    /// <see cref="Unknown"/> when for most kills that can't be told.
    /// </summary>
    public string Party { get; init; } = Unknown;

    /// <summary>
    /// The player said to be picking up everything (<see cref="TrackerSession.FullLoot"/>): only then is a drop rate the
    /// true one. False: not said, so drops may have been left lying.
    /// </summary>
    public bool FullLoot { get; init; }

    /// <summary>
    /// Kills read from the pickup log, by monster. "X or Y": the two give the same EXP, so it was one of them.
    /// </summary>
    public Dictionary<string, long> Kills { get; init; } = new();

    /// <summary>Kills read whose monster can't be told.</summary>
    public long UnnamedKills { get; init; }

    /// <summary>
    /// Kills whose message was missed, estimated from the status bar. Item messages are missed about as often, so a rate
    /// per kill <em>read</em> is the fair one. Null when not known: the bar showed only a percentage for some of the
    /// stretch (from about level 57).
    /// </summary>
    public long? MissedKills { get; init; }

    public List<DropCount> Drops { get; init; } = [];

    /// <summary>Item messages whose item couldn't be told.</summary>
    public long UnidentifiedDrops { get; init; }

    /// <summary>Meso messages, and the mesos in them.</summary>
    public long MesoDrops { get; init; }

    public long Mesos { get; init; }

    /// <summary>All kills read.</summary>
    [JsonIgnore]
    public long KillsRead => Kills.Values.Sum() + UnnamedKills;
}

/// <param name="Times">How many times it was picked up: what a drop rate counts.</param>
/// <param name="Quantity">How many units that was in all (a drop can be a small stack).</param>
public sealed record DropCount(string Item, long Times, long Quantity);

/// <summary>A map's kills as named now, for <see cref="DropLog"/>.</summary>
internal sealed record MapKillLog(string Map, double Multiplier, IReadOnlyList<NamedKill> Kills, IReadOnlyList<(DateTimeOffset At, long Count)> Missed);

/// <param name="Mob">Null when it can't be told. "X or Y" when both give exactly this EXP.</param>
/// <param name="BarExact">The status bar showed the exact EXP then, so missed kills around it are known.</param>
internal sealed record NamedKill(DateTimeOffset At, string? Mob, KillRegime Regime, bool BarExact = true);

/// <summary>
/// Remembers when each pickup of a session was made, and puts pickups and kills together as <see cref="DropStretch"/>es
/// of at most <see cref="StretchLength"/> per map. Short stretches matter where several monsters live together: each
/// has another mix of kills, and that is what tells which monster drops what.
/// </summary>
internal sealed class DropLog(DateTimeOffset startedAt)
{
    public static readonly TimeSpan StretchLength = TimeSpan.FromMinutes(10);

    /// <summary>
    /// A pickup this long after the last kill on the map is no drop of it: a quest reward, a trade, or something found
    /// lying around.
    /// </summary>
    public static readonly TimeSpan MaxPickupDelay = TimeSpan.FromMinutes(3);

    /// <summary>A kill's message can be read a little after its drop's.</summary>
    private static readonly TimeSpan ReadingSlack = TimeSpan.FromSeconds(10);

    private readonly string _id = Guid.NewGuid().ToString("N");
    private readonly List<Pickup> _pickups = [];
    private readonly List<(DateTimeOffset At, int? Level)> _levels = [];
    private readonly List<(DateTimeOffset At, bool On)> _fullLoot = [];

    /// <param name="Item">Null for mesos.</param>
    private sealed record Pickup(DateTimeOffset At, string Map, string? Item, bool Known, long Amount);

    public void Item(DateTimeOffset at, string? map, string item, bool known, long quantity) => Add(at, map, item, known, quantity);

    public void Mesos(DateTimeOffset at, string? map, long amount) => Add(at, map, null, true, amount);

    private void Add(DateTimeOffset at, string? map, string? item, bool known, long amount)
    {
        if (amount > 0 && !string.IsNullOrWhiteSpace(map)) _pickups.Add(new Pickup(at, map.Trim(), item, known, amount));
    }

    /// <summary>The character's level from now on.</summary>
    public void Level(DateTimeOffset at, int? level)
    {
        if (_levels.Count == 0 || _levels[^1].Level != level) _levels.Add((at, level));
    }

    /// <summary>
    /// Whether everything is picked up from now on. A drop goes by the kill before it, so what a kill made while it was on
    /// drops still counts as such when picked up after.
    /// </summary>
    public void FullLoot(DateTimeOffset at, bool on)
    {
        if ((_fullLoot.Count > 0 && _fullLoot[^1].On) != on) _fullLoot.Add((at, on));
    }

    private bool FullLootAt(DateTimeOffset at) => _fullLoot.LastOrDefault(x => x.At < at).On;

    /// <summary>Readings that got their real name later (<see cref="DropTracker.Resolve"/>).</summary>
    public void Renamed(IReadOnlyDictionary<string, string> names)
    {
        if (names.Count == 0) return;
        for (var i = 0; i < _pickups.Count; i++)
            if (_pickups[i] is { Known: false, Item: { } reading } p && names.TryGetValue(reading, out var real))
                _pickups[i] = p with { Item = real, Known = true };
    }

    /// <summary>The session's stretches so far, in order. Those without a kill of a known monster say nothing and are left out.</summary>
    public IReadOnlyList<DropStretch> Stretches(IReadOnlyList<MapKillLog> maps, string? gameData)
    {
        var result = new List<(int Window, DropStretch Stretch)>();
        foreach (var m in maps)
        {
            if (m.Map == KillTracker.UnknownMap || m.Kills.Count == 0) continue;
            var times = m.Kills.Select(k => k.At).Concat(m.Missed.Select(x => x.At)).Order().ToList();
            var pickups = _pickups.Where(p => MapNames.Comparer.Equals(p.Map, m.Map))
                .Select(p => (Pickup: p, Kill: KillBefore(times, p.At)))
                .Where(x => x.Kill is not null)
                // With the last kill before it, so a drop picked up just after a stretch ends stays with its kills.
                .ToLookup(x => Part(x.Kill!.Value), x => x.Pickup);
            var missed = m.Missed.ToLookup(x => Part(x.At), x => x.Count);

            foreach (var g in m.Kills.GroupBy(k => Part(k.At)))
            {
                var kills = g.Where(k => k.Mob is not null).GroupBy(k => k.Mob!).ToDictionary(x => x.Key, x => (long)x.Count());
                if (kills.Count == 0) continue;
                var items = pickups[g.Key].Where(p => p.Item is not null).ToList();
                var mesos = pickups[g.Key].Where(p => p.Item is null).ToList();
                var first = g.Min(k => k.At);
                result.Add((g.Key.Window, new DropStretch
                {
                    Day = first.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    Tracker = AppInfo.Version,
                    GameData = gameData,
                    Map = m.Map,
                    Level = _levels.LastOrDefault(l => l.At <= first).Level,
                    ExpMultiplier = m.Multiplier,
                    FullLoot = g.Key.FullLoot,
                    Party = g.Any(k => k.Regime == KillRegime.Shared) ? DropStretch.InParty
                        : g.Count(k => k.Regime == KillRegime.Solo) * 2 >= g.Count() ? DropStretch.Solo
                        : DropStretch.Unknown,
                    Kills = kills,
                    UnnamedKills = g.Count(k => k.Mob is null),
                    MissedKills = g.All(k => k.BarExact) ? missed[g.Key].Sum() : null,
                    Drops = items.Where(p => p.Known).GroupBy(p => p.Item!, StringComparer.OrdinalIgnoreCase)
                        .Select(x => new DropCount(x.Key, x.Count(), x.Sum(p => p.Amount)))
                        .OrderBy(d => d.Item, StringComparer.OrdinalIgnoreCase).ToList(),
                    UnidentifiedDrops = items.Count(p => !p.Known),
                    MesoDrops = mesos.Count,
                    Mesos = mesos.Sum(p => p.Amount),
                }));
            }
        }
        // Time slot and place in it. Final once the session is saved, which is when an id starts to matter.
        return result.GroupBy(r => r.Window).OrderBy(g => g.Key)
            .SelectMany(g => g.Select((r, i) => r.Stretch with { Id = $"{_id}-{r.Window}-{i}" })).ToList();
    }

    /// <summary>The stretch a kill goes to: its time slot, split where <see cref="FullLoot"/> was switched.</summary>
    private (int Window, bool FullLoot) Part(DateTimeOffset at) => (Window(at), FullLootAt(at));

    private int Window(DateTimeOffset at) => Math.Max(0, (int)((at - startedAt) / StretchLength));

    /// <summary>The last kill the pickup can be a drop of; null when there is none.</summary>
    private static DateTimeOffset? KillBefore(List<DateTimeOffset> kills, DateTimeOffset pickup)
    {
        var i = kills.BinarySearch(pickup + ReadingSlack);
        // The index of the first later kill, when none is at that very time.
        i = i >= 0 ? i : ~i - 1;
        return i >= 0 && pickup - kills[i] <= MaxPickupDelay ? kills[i] : null;
    }
}
