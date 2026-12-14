using System.Collections.Concurrent;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.GameData;

/// <summary>
/// Which item names can drop on a map, for snapping uncertain pickup readings (a reading that matches a name exactly is
/// taken wherever it is). 2026-12-13: on a Wild Boar map, a misread "Wild Boar Tooth" snapped to "Cerebes' Tooth" and
/// "Firewood" to an item no monster there drops.
/// <list type="number">
/// <item>The drop table (<see cref="DropTable"/>): what the map's monsters drop fits.</item>
/// <item>An Etc item named after one of the map's monsters ("Wild Boar Tooth") fits, also when the table misses it.</item>
/// <item>When the table knows every monster on the map, nothing else fits.</item>
/// <item>Otherwise (a Classic-only monster the table doesn't have), anything fits except an item named after a monster
/// that isn't there ("Cerebes' Tooth").</item>
/// </list>
/// Names the game data doesn't have (typed into the price book) always fit, and so does anything while the map's
/// monsters aren't known.
/// </summary>
public sealed class DropVocabulary
{
    private readonly HashSet<string> _mobs;
    private readonly Dictionary<string, string> _ownerOf; // Etc item name → the monster it is named after (key form)
    private readonly HashSet<string> _items = new(StringComparer.OrdinalIgnoreCase); // every item that can drop
    private readonly IReadOnlyDictionary<string, IReadOnlyCollection<string>> _byTab;
    private readonly DropTable _table;
    private readonly ConcurrentDictionary<string, Here> _forMap = new(StringComparer.Ordinal);

    /// <summary>What can drop on one map (one set of monsters).</summary>
    private sealed record Here(HashSet<string> Mobs, HashSet<string> Drops, bool AllInTable, IReadOnlyList<string> Own,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>> ByTab);

    /// <param name="mobNames">Every monster's name.</param>
    /// <param name="items">Every item.</param>
    /// <param name="table">What monsters drop; null: <see cref="DropTable.BuiltIn"/>.</param>
    public DropVocabulary(IEnumerable<string> mobNames, IEnumerable<GameItem> items, DropTable? table = null)
    {
        _table = table ?? DropTable.BuiltIn;
        _mobs = mobNames.Select(Key).Where(k => k.Length > 0).ToHashSet();
        var drops = items.Where(i => i.CanDrop).ToList();
        foreach (var i in drops) _items.Add(i.Name.Trim());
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

    /// <summary>The monster (in <see cref="Key"/> form) an Etc item is named after, if any.</summary>
    public string? NamedAfter(string item) => _ownerOf.GetValueOrDefault(item.Trim());

    /// <summary>Whether an item can drop where these monsters live (see the class summary).</summary>
    public bool Fits(string item, IReadOnlyCollection<MobInfo>? mobsHere) =>
        mobsHere is not { Count: > 0 } || Fits(item.Trim(), ForMap(mobsHere));

    private bool Fits(string item, Here here)
    {
        if (!_items.Contains(item) || here.Drops.Contains(item)) return true;
        var owner = NamedAfter(item);
        if (owner is not null && here.Mobs.Contains(owner)) return true;
        if (here.AllInTable) return false;
        return owner is null;
    }

    /// <summary>
    /// The likeliest drops here: what the drop table says these monsters drop, and the items named after them. Empty
    /// with none known.
    /// </summary>
    public IReadOnlyList<string> OwnDrops(IReadOnlyCollection<MobInfo>? mobsHere) => mobsHere is { Count: > 0 } ? ForMap(mobsHere).Own : [];

    /// <summary>The names of <paramref name="names"/> that <see cref="Fits"/> here (which may hold names the game data lacks).</summary>
    public IEnumerable<string> Fitting(IEnumerable<string> names, IReadOnlyCollection<MobInfo>? mobsHere)
    {
        if (mobsHere is not { Count: > 0 }) return names;
        var here = ForMap(mobsHere);
        return names.Where(n => Fits(n.Trim(), here));
    }

    /// <summary>The drop names by inventory tab, without those that can't drop here.</summary>
    public IReadOnlyDictionary<string, IReadOnlyCollection<string>> ByTab(IReadOnlyCollection<MobInfo>? mobsHere) =>
        mobsHere is { Count: > 0 } ? ForMap(mobsHere).ByTab : _byTab;

    /// <summary>Whether the drop table knows every one of these monsters (else the looser rule applies).</summary>
    public bool AllInTable(IReadOnlyCollection<MobInfo> mobsHere) => mobsHere.Count > 0 && ForMap(mobsHere).AllInTable;

    private Here ForMap(IReadOnlyCollection<MobInfo> mobsHere)
    {
        var names = mobsHere.Select(m => m.Name).DistinctBy(Key).OrderBy(Key).ToList();
        return _forMap.GetOrAdd(string.Join('|', names.Select(Key)), _ =>
        {
            var mobs = names.Select(Key).ToHashSet();
            var lists = names.Select(n => _table.DropsOf(n)).ToList();
            var drops = new HashSet<string>(lists.Where(l => l is not null).SelectMany(l => l!), StringComparer.OrdinalIgnoreCase);
            var partial = new Here(mobs, drops, lists.All(l => l is not null), [], _byTab);
            var own = drops.Concat(_ownerOf.Where(kv => mobs.Contains(kv.Value)).Select(kv => kv.Key))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var byTab = _byTab.ToDictionary(kv => kv.Key,
                kv => (IReadOnlyCollection<string>)kv.Value.Where(n => Fits(n.Trim(), partial)).ToList());
            return partial with { Own = own, ByTab = byTab };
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
