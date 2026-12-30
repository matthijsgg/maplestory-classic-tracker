using System.Collections.Concurrent;
using MapleTracker.Core.Parsing;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.GameData;

/// <summary>
/// One build's game data, for the tracker to ask without waiting. The lists (monsters, items, maps) are loaded once;
/// details (a map's monsters, a monster's EXP, an item's price and icon) are read from the cache, or fetched in the
/// background the first time they are asked for: until then the answer is null, and <see cref="Updated"/> says when
/// it arrived. Safe to use from any thread.
/// </summary>
public sealed class GameDataStore
{
    /// <summary>A detail that couldn't be had (offline, blocked) is asked for again after this.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    /// <summary>A map name that fits more maps than this (in one region) names none.</summary>
    public const int MaxSameNameMaps = 3;

    private readonly GameDataClient _client;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, GameItem> _itemByName;
    private readonly Dictionary<int, GameItem> _itemById;
    private readonly Dictionary<string, List<GameMapInfo>> _mapsByKey;

    // Details by path ("map/40"): the parsed value once loaded, or null while it isn't there.
    private readonly ConcurrentDictionary<string, object?> _details = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _failedAt = new();
    private readonly ConcurrentDictionary<string, byte> _fetching = new();
    private readonly ConcurrentDictionary<string, IReadOnlyList<MobInfo>> _mobsOnMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string?> _mapNameFor = new(StringComparer.Ordinal);

