using System.Text.Json;
using System.Text.Json.Serialization;
using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Pricing;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConsumableKind
{
    Potion,
    Food,
}

/// <summary>A stat raised for a while (Attack Power +12, ACC −5).</summary>
public sealed record StatBuff(string Stat, int Amount);

/// <summary>
/// What a consumable does. HP/MP restore a fixed amount, HpPercent/MpPercent a share of the maximum. Buffs last
/// <see cref="BuffMinutes"/>. Negative values are possible (a brew that costs HP).
/// </summary>
public sealed record ConsumableEffect(
    int Hp = 0,
    int Mp = 0,
    int HpPercent = 0,
    int MpPercent = 0,
    IReadOnlyList<StatBuff>? Buffs = null,
    int? BuffMinutes = null);

/// <summary>A shop selling an item: the map it stands on (as the minimap shows it) and its price for one.</summary>
public sealed record ShopOffer(string Map, long Price);

/// <summary>A potion or food from the user's list.</summary>
/// <param name="NpcSellPrice">What an NPC pays for one.</param>
/// <param name="Shops">Where it's sold; empty when the list names no shops.</param>
/// <param name="ItemId">The game's item id (2000000 is Red Potion), if the list gives it.</param>
public sealed record ConsumableItem(
    string Name,
    ConsumableKind Kind,
    ConsumableEffect Effect,
    long? NpcSellPrice,
    IReadOnlyList<ShopOffer> Shops,
    int? ItemId = null);

