using System.Text.Json;

namespace MapleTracker.Core.Pricing;

public enum PriceSource
{
    /// <summary>Typed in by the user.</summary>
    Manual,

    /// <summary>From meowdb (NiaDB), only once access is approved and switched on.</summary>
    MeowDb,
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

    public ItemPrice? Get(string item) => _prices.GetValueOrDefault(item.Trim());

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