    private GameDataStore(GameDataClient client, string version, IReadOnlyList<GameMobInfo> mobs, IReadOnlyList<GameItem> items,
        IReadOnlyList<GameMapInfo> maps, TimeProvider? time)
    {
        _client = client;
        _time = time ?? TimeProvider.System;
        Version = version;
        Mobs = mobs;
        Items = items;
        Maps = maps;
        _itemById = items.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
        // One name can be several items (two "Red Potion"s): the one that can drop, then the lowest id.
        _itemByName = items.GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(i => i.CanDrop).ThenBy(i => i.Id).First(), StringComparer.OrdinalIgnoreCase);
        _mapsByKey = maps.GroupBy(m => MapNames.Key(m.Name)).ToDictionary(g => g.Key, g => g.ToList());
        MapNameIndex = new GameMapNames(version, maps);
        DropNames = items.Where(i => i.CanDrop).Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        DropNamesByTab = DropNamesByTabOf(items);
        Vocabulary = new DropVocabulary(mobs.Select(m => m.Name), items, build: version);
    }

    /// <summary>The names of the items that can drop, by the inventory tab they go to ("Equip", "Use", "Etc", "Setup").</summary>
    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> DropNamesByTabOf(IEnumerable<GameItem> items) =>
        items.Where(i => i.CanDrop).GroupBy(i => i.Category)
            .ToDictionary(g => g.Key,
                g => (IReadOnlyCollection<string>)g.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList());

    /// <summary>
    /// Loads a build's lists (from the cache, else fetched: 3 requests the first time). Null when none of them can be
    /// had. Once loaded, the caches of older builds are removed.
    /// </summary>
    public static async Task<GameDataStore?> LoadAsync(GameDataClient client, string version, TimeProvider? time = null,
        CancellationToken ct = default)
    {
        var mobs = await client.GetAsync(version, "mob", ct).ConfigureAwait(false);
        var items = await client.GetAsync(version, "item", ct).ConfigureAwait(false);
        var maps = await client.GetAsync(version, "map", ct).ConfigureAwait(false);
        if (mobs is null && items is null && maps is null) return null;
        var store = new GameDataStore(client, version,
            mobs is null ? [] : GameDataJson.Mobs(mobs),
            items is null ? [] : GameDataJson.Items(items),
            maps is null ? [] : GameDataJson.Maps(maps), time);
        if (mobs is not null && items is not null && maps is not null) client.RemoveOtherVersions(version);
        return store;
    }

    /// <summary>For tests: a store over lists already parsed.</summary>
    internal static GameDataStore For(GameDataClient client, string version, IReadOnlyList<GameMobInfo> mobs,
        IReadOnlyList<GameItem> items, IReadOnlyList<GameMapInfo> maps, TimeProvider? time = null) =>
        new(client, version, mobs, items, maps, time);

    public string Version { get; }
    public IReadOnlyList<GameMobInfo> Mobs { get; }
    public IReadOnlyList<GameItem> Items { get; }
    public IReadOnlyList<GameMapInfo> Maps { get; }

    /// <summary>The build's map names, to name a saved reading's map as shared totals do (<see cref="GameMapNames.Canonical"/>).</summary>
    public GameMapNames MapNameIndex { get; }

    /// <summary>The names of items that can be looted (not Cash), to snap misread pickup names to.</summary>
    public IReadOnlyList<string> DropNames { get; }

    /// <summary><see cref="DropNames"/> by inventory tab: the names the pickup log's item lines are read as.</summary>
    public IReadOnlyDictionary<string, IReadOnlyCollection<string>> DropNamesByTab { get; }

    /// <summary>Which drop names fit a map: items named after a monster drop only where it lives.</summary>
    public DropVocabulary Vocabulary { get; }

    /// <summary>A detail asked for earlier has arrived. Raised on a background thread.</summary>
    public event Action? Updated;

    // ── Items ──────────────────────────────────────────────────────────────────────────────────────────────

    public GameItem? Item(string name) => _itemByName.GetValueOrDefault(name.Trim());

    public GameItem? Item(int id) => _itemById.GetValueOrDefault(id);

    /// <summary>A potion or food (<see cref="GameItem.IsConsumable"/>).</summary>
    public bool IsConsumable(string name) => Item(name)?.IsConsumable == true;

    /// <summary>The item's details (price, effect, icon); null until they are loaded (asked for now).</summary>
    public GameItemDetail? ItemDetail(int id) => Detail($"item/{id}", GameDataJson.Item);

    /// <summary>What an NPC pays for one ("Sells to NPCs for"); null for an unknown item or until its details are loaded.</summary>
    public long? NpcSellPrice(string name) => Item(name) is { } item ? ItemDetail(item.Id)?.NpcSellPrice : null;

    // ── Maps and monsters ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The maps a minimap reading is of: "Region: Map" (the region is maplestory.io's street name) or just "Map".
    /// Names are compared as <see cref="MapNames.Same"/> does, so OCR mistakes in spacing and look-alike letters don't
    /// matter. Map names repeat ("Mushroom Town" is three maps), so without a region a name counts only when it is one
    /// map; with one, up to <see cref="MaxSameNameMaps"/> maps of the same name in that region count together.
    /// </summary>
    public IReadOnlyList<GameMapInfo> FindMaps(string reading)
    {
        var (region, name) = SplitMapName(reading);
        if (!_mapsByKey.TryGetValue(MapNames.Key(name), out var named)) return [];
        if (region is null) return named.Count == 1 ? named : [];
        var inRegion = named.Where(m => MapNames.Same(m.StreetName, region)).ToList();
        return inRegion.Count is > 0 and <= MaxSameNameMaps ? inRegion : [];
    }

    /// <summary>
    /// A minimap reading spelled as the game data spells it: "D unoeon: Ant Tunnel l" → "Dungeon: Ant Tunnel I". OCR
    /// mistakes are allowed, about one letter in six in the name and one in four in the region (regions are few and
    /// far apart), as long as one spelling fits best. A region read past fixing is left to the name, if that name is
    /// in one region only. A reading without a region stays without one. Null when no map fits, or several fit
    /// equally well.
    /// </summary>
    public string? CorrectMapName(string reading) => _mapNameFor.GetOrAdd(reading.Trim(), FitMapName);

    private string? FitMapName(string reading)
    {
        var (region, name) = SplitMapName(reading);
        var nameKey = MapNames.Key(name);
        if (nameKey.Length == 0) return null;
        if (region is null) return OneOf(BestFits(nameKey, null).Select(m => m.Name));
        var fits = BestFits(nameKey, MapNames.Key(region));
        if (fits.Count == 0) fits = BestFits(nameKey, null);
        return OneOf(fits.Select(m => string.IsNullOrEmpty(m.StreetName) ? m.Name : $"{m.StreetName}: {m.Name}"));

        static string? OneOf(IEnumerable<string> names) => names.Distinct().ToList() is [var one] ? one : null;
    }

    /// <summary>The maps closest to a reading's name (and region, when given), within the OCR mistakes allowed.</summary>
    private List<GameMapInfo> BestFits(string nameKey, string? regionKey)
    {
        var best = int.MaxValue;
        var fits = new List<GameMapInfo>();
        foreach (var m in Maps)
        {
            var d = FuzzyText.Distance(nameKey, MapNames.Key(m.Name));
            if (d > nameKey.Length / 6) continue;
            if (regionKey is not null)
            {
                var r = FuzzyText.Distance(regionKey, MapNames.Key(m.StreetName));
                if (r > regionKey.Length / 4) continue;
                d += r;
            }
            if (d < best)
            {
                best = d;
                fits.Clear();
            }
            if (d == best) fits.Add(m);
        }
        return fits;
    }

    /// <summary>"Victoria Road: Henesys Hunting Ground I" → (region, map); a name without a region → (null, name).</summary>
    public static (string? Region, string Map) SplitMapName(string reading)
    {
        var text = reading.Trim();
        var split = text.IndexOf(": ", StringComparison.Ordinal);
        return split > 0 ? (text[..split].Trim(), text[(split + 2)..].Trim()) : (null, text);
    }

    public GameMap? MapDetail(int id) => Detail($"map/{id}", GameDataJson.Map);

    public GameMob? Mob(int id) => Detail($"mob/{id}", GameDataJson.Mob);

    /// <summary>A monster's details if they are on this PC already; never asks for them.</summary>
    public GameMob? KnownMob(int id) => Detail($"mob/{id}", GameDataJson.Mob, fetch: false);

    /// <summary>
    /// The monsters that spawn on a map, with the EXP each gives a solo player, to name kills by. Null for a map not
    /// in the data, and until its details and its monsters' are loaded (asked for now; a few seconds the first time).
    /// A reading that fits several maps (<see cref="CandidateMaps"/>) gives all their monsters, each with the maps it
    /// lives on (<see cref="MobInfo.Maps"/>), for the kills to pick the map by.
    /// </summary>
    public IReadOnlyList<MobInfo>? MobsOnMap(string reading)
    {
        if (_mobsOnMap.TryGetValue(reading, out var known)) return known;
        var maps = CandidateMaps(reading);
        if (maps.Count == 0) return null;
        var details = maps.Select(m => (m.Id, Detail: MapDetail(m.Id))).ToList();
        if (details.Any(d => d.Detail is null)) return null;
        var mobs = new List<MobInfo>();
        var waiting = false;
        foreach (var group in details.SelectMany(d => d.Detail!.MobIds.Select(mob => (Mob: mob, Map: d.Id))).GroupBy(x => x.Mob))
        {
            if (Mob(group.Key) is { } mob)
                mobs.Add(new MobInfo(mob.Name, mob.Exp) { Maps = group.Select(x => x.Map).Distinct().ToList() });
            else waiting |= !IsMissing($"mob/{group.Key}");
        }
        if (waiting) return null;
        var list = mobs.GroupBy(m => (m.Name, m.Exp))
            .Select(g => g.First() with { Maps = g.SelectMany(m => m.Maps).Distinct().Order().ToList() })
            .OrderBy(m => m.Exp).ThenBy(m => m.Name).ToList();
        _mobsOnMap[reading] = list;
        return list;
    }

    /// <summary>
    /// The maps a reading may be of, to look up monsters by: <see cref="FindMaps"/>, else that of the reading as the
    /// game data spells it (<see cref="CorrectMapName"/>), else, for a name without a region, the maps of that name
    /// when there are no more than <see cref="MaxSameNameMaps"/>: the kills on it tell which it is.
    /// </summary>
    public IReadOnlyList<GameMapInfo> CandidateMaps(string reading)
    {
        if (FindMaps(reading) is { Count: > 0 } found) return found;
        var corrected = CorrectMapName(reading);
        if (corrected is not null && FindMaps(corrected) is { Count: > 0 } fixedUp) return fixedUp;
        var (region, name) = SplitMapName(corrected ?? reading);
        if (region is null && _mapsByKey.TryGetValue(MapNames.Key(name), out var named) && named.Count <= MaxSameNameMaps)
            return named;
        return [];
    }

    // ── Scenery ────────────────────────────────────────────────────────────────────────────────────────────

    private readonly ConcurrentDictionary<int, MapScene> _scenes = new();
    private readonly ConcurrentDictionary<int, DateTimeOffset> _sceneFailedAt = new();
    private readonly ConcurrentDictionary<int, byte> _sceneLoading = new();

    /// <summary>
    /// The scenery behind the map a reading is of (<see cref="MapSceneLoader"/>); when it fits several maps of one name, the first's.
    /// Null for a map not in the data, and until it has loaded (asked for now: a minute or two the first time, as the requests are
    /// paced; from the cache after that). Only asked for when a session picture shows the map. When the map's own background doesn't
    /// fill a wide picture (<see cref="MapScene.WideView"/>), it is shown first and then swapped for the background of the nearest
    /// map that does (<see cref="BackdropAsync"/>), under the map's own ground.
    /// </summary>
    public MapScene? SceneFor(string reading)
    {
        if (CandidateMaps(reading) is not [var map, ..]) return null;
        if (_scenes.TryGetValue(map.Id, out var scene)) return scene;
        if (_sceneFailedAt.TryGetValue(map.Id, out var failed) && _time.GetUtcNow() - failed < RetryAfter) return null;
        if (!_sceneLoading.TryAdd(map.Id, 0)) return null;
        _ = Task.Run(async () =>
        {
            try
            {
                if (await MapSceneLoader.LoadAsync(_client, Version, map.Id).ConfigureAwait(false) is { } loaded)
                {
                    _scenes[map.Id] = loaded;
                    _sceneFailedAt.TryRemove(map.Id, out _);
                    Updated?.Invoke();
                    if (loaded.FilledWidth() < MapScene.WideView && await BackdropAsync(map.Id).ConfigureAwait(false) is { } backdrop)
                    {
                        _scenes[map.Id] = loaded with { Layers = backdrop.Layers, Ground = loaded.Ground ?? backdrop.Ground, LayersFrom = backdrop.MapId };
                        Updated?.Invoke();
                    }
                }
                else _sceneFailedAt[map.Id] = _time.GetUtcNow();
            }
            catch (Exception)
            {
                _sceneFailedAt[map.Id] = _time.GetUtcNow();
            }
            finally
            {
                _sceneLoading.TryRemove(map.Id, out _);
            }
        });
        return null;
    }

    /// <summary>How many portals away a background is looked for (<see cref="BackdropAsync"/>).</summary>
    public const int MaxBackdropSteps = 2;

    /// <summary>How many maps' scenery is read at most looking for one (each can take a minute or so the first time).</summary>
    public const int MaxBackdropMaps = 6;

    /// <summary>
    /// The scenery of the nearest map whose background fills a wide picture: the maps the map's portals lead to, in the order it
    /// lists them, then theirs, up to <see cref="MaxBackdropSteps"/> portals away and <see cref="MaxBackdropMaps"/> maps. A dungeon's
    /// narrow rooms mostly lead back to the open map they are reached from, which looks the same and is wide. Null when none does,
    /// or the data can't be had now (asked again when the app runs next).
    /// </summary>
    private async Task<MapScene?> BackdropAsync(int mapId)
    {
        var seen = new HashSet<int> { mapId };
        var ring = new List<int> { mapId };
        var read = 0;
        for (var step = 0; step < MaxBackdropSteps && ring.Count > 0; step++)
        {
            var next = new List<int>();
            foreach (var from in ring)
                if (await _client.GetAsync(Version, $"map/{from}").ConfigureAwait(false) is { } json)
                    next.AddRange(GameDataJson.MapExits(json).Where(seen.Add));
            foreach (var id in next)
            {
                if (++read > MaxBackdropMaps) return null;
                if (await MapSceneLoader.LoadAsync(_client, Version, id).ConfigureAwait(false) is not { } scene) return null;
                if (scene.FilledWidth() >= MapScene.WideView) return scene;
            }
            ring = next;
        }
        return null;
    }

    /// <summary>The scenery of the map a reading is of is being downloaded now.</summary>
    public bool SceneLoading(string reading) => CandidateMaps(reading) is [var map, ..] && _sceneLoading.ContainsKey(map.Id);

    // ── Details ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A detail from memory, else from the cache on disk, else null while it is fetched in the background.</summary>
    private T? Detail<T>(string path, Func<string, T?> parse, bool fetch = true) where T : class
    {
        if (_details.TryGetValue(path, out var value)) return value as T;
        if (_client.Cached(Version, path) is { } cached)
        {
            var parsed = parse(cached);
            _details[path] = parsed;
            return parsed;
        }
        if (fetch) Fetch(path, parse);
        return null;
    }

    /// <summary>Asked for and not to be had (not in the data, or the network said no): not waited for.</summary>
    private bool IsMissing(string path) =>
        _failedAt.ContainsKey(path) || _details.TryGetValue(path, out var value) && value is null;

    private void Fetch<T>(string path, Func<string, T?> parse) where T : class
    {
        if (_failedAt.TryGetValue(path, out var failed) && _time.GetUtcNow() - failed < RetryAfter) return;
        if (!_fetching.TryAdd(path, 0)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var body = await _client.GetAsync(Version, path).ConfigureAwait(false);
                if (body is null)
                {
                    _failedAt[path] = _time.GetUtcNow();
                    return;
                }
                _failedAt.TryRemove(path, out _);
                _details[path] = parse(body);
                Updated?.Invoke();
            }
            catch (Exception)
            {
                _failedAt[path] = _time.GetUtcNow();
            }
            finally
            {
                _fetching.TryRemove(path, out _);
            }
        });
    }

    /// <summary>Waits until no detail is being fetched (tests).</summary>
    internal async Task IdleAsync()
    {
        while (!_fetching.IsEmpty || !_sceneLoading.IsEmpty) await Task.Delay(5).ConfigureAwait(false);
    }
}
