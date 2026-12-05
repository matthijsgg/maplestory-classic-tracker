using System.Text.Json;
using System.Text.Json.Serialization;
using MapleTracker.Core.Pricing;

namespace MapleTracker.Core.CozyMarkets;

/// <summary>One item's usual Free Market price in one world.</summary>
/// <param name="ItemId">Cozy Markets' own id (in its item address).</param>
/// <param name="GameId">The game's item id (as in the game data); null for the few items the game client doesn't have.</param>
/// <param name="Usual">The usual price in mesos, each.</param>
/// <param name="Basis">"sold": the middle of what it sold for; "listed": the middle of what it's listed for.</param>
/// <param name="Window">Over the last "day", "3d" or "week".</param>
public sealed record CozyItem(
    int ItemId, int? GameId, string Name, string? Gender, long Usual, string Basis, string Window, int Listings, int Sales, string? Url)
{
    /// <summary>What the price is based on: sales when it's the middle of what sold, else listings.</summary>
    public int Samples => Basis == "sold" ? Sales : Listings;
}

/// <summary>
/// The usual-prices file of one world (<c>GET /trade-api/dev/v1/usual-prices?world=…</c>). Made fresh every 6 hours.
/// </summary>
public sealed record CozyPriceFile(
    string World, DateTimeOffset UpdatedAt, DateTimeOffset? NextUpdateAt, string Attribution, IReadOnlyList<CozyItem> Items)
{
    public string WorldName => CozyWorlds.NameOf(World);

    /// <summary>"Cozy Markets (Zenith)": the source shown on hover next to each price.</summary>
    public string Source => $"Cozy Markets ({WorldName})";

    /// <summary>The prices by game item id, as of <see cref="UpdatedAt"/>. Items without a game id are left out.</summary>
    public IEnumerable<FmPrice> ToFmPrices() =>
        Items.Where(i => i.GameId is > 0 && i.Usual > 0)
            .Select(i => new FmPrice(i.GameId!.Value, i.Usual, Source, UpdatedAt, i.Samples));

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>The file, or null when the answer isn't one (not JSON, no world, no date, no items).</summary>
    public static CozyPriceFile? Parse(string json)
    {
        Dto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<Dto>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
        if (dto?.World is not { Length: > 0 } world || dto.UpdatedAt is not { } updated || dto.Items is null) return null;
        var items = dto.Items
            .OfType<ItemDto>()
            .Where(i => i.Name is { Length: > 0 })
            .Select(i => new CozyItem(i.ItemId, i.GameId, i.Name!, i.Gender, i.Usual, i.Basis ?? "", i.Window ?? "", i.Listings, i.Sales, i.Url))
            .ToList();
        return new CozyPriceFile(world.ToLowerInvariant(), updated, dto.NextUpdateAt,
            dto.Attribution is { Length: > 0 } a ? a : CozyMarketsClient.Attribution, items);
    }

    private sealed class Dto
    {
        public string? World { get; set; }
        public string? Attribution { get; set; }
        public DateTimeOffset? UpdatedAt { get; set; }
        public DateTimeOffset? NextUpdateAt { get; set; }
        public List<ItemDto?>? Items { get; set; }
    }

    private sealed class ItemDto
    {
        public int ItemId { get; set; }
        public int? GameId { get; set; }
        public string? Name { get; set; }
        public string? Gender { get; set; }
        public long Usual { get; set; }
        public string? Basis { get; set; }
        public string? Window { get; set; }
        public int Listings { get; set; }
        public int Sales { get; set; }
        public string? Url { get; set; }
    }
}
