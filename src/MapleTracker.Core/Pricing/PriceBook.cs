using System.Text.Json;
using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Pricing;

public enum PriceSource
{
    /// <summary>Typed in by the user.</summary>
    Manual,

    /// <summary>From meowdb (NiaDB), only once access is approved and switched on.</summary>
    MeowDb,

    /// <summary>From the imported potion and food list (<see cref="ConsumableCatalog"/>); never saved here.</summary>
    Catalog,
}

/// <summary>Prices for one item. Free Market prices are only ever filled from meowdb, never typed in.</summary>
public sealed record ItemPrice(
    string Item,
    long? NpcSellPrice,
    long? NpcBuyPrice,
    long? FreeMarketPrice,
    PriceSource Source);

/// <summary>Local price list (%APPDATA%\maplestory-classic-tracker\prices.json). Never uploaded.</summary>
public sealed class PriceBook
{
    private readonly Dictionary<string, ItemPrice> _prices = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<ItemPrice> All => _prices.Values;

    /// <summary>Every item name this book knows: its own, and the imported potions and food.</summary>
    public IEnumerable<string> Names =>
        _prices.Values.Select(p => p.Item).ToList().Concat(Consumables?.Items.Select(i => i.Name) ?? []);

    /// <summary>The imported potions and food. They fill in prices the book doesn't have.</summary>
    public ConsumableCatalog? Consumables { get; set; }

    /// <summary>
    /// The prices for an item. A price in the book wins; what it leaves empty comes from the potion and food list:
    /// the NPC sell price, and as buy price the shop you last restocked from (see <see cref="ConsumableCatalog"/>).
    /// A name read imperfectly ("Pig's Ribb?n") gets the price of the one item in the book it can be a reading of
    /// (<see cref="FuzzyText.SameName"/>); none when it fits two.
    /// </summary>
    public ItemPrice? Get(string item)
    {
        var own = Own(item.Trim());
        if (Consumables?.Get(item) is not { } known) return own;
        var buy = own?.NpcBuyPrice ?? Consumables.BuyPrice(known.Name);
        return own is null
            ? new ItemPrice(item.Trim(), known.NpcSellPrice, buy, null, PriceSource.Catalog)
            : own with { NpcSellPrice = own.NpcSellPrice ?? known.NpcSellPrice, NpcBuyPrice = buy };
    }

    private ItemPrice? Own(string item)
    {
        if (_prices.TryGetValue(item, out var exact)) return exact;
        var fits = _prices.Values.Where(p => FuzzyText.SameName(p.Item, item)).Take(2).ToList();
        return fits.Count == 1 ? fits[0] : null;
    }

    /// <summary>
    /// A potion or food: in the potion and food list, or put in a consumable category by the game data
    /// (<see cref="IsGameConsumable"/>). Arrows, throwing stars and scrolls are not.
    /// </summary>
    public bool IsConsumable(string item) =>
        Consumables?.Get(item) is not null || IsGameConsumable?.Invoke(item.Trim()) == true;

    /// <summary>Whether the game data puts an item among potions and food; null without game data.</summary>
    public Func<string, bool>? IsGameConsumable { get; set; }

    public void Set(ItemPrice price) => _prices[price.Item.Trim()] = price;

    public bool Remove(string item) => _prices.Remove(item.Trim());

    public static PriceBook Load(string path)
    {
        var book = new PriceBook();
        if (!File.Exists(path)) return book;
        try
        {
            foreach (var p in JsonSerializer.Deserialize<List<ItemPrice>>(File.ReadAllText(path)) ?? [])
                book.Set(p);
        }
        catch (JsonException)
        {
            // Corrupt file: start empty rather than crash.
        }
        return book;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_prices.Values.OrderBy(p => p.Item).ToList(),
            new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
    }
}