/// <summary>
/// The user's potions and food, imported from a CSV (<see cref="ConsumableCsv"/>) and kept on this PC
/// (%APPDATA%\maplestory-classic-tracker\consumables.json, never uploaded). Gives each one an NPC sell price and,
/// from its shops, a buy price.
/// <para>
/// An item can be sold by several shops at different prices. The price that counts is the one at the shop where
/// you last restocked: when a quick-slot count goes up while you're on a map where a shop sells that item
/// (<see cref="Restocked"/>), that shop is remembered. Until then, the cheapest shop counts.
/// </para>
/// </summary>
public sealed class ConsumableCatalog
{
    private readonly object _lock = new();
    private readonly Dictionary<string, ConsumableItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ShopOffer> _boughtAt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The list changed (an import, or a restock at another shop): save it. Raised on the caller's thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<ConsumableItem> Items
    {
        get
        {
            lock (_lock) return _items.Values.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>
    /// The item by name; a name read imperfectly ("Red Pot?on") finds the one item it can be a reading of
    /// (<see cref="FuzzyText.SameName"/>), none when it fits two.
    /// </summary>
    public ConsumableItem? Get(string name)
    {
        var key = name.Trim();
        lock (_lock)
        {
            if (_items.TryGetValue(key, out var exact)) return exact;
            var fits = _items.Values.Where(i => FuzzyText.SameName(i.Name, key)).Take(2).ToList();
            return fits.Count == 1 ? fits[0] : null;
        }
    }

    /// <summary>
    /// Adds the file's items, or updates those already known with what the file fills in: an empty cell keeps
    /// what was there, and listed shops replace the old ones. A new item without a type counts as a potion.
    /// </summary>
    public (int Added, int Updated) Import(IEnumerable<ConsumableCsvRow> rows)
    {
        int added = 0, updated = 0;
        lock (_lock)
        {
            foreach (var r in rows)
            {
                if (!_items.TryGetValue(r.Name, out var old))
                {
                    _items[r.Name] = new ConsumableItem(r.Name, r.Kind ?? ConsumableKind.Potion, r.Effect ?? new(),
                        r.NpcSellPrice, r.Shops, r.ItemId);
                    added++;
                    continue;
                }
                var now = old with
                {
                    Kind = r.Kind ?? old.Kind,
                    Effect = r.Effect ?? old.Effect,
                    NpcSellPrice = r.NpcSellPrice ?? old.NpcSellPrice,
                    Shops = r.Shops.Count > 0 ? r.Shops : old.Shops,
                    ItemId = r.ItemId ?? old.ItemId,
                };
                if (!Same(now, old)) updated++;
                _items[r.Name] = now;
            }
        }
        Changed?.Invoke();
        return (added, updated);
    }

    public void Clear()
    {
        lock (_lock)
        {
            _items.Clear();
            _boughtAt.Clear();
        }
        Changed?.Invoke();
    }

    /// <summary>What one costs: at the shop you last restocked from, else the cheapest shop. Null without shops.</summary>
    public long? BuyPrice(string name) => (BoughtAt(name) ?? Cheapest(name))?.Price;

    /// <summary>The shop last restocked from, if the item's list still has it.</summary>
    public ShopOffer? BoughtAt(string name)
    {
        lock (_lock)
        {
            if (Get(name) is not { } item) return null;
            return _boughtAt.GetValueOrDefault(item.Name) is { } at ? item.Shops.FirstOrDefault(s => MapNames.Same(s.Map, at.Map)) : null;
        }
    }

    private ShopOffer? Cheapest(string name)
    {
        return Get(name)?.Shops.MinBy(s => s.Price);
    }

    /// <summary>Whether a shop on this map sells the item (by the list's shops).</summary>
    public bool SoldOn(string name, string? map)
    {
        if (string.IsNullOrWhiteSpace(map)) return false;
        lock (_lock) return Get(name) is { } item && item.Shops.Any(s => MapNames.Same(s.Map, map));
    }

    /// <summary>
    /// The item's count went up while on <paramref name="map"/>. If a shop there sells it (the cheapest, if several
    /// do), that's where it was bought. Elsewhere (a pickup while hunting) nothing changes.
    /// </summary>
    public bool Restocked(string name, string? map)
    {
        if (string.IsNullOrWhiteSpace(map)) return false;
        lock (_lock)
        {
            if (Get(name) is not { } item) return false;
            var here = item.Shops.Where(s => MapNames.Same(s.Map, map)).MinBy(s => s.Price);
            if (here is null || _boughtAt.GetValueOrDefault(item.Name) is { } at && MapNames.Same(at.Map, here.Map)) return false;
            _boughtAt[item.Name] = here;
        }
        Changed?.Invoke();
        return true;
    }

    private static bool Same(ConsumableItem a, ConsumableItem b) =>
        a.Kind == b.Kind && a.NpcSellPrice == b.NpcSellPrice && a.ItemId == b.ItemId && a.Shops.SequenceEqual(b.Shops) &&
        a.Effect with { Buffs = null } == b.Effect with { Buffs = null } && (a.Effect.Buffs ?? []).SequenceEqual(b.Effect.Buffs ?? []);

    // ── File ───────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record FileData(List<ConsumableItem>? Items, Dictionary<string, ShopOffer>? BoughtAt);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static ConsumableCatalog Load(string path)
    {
        var catalog = new ConsumableCatalog();
        if (!File.Exists(path)) return catalog;
        try
        {
            var data = JsonSerializer.Deserialize<FileData>(File.ReadAllText(path), Json);
            foreach (var item in data?.Items ?? [])
                if (!string.IsNullOrWhiteSpace(item.Name))
                    catalog._items[item.Name] = item with { Shops = item.Shops ?? [], Effect = item.Effect ?? new() };
            foreach (var (item, shop) in data?.BoughtAt ?? []) catalog._boughtAt[item] = shop;
        }
        catch (JsonException)
        {
            // Corrupt file: start empty rather than crash; importing the CSV again restores it.
        }
        return catalog;
    }

    public void Save(string path)
    {
        string text;
        lock (_lock)
            text = JsonSerializer.Serialize(new FileData(
                _items.Values.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                new Dictionary<string, ShopOffer>(_boughtAt, StringComparer.OrdinalIgnoreCase)), Json);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }
}
