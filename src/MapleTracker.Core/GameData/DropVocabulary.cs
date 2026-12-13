using System.Collections.Concurrent;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.GameData;

/// <summary>
/// Which item names fit a map, for snapping uncertain pickup readings. The game data has no drop tables, but most
/// monster drops are named after their monster ("Wild Boar Tooth", "Cerebes' Tooth", "Jr. Necki Skin"). Such an item
/// only drops where its monster lives: on a map whose monsters are known, an item named after a monster that isn't
/// there is not a possible reading (2026-12-13: a misread "Wild Boar Tooth" snapped to "Cerebes' Tooth"). Items named
/// after no monster (potions, ores, "Firewood", equipment) fit anywhere.
/// </summary>
public sealed class DropVocabulary
{
    private readonly HashSet<string> _mobs;
    private readonly Dictionary<string, string> _ownerOf; // Etc item name → the monster it is named after (key form)
    private readonly IReadOnlyDictionary<string, IReadOnlyCollection<string>> _byTab;
    private readonly ConcurrentDictionary<string, (IReadOnlyList<string> Own,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>> ByTab)> _forMap = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="mobNames">Every monster's name.</param>
    /// <param name="items">Every item that can drop.</param>
    public DropVocabulary(IEnumerable<string> mobNames, IEnumerable<GameItem> items)
    {
        _mobs = mobNames.Select(Key).Where(k => k.Length > 0).ToHashSet();
        var drops = items.Where(i => i.CanDrop).ToList();
        _ownerOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in drops.Where(i => i.Category == "Etc"))
            if (OwnerKey(item.Name) is { } owner) _ownerOf.TryAdd(item.Name.Trim(), owner);
        _byTab = GameDataStore.DropNamesByTabOf(drops);
    }

    /// <summary>The monster (in <see cref="Key"/> form) an Etc item is named after: the longest one its name starts with.</summary>
    private string? OwnerKey(string item)
    {
        var words = item.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // The whole name is never its own monster's name plus nothing ("Snail" is no drop of a Snail).
        for (var n = words.Length - 1; n >= 1; n--)
        {
            var key = Key(string.Join(' ', words.Take(n)));
            if (_mobs.Contains(key)) return key;
        }
        return null;
    }

    /// <summary>Whether an Etc item is named after a monster (any monster).</summary>
    public string? NamedAfter(string item) => _ownerOf.GetValueOrDefault(item.Trim());

    /// <summary>
    /// Whether an item can drop where these monsters live: it is named after one of them, or after none. With no
    /// monsters known, anything can.
    /// </summary>
    public bool Fits(string item, IReadOnlyCollection<MobInfo>? mobsHere)
    {
        if (mobsHere is not { Count: > 0 } || NamedAfter(item) is not { } owner) return true;
        return mobsHere.Any(m => Key(m.Name) == owner);
    }

    /// <summary>The items named after these monsters: the likeliest drops here. Empty with none known.</summary>
    public IReadOnlyList<string> OwnDrops(IReadOnlyCollection<MobInfo>? mobsHere) => ForMap(mobsHere).Own;

    /// <summary>Every name that <see cref="Fits"/> here, as a filter over <paramref name="names"/> (which may hold names the game data lacks).</summary>
    public IEnumerable<string> Fitting(IEnumerable<string> names, IReadOnlyCollection<MobInfo>? mobsHere) =>
        mobsHere is { Count: > 0 } ? names.Where(n => Fits(n, mobsHere)) : names;

    /// <summary>The drop names by inventory tab, without those that can't drop here.</summary>
    public IReadOnlyDictionary<string, IReadOnlyCollection<string>> ByTab(IReadOnlyCollection<MobInfo>? mobsHere) =>
        mobsHere is { Count: > 0 } ? ForMap(mobsHere).ByTab : _byTab;

    private (IReadOnlyList<string> Own, IReadOnlyDictionary<string, IReadOnlyCollection<string>> ByTab)
        ForMap(IReadOnlyCollection<MobInfo>? mobsHere)
    {
        if (mobsHere is not { Count: > 0 }) return ([], _byTab);
        var key = string.Join('|', mobsHere.Select(m => Key(m.Name)).Distinct().Order());
        return _forMap.GetOrAdd(key, _ =>
        {
            var here = key.Split('|').ToHashSet();
            var own = _ownerOf.Where(kv => here.Contains(kv.Value)).Select(kv => kv.Key).ToList();
            var byTab = _byTab.ToDictionary(kv => kv.Key,
                kv => (IReadOnlyCollection<string>)kv.Value.Where(n => NamedAfter(n) is not { } o || here.Contains(o)).ToList());
            return (own, byTab);
        });
    }

    /// <summary>A name compared loosely: lower case, without possessives and dots ("Cerebes' " and "Cerebes", "Jr. Necki" and "Jr Necki").</summary>
    internal static string Key(string name)
    {
        var words = name.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.EndsWith("'s", StringComparison.Ordinal) ? w[..^2] : w.TrimEnd('\''))
            .Select(w => w.Replace(".", ""))
            .Where(w => w.Length > 0);
        return string.Join(' ', words);
    }
}
