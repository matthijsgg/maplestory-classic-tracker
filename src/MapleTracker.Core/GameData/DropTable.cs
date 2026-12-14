using System.Reflection;
using System.Text.Json;

namespace MapleTracker.Core.GameData;

/// <summary>
/// What each monster drops, and what NPC shops charge for potions and food: maplestory.io has neither. Both come from
/// HeavenMS's v83 data (a server emulator's database, close to but not exactly Classic World's), matched to Classic
/// World's monster and item names by tools/DropTable/generate.py, and are built into the app.
/// </summary>
public sealed class DropTable
{
    private readonly Dictionary<string, HashSet<string>> _drops; // monster key (DropVocabulary.Key) → item names
    private readonly HashSet<string> _dropped = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="drops">Monster name → the names of the items it drops.</param>
    public DropTable(IReadOnlyDictionary<string, IReadOnlyList<string>> drops)
    {
        _drops = new Dictionary<string, HashSet<string>>();
        foreach (var (mob, items) in drops)
        {
            var key = DropVocabulary.Key(mob);
            if (!_drops.TryGetValue(key, out var set)) _drops[key] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                set.Add(item.Trim());
                _dropped.Add(item.Trim());
            }
        }
    }

    /// <summary>The built-in table (empty if it can't be read).</summary>
    public static DropTable BuiltIn => _builtIn.Value;

    private static readonly Lazy<DropTable> _builtIn = new(() =>
        new DropTable(Resource<Dictionary<string, List<string>>>("drops.json")?
            .ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value) ?? new Dictionary<string, IReadOnlyList<string>>()));

    /// <summary>The items a monster drops; null when the table doesn't know the monster.</summary>
    public IReadOnlySet<string>? DropsOf(string mob) => _drops.GetValueOrDefault(DropVocabulary.Key(mob));

    /// <summary>Whether any monster in the table drops the item.</summary>
    public bool IsDropped(string item) => _dropped.Contains(item.Trim());

    internal static T? Resource<T>(string name) where T : class
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MapleTracker.Core.GameData." + name);
            return stream is null ? null : JsonSerializer.Deserialize<T>(stream);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// What NPC shops charge for a potion or food item: the median over the shops that sell it (HeavenMS's shop data,
/// see <see cref="DropTable"/>). Used when nothing better (a typed-in price, the imported potion and food list) has one.
/// </summary>
public static class ShopPrices
{
    private static readonly Lazy<Dictionary<string, long>> _prices = new(() =>
        new Dictionary<string, long>(DropTable.Resource<Dictionary<string, long>>("shop-prices.json") ?? [], StringComparer.OrdinalIgnoreCase));

    /// <summary>What one costs in an NPC shop; null when no shop sells it.</summary>
    public static long? Get(string item) => _prices.Value.TryGetValue(item.Trim(), out var price) ? price : null;

    public static int Count => _prices.Value.Count;
}
