using MapleTracker.Core.Pricing;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

public class ConsumableCsvTests
{
    [Fact]
    public void Reads_types_effects_buffs_prices_and_shops()
    {
        var result = ConsumableCsv.Parse(
            "Name,Type,HP,MP,Buffs,Minutes,NpcSell,Shops,ItemId\r\n" +
            "Red Potion,Potion,100,,,,5,Henesys Market: 50 | Ellinia: 48,2000000\r\n" +
            "Elixir,potion,35%,35%,,,500,,\r\n" +
            "Pumpkin Pie,Food,700,400,WDEF +50,10,100,,\r\n" +
            "\"Sylka's Brew\",Potion,-200,800,,,100,,\r\n" +
            "Cider,Food,,,Attack Power +15 | ACC -5,5,1,,\r\n");

        Assert.Empty(result.Problems);
        Assert.Equal(["Red Potion", "Elixir", "Pumpkin Pie", "Sylka's Brew", "Cider"], result.Rows.Select(r => r.Name));
        var red = result.Rows[0];
        Assert.Equal((ConsumableKind.Potion, 100, 5L, 2000000), (red.Kind, red.Effect!.Hp, red.NpcSellPrice, red.ItemId));
        Assert.Equal([new ShopOffer("Henesys Market", 50), new ShopOffer("Ellinia", 48)], red.Shops);
        Assert.Equal((35, 35, 0), (result.Rows[1].Effect!.HpPercent, result.Rows[1].Effect!.MpPercent, result.Rows[1].Effect!.Hp));
        var pie = result.Rows[2];
        Assert.Equal((ConsumableKind.Food, 700, 400, 10), (pie.Kind, pie.Effect!.Hp, pie.Effect.Mp, pie.Effect.BuffMinutes));
        Assert.Equal([new StatBuff("WDEF", 50)], pie.Effect.Buffs!);
        Assert.Equal((-200, 800), (result.Rows[3].Effect!.Hp, result.Rows[3].Effect!.Mp));
        Assert.Equal([new StatBuff("Attack Power", 15), new StatBuff("ACC", -5)], result.Rows[4].Effect!.Buffs!);
    }

    [Fact]
    public void Several_lines_of_one_item_add_up_their_shops()
    {
        var result = ConsumableCsv.Parse("Name;Shops;NpcSell\nRed Potion;Henesys Market: 50;5\nRed Potion;\"Perion: 1.055\";\n");
        var red = Assert.Single(result.Rows);
        Assert.Equal([new ShopOffer("Henesys Market", 50), new ShopOffer("Perion", 1055)], red.Shops);
        Assert.Equal(5, red.NpcSellPrice);
        Assert.Null(red.Effect); // no effect cells: an import keeps the effect already known
    }

    [Fact]
    public void Reports_what_it_cant_read()
    {
        var result = ConsumableCsv.Parse("Name,Type,HP,Shops\nRed Potion,Drink,lots,Henesys\n,Food,,\n");
        Assert.Equal("Red Potion", Assert.Single(result.Rows).Name);
        Assert.Equal(4, result.Problems.Count); // the type, the HP, the shop without a price, the line without a name
        Assert.Contains(result.Problems, p => p.Contains("Henesys") && p.Contains("map: price"));
        Assert.Contains("no \"Name\" column", Assert.Single(ConsumableCsv.Parse("Potion;Price\n").Problems));
    }

    [Fact]
    public void Writes_what_it_reads()
    {
        var items = ConsumableCsv.Parse(
            "Name,Type,HP,MP,Buffs,Minutes,NpcSell,Shops,ItemId\n" +
            "Red Potion,Potion,100,,,,5,Henesys Market: 50 | Ellinia: 48,2000000\n" +
            "Elixir,Potion,35%,35%,,,500,,\n" +
            "\"Cider, cold\",Food,,,Attack Power +15 | ACC -5,5,1,,\n").Rows;
        var catalog = new ConsumableCatalog();
        catalog.Import(items);

        var again = ConsumableCsv.Parse(ConsumableCsv.Write(catalog.Items, ';'));

        Assert.Empty(again.Problems);
        var copy = new ConsumableCatalog();
        copy.Import(again.Rows);
        Assert.Equal((0, 0), copy.Import(items)); // nothing differs
        Assert.Equal(3, copy.Items.Count);
    }

    /// <summary>The user's own list (git-ignored), converted from their potion and food tables.</summary>
    [Fact]
    public void Reads_the_users_list()
    {
        if (Sample("samples/user/item data/potions and food.csv") is not { } path) return;
        var result = ConsumableCsv.Parse(File.ReadAllText(path));
        Assert.Empty(result.Problems);
        Assert.True(result.Rows.Count >= 40);
        Assert.Contains(result.Rows, r => r is { Name: "Watermelon", Effect.Hp: 800, Effect.Mp: 800, NpcSellPrice: 192 });
    }

    private static string? Sample(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) dir = dir.Parent;
        var path = dir is null ? null : Path.Combine(dir.FullName, relative);
        return path is not null && File.Exists(path) ? path : null;
    }
}

public class ConsumableCatalogTests
{
    private static readonly ShopOffer Henesys = new("Henesys Market", 50);
    private static readonly ShopOffer Ellinia = new("Ellinia Weapon Store", 48);
    private static readonly ShopOffer Perion = new("Perion", 55);

    private static ConsumableCsvRow Row(string name, long? sell, params ShopOffer[] shops) =>
        new(1, name, ConsumableKind.Potion, new ConsumableEffect(Hp: 100), sell, shops, null);

