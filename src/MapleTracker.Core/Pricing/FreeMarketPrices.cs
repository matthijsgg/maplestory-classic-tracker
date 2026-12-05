namespace MapleTracker.Core.Pricing;

/// <summary>
/// A Free Market price for one item, from a source (docs/MAPLESTORY-IO-PLAN.md, step 10a). Keyed by the game's item
/// id, which the game data and FM sites share.
/// </summary>
/// <param name="Source">Where it came from ("Cozy Markets (Zenith)"); shown on hover.</param>
/// <param name="AsOf">When the source saw this price.</param>
/// <param name="Samples">How many listings or sales it is based on, when the source says.</param>
public sealed record FmPrice(int ItemId, long Price, string Source, DateTimeOffset AsOf, int? Samples = null);

/// <summary>
/// A source of Free Market prices. Each online source is added only once its owner allows it, with its host in
/// <see cref="Network.AllowedHosts"/>, its own pacing and a cache. The one built so far, Cozy Markets
/// (<see cref="CozyMarkets.CozyMarketsClient"/>), hands out all its prices in one file, so it fills
/// <see cref="FreeMarketPrices"/> directly instead.
/// </summary>
public interface IFreeMarketSource
{
    string Name { get; }

    /// <summary>The prices it knows for these items; items it has no price for are left out.</summary>
    Task<IReadOnlyList<FmPrice>> GetPricesAsync(IReadOnlyCollection<int> itemIds, CancellationToken ct = default);
}

/// <summary>
/// Free Market prices from online sources, by item id. A newer price replaces an older one; a price older than
/// <see cref="MaxAge"/> counts as unknown. A price the player typed in (<see cref="ItemPrice.FreeMarketPrice"/>)
/// always wins over these.
/// </summary>
public sealed class FreeMarketPrices(Func<TimeSpan>? maxAge = null, TimeProvider? time = null)
{
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(14);

    private readonly object _lock = new();
    private readonly Dictionary<int, FmPrice> _prices = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public TimeSpan MaxAge => maxAge?.Invoke() ?? DefaultMaxAge;

    /// <summary>How many items have a price (recent or not).</summary>
    public int Count
    {
        get { lock (_lock) return _prices.Count; }
    }

    /// <summary>Drops every price known and keeps only these: another world's prices, or none.</summary>
    public void ReplaceAll(IEnumerable<FmPrice> prices)
    {
        lock (_lock)
        {
            _prices.Clear();
            Add(prices);
        }
    }

    public void Add(IEnumerable<FmPrice> prices)
    {
        lock (_lock)
            foreach (var p in prices)
                if (p.Price > 0 && (!_prices.TryGetValue(p.ItemId, out var old) || p.AsOf >= old.AsOf))
                    _prices[p.ItemId] = p;
    }

    /// <summary>The item's price, if one is known and recent enough.</summary>
    public FmPrice? Get(int itemId)
    {
        lock (_lock)
            return _prices.TryGetValue(itemId, out var p) && _time.GetUtcNow() - p.AsOf <= MaxAge ? p : null;
    }
}
