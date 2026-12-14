using System.Text.Json;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Pricing;

public enum PriceSource
{
    /// <summary>Typed in by the user.</summary>
    Manual,

    /// <summary>From meowdb (NiaDB), only once access is approved and switched on. Older price lists only.</summary>
    MeowDb,

    /// <summary>From the imported potion and food list (<see cref="ConsumableCatalog"/>); never saved here.</summary>
    Catalog,

    /// <summary>The NPC sell price from maplestory.io's game data (<see cref="GameDataStore"/>); never saved here.</summary>
    GameData,

    /// <summary>Only the shop price of a potion or food item, from the built-in shop list (<see cref="ShopPrices"/>); never saved here.</summary>
    Shop,
}

/// <summary>Prices for one item. A Free Market price here was typed in; online ones come from <see cref="FreeMarketPrices"/>.</summary>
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

    /// <summary>
    /// Every item name this book knows: its own, the imported potions and food, and every item that can drop in the
    /// game data.
    /// </summary>
    public IEnumerable<string> Names =>
        _prices.Values.Select(p => p.Item).ToList().Concat(Consumables?.Items.Select(i => i.Name) ?? [])
            .Concat(GameData?.DropNames ?? []);

    /// <summary>The game data, once loaded: NPC sell prices for items nothing else prices, and which items are consumables.</summary>
    public GameDataStore? GameData { get; set; }

    /// <summary>Free Market prices from online sources (Cozy Markets), by item id.</summary>
    public FreeMarketPrices? FreeMarket { get; set; }

    /// <summary>How the item is valued (NPC, FM or Best per category); null when the game data doesn't know it.</summary>
    public ValueCategory? CategoryOf(string item) =>
        ItemValuation.CategoryOf(GameData?.Item(item)) ?? (Consumables?.Get(item) is not null ? ValueCategory.PotionsAndFood : null);

    /// <summary>Where the item's FM price comes from, for hover text: "typed in", or "Cozy Markets (Zenith) · 2 days ago".</summary>
    public string? FreeMarketNote(string item, DateTimeOffset now)
    {
        if (Own(item.Trim())?.FreeMarketPrice is not null) return "typed in";
        if (OnlineFm(item) is not { } fm) return null;
        var days = (int)(now - fm.AsOf).TotalDays;
        return $"{fm.Source} · {(days <= 0 ? "today" : days == 1 ? "1 day ago" : $"{days} days ago")}";
    }

    private FmPrice? OnlineFm(string item) =>
        FreeMarket is { } fm && GameData?.Item(item) is { } known ? fm.Get(known.Id) : null;

    /// <summary>The imported potions and food. They fill in prices the book doesn't have.</summary>
    public ConsumableCatalog? Consumables { get; set; }

    /// <summary>
    /// The prices for an item. A price in the book wins. What it leaves empty: the NPC sell price from the game data
    /// (<see cref="PriceSource.GameData"/>), else the potion and food list; the buy price from the potion and food list,
    /// at the shop you last restocked from (see <see cref="ConsumableCatalog"/>), else the built-in median shop price of
    /// a potion or food item (<see cref="ShopPrices"/>).
    /// A name read imperfectly ("Pig's Ribb?n") gets the price of the one item in the book it can be a reading of
    /// (<see cref="FuzzyText.SameName"/>); none when it fits two.
    /// </summary>
    public ItemPrice? Get(string item)
    {
        var own = Own(item.Trim());
        var known = Consumables?.Get(item);
        var game = own?.NpcSellPrice is null ? GameData?.NpcSellPrice(item) : null;
        var sell = own?.NpcSellPrice ?? game ?? known?.NpcSellPrice;
        var shop = own?.NpcBuyPrice is null && known is null && IsConsumable(item) ? ShopPrices.Get(GameData?.Item(item)?.Name ?? item) : null;
        var buy = own?.NpcBuyPrice ?? (known is null ? shop : Consumables!.BuyPrice(known.Name) ?? ShopPrices.Get(known.Name));
        var fm = own?.FreeMarketPrice ?? OnlineFm(item)?.Price;
        if (own is not null) return own with { NpcSellPrice = sell, NpcBuyPrice = buy, FreeMarketPrice = fm };
        if (known is null && game is null && fm is null && shop is null) return null;
        return new ItemPrice(item.Trim(), sell, buy, fm,
            game is not null ? PriceSource.GameData : known is not null ? PriceSource.Catalog : PriceSource.Shop);
    }

    private ItemPrice? Own(string item)
    {
        if (_prices.TryGetValue(item, out var exact)) return exact;
        var fits = _prices.Values.Where(p => FuzzyText.SameName(p.Item, item)).Take(2).ToList();
        return fits.Count == 1 ? fits[0] : null;
    }

    /// <summary>
    /// A potion or food: in the potion and food list, or put in a consumable category by the game data
    /// (<see cref="GameItem.IsConsumable"/>). Arrows, throwing stars and scrolls are not.
    /// </summary>
    public bool IsConsumable(string item) => Consumables?.Get(item) is not null || GameData?.IsConsumable(item) == true;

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