    private static ConsumableCatalog Catalog(params ConsumableCsvRow[] rows)
    {
        var c = new ConsumableCatalog();
        c.Import(rows);
        return c;
    }

    [Fact]
    public void Without_a_restock_the_cheapest_shop_counts()
    {
        var c = Catalog(Row("Red Potion", 5, Henesys, Ellinia, Perion), Row("Elixir", 500));
        Assert.Equal(48, c.BuyPrice("red potion"));
        Assert.Null(c.BuyPrice("Elixir")); // no shops listed
        Assert.Null(c.BuyPrice("Mana Elixir")); // not on the list
    }

    [Fact]
    public void Restocking_in_a_shop_town_sets_the_price_until_restocking_elsewhere()
    {
        var c = Catalog(Row("Red Potion", 5, Henesys, Ellinia, Perion));
        var changes = 0;
        c.Changed += () => changes++;

        Assert.False(c.Restocked("Red Potion", "Ant Tunnel I")); // picked up while hunting: no shop here
        Assert.True(c.Restocked("Red Potion", "Henesys  market")); // as read off the minimap
        Assert.Equal(50, c.BuyPrice("Red Potion"));
        Assert.False(c.Restocked("Red Potion", "Henesys Market")); // same shop again: nothing new to save
        Assert.True(c.Restocked("Red Potion", "Perion"));
        Assert.Equal(55, c.BuyPrice("Red Potion"));
        Assert.Equal(Perion, c.BoughtAt("Red Potion"));
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Importing_again_fills_in_and_keeps_where_you_bought()
    {
        var c = Catalog(Row("Red Potion", 5, Henesys, Ellinia));
        c.Restocked("Red Potion", "Henesys Market");

        var (added, updated) = c.Import([
            new ConsumableCsvRow(2, "Red Potion", null, null, 6, [], 2000000), // new sell price and id; no shops listed
            Row("Orange Potion", 15),
        ]);

        Assert.Equal((1, 1), (added, updated));
        var red = c.Get("Red Potion")!;
        Assert.Equal((6L, 2000000, 100), (red.NpcSellPrice, red.ItemId, red.Effect.Hp));
        Assert.Equal(50, c.BuyPrice("Red Potion")); // shops and where you bought are kept
    }

    [Fact]
    public void A_shop_dropped_from_the_list_falls_back_to_the_cheapest()
    {
        var c = Catalog(Row("Red Potion", 5, Henesys, Ellinia));
        c.Restocked("Red Potion", "Henesys Market");
        c.Import([Row("Red Potion", 5, Ellinia, Perion)]);
        Assert.Null(c.BoughtAt("Red Potion"));
        Assert.Equal(48, c.BuyPrice("Red Potion"));
    }

    [Fact]
    public void Saves_and_loads_items_and_where_you_bought()
    {
        var path = Path.Combine(Path.GetTempPath(), $"consumables-{Guid.NewGuid():N}.json");
        try
        {
            var pie = new ConsumableCsvRow(1, "Pumpkin Pie", ConsumableKind.Food,
                new ConsumableEffect(Hp: 700, Mp: 400, Buffs: [new StatBuff("WDEF", 50)], BuffMinutes: 10), 100, [], 2020027);
            var c = Catalog(Row("Red Potion", 5, Henesys, Ellinia), pie);
            c.Restocked("Red Potion", "Henesys Market");
            c.Save(path);

            var loaded = ConsumableCatalog.Load(path);
            Assert.Equal(2, loaded.Items.Count);
            Assert.Equal(50, loaded.BuyPrice("Red Potion"));
            var back = loaded.Get("Pumpkin Pie")!;
            Assert.Equal((ConsumableKind.Food, 700, 400, 10, 2020027), (back.Kind, back.Effect.Hp, back.Effect.Mp, back.Effect.BuffMinutes, back.ItemId));
            Assert.Equal(pie.Effect!.Buffs, back.Effect.Buffs!);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_price_book_fills_in_what_it_leaves_empty()
    {
        var book = new PriceBook { Consumables = Catalog(Row("Red Potion", 5, Henesys, Ellinia), Row("Elixir", 500)) };
        book.Set(new ItemPrice("Elixir", null, 4000, null, PriceSource.Manual));

        var red = book.Get("Red Potion")!;
        Assert.Equal((5L, 48L, PriceSource.Catalog), (red.NpcSellPrice, red.NpcBuyPrice, red.Source));
        var elixir = book.Get("Elixir")!;
        Assert.Equal((500L, 4000L, PriceSource.Manual), (elixir.NpcSellPrice, elixir.NpcBuyPrice, elixir.Source));
        Assert.Null(book.Get("Squishy Liquid"));
        Assert.Single(book.All); // the list's prices are never stored in the book
    }

    [Fact]
    public void Potion_cost_follows_the_shop_you_restock_at()
    {
        var book = new PriceBook { Consumables = Catalog(Row("Red Potion", 5, Henesys, Ellinia)) };
        var session = new TrackerSession(book, time: new FakeTimeProvider());

        session.FeedMapName("Henesys Market");
        Feed(session, "Red Potion", 10, 10, 40, 40); // bought 30 in Henesys
        session.FeedMapName("Ant Tunnel I");
        Feed(session, "Red Potion", 30, 30);          // used 10

        Assert.Equal(10 * 50, session.Snapshot().Profit.PotionCost);
    }

    private static void Feed(TrackerSession session, string item, params int[] counts)
    {
        foreach (var n in counts) session.FeedPotionCount(item, n);
    }
}
