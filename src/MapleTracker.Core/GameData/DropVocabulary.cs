using System.Collections.Concurrent;
using MapleTracker.Core.Sharing.Totals;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.GameData;

/// <summary>
/// Which items are expected to drop on a map. A pickup's name read with doubt is only ever taken as an expected item;
/// any other real item needs a sure reading (see <see cref="TrackerSession"/>). Before this, uncertain readings snapped
/// to whatever real name was closest, out of every item in the game files, unreleased ones included (2026-12: drops from
/// the wrong monster and items not in the game yet). Expected are:
/// <list type="number">
/// <item>what the drop table says the map's monsters drop (<see cref="DropTable"/>);</item>
/// <item>Etc items named after one of the map's monsters ("Wild Boar Tooth"), also when the table misses it;</item>
/// <item>what this player has learned drops there, or everywhere (<see cref="LearnedDrops"/>): Classic World's own
/// monsters and events, which the table doesn't know;</item>
/// <item>what everyone's totals say the map's monsters really drop, with strong evidence
/// (<see cref="SharedDropRates.StrongDropsOf"/>), only when they were made in this build of the game data and only names it has.
/// They only widen what an uncertain reading may be; a sure reading is never overruled by them;</item>
/// <item>names the game data doesn't have (typed into the price book).</item>
/// </list>
/// While the map's monsters aren't known (map not read yet, or its details not loaded), every item some monster in the
/// table drops is expected, and every learned item.
/// </summary>
public sealed class DropVocabulary
{
    private readonly HashSet<string> _mobs;
    private readonly Dictionary<string, string> _ownerOf; // Etc item name → the monster it is named after (key form)
    private readonly HashSet<string> _items = new(StringComparer.OrdinalIgnoreCase); // every item that can drop
    private readonly IReadOnlyList<string> _tableItems; // items some monster in the table drops
    private readonly DropTable _table;
    // What the drop table and the monsters' names say drops on a map, by its set of monsters.
    private readonly ConcurrentDictionary<string, HashSet<string>> _forMap = new(StringComparer.Ordinal);

    /// <param name="mobNames">Every monster's name.</param>
    /// <param name="items">Every item.</param>
    /// <param name="table">What monsters drop; null: <see cref="DropTable.BuiltIn"/>.</param>
    /// <param name="build">The game data build the names are from ("3.1"): everyone's totals are used only when made in it.</param>
    public DropVocabulary(IEnumerable<string> mobNames, IEnumerable<GameItem> items, DropTable? table = null, string? build = null)
    {
        Build = build;
        _table = table ?? DropTable.BuiltIn;
        _mobs = mobNames.Select(Key).Where(k => k.Length > 0).ToHashSet();
        var drops = items.Where(i => i.CanDrop).ToList();
        foreach (var i in drops) _items.Add(i.Name.Trim());
        _ownerOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in drops.Where(i => i.Category == "Etc"))
            if (OwnerKey(item.Name) is { } owner) _ownerOf.TryAdd(item.Name.Trim(), owner);
        _tableItems = _items.Where(_table.IsDropped).ToList();
    }

    /// <summary>The game data build the names are from; null when not known (then everyone's totals are not used).</summary>
    public string? Build { get; }

    /// <summary>Everyone's drop rates when they were made in this build; null otherwise (a mismatched build is ignored).</summary>
    private SharedDropRates? Matching(SharedDropRates? shared) => shared is not null && Build is not null && shared.GameData == Build ? shared : null;

    /// <summary>The game data's items that everyone's totals say these monsters drop, with strong evidence.</summary>
    private IEnumerable<string> SharedOn(IReadOnlyCollection<MobInfo>? mobsHere, SharedDropRates? shared) =>
        Matching(shared) is { } s && mobsHere is { Count: > 0 } ? s.StrongDropsOf(mobsHere.Select(m => m.Name)).Where(_items.Contains) : [];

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

    /// <summary>The monster (in <see cref="Key"/> form) an Etc item is named after, if any.</summary>
    public string? NamedAfter(string item) => _ownerOf.GetValueOrDefault(item.Trim());

    /// <summary>Whether the game data has an item of this name that can drop.</summary>
    public bool IsItem(string name) => _items.Contains(name.Trim());

    /// <summary>Whether the item is expected to drop on this map (see the class summary).</summary>
    /// <param name="map">The map as the minimap reads it; null when not known.</param>
    /// <param name="mobsHere">Its monsters; null or empty when not known.</param>
    /// <param name="shared">Everyone's drop rates; null when not downloaded (or not live).</param>
    public bool Expected(string item, string? map, IReadOnlyCollection<MobInfo>? mobsHere, LearnedDrops? learned, SharedDropRates? shared = null)
    {
        item = item.Trim();
        if (!_items.Contains(item)) return true;
        if (learned?.Known(map, item) == true) return true;
        if (SharedOn(mobsHere, shared).Contains(item, StringComparer.OrdinalIgnoreCase)) return true;
        if (mobsHere is not { Count: > 0 }) return _table.IsDropped(item);
        return ForMap(mobsHere).Contains(item);
    }

    /// <summary>The game data's items expected on this map (see the class summary).</summary>
    public IReadOnlyList<string> ExpectedNames(string? map, IReadOnlyCollection<MobInfo>? mobsHere, LearnedDrops? learned,
        SharedDropRates? shared = null)
    {
        IEnumerable<string> own = mobsHere is { Count: > 0 } ? ForMap(mobsHere) : _tableItems;
        var learnedHere = learned?.KnownOn(mobsHere is { Count: > 0 } ? map : null) ?? [];
        return own.Concat(learnedHere.Where(_items.Contains)).Concat(SharedOn(mobsHere, shared))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private HashSet<string> ForMap(IReadOnlyCollection<MobInfo> mobsHere)
    {
        var names = mobsHere.Select(m => m.Name).DistinctBy(Key).OrderBy(Key).ToList();
        return _forMap.GetOrAdd(string.Join('|', names.Select(Key)), _ =>
        {
            var mobs = names.Select(Key).ToHashSet();
            var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var list in names.Select(n => _table.DropsOf(n)).Where(l => l is not null))
                own.UnionWith(list!.Where(_items.Contains));
            own.UnionWith(_ownerOf.Where(kv => mobs.Contains(kv.Value)).Select(kv => kv.Key));
            return own;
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
