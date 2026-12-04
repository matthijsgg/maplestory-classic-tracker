using MapleTracker.Core.Pricing;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;
using static MapleTracker.Core.Tests.Snapshots;

namespace MapleTracker.Core.Tests;

/// <summary>Potion use from quick slot counts, and its cost (docs/MAPLESTORY-IO-PLAN.md, step 6c).</summary>
public class PotionUseTests
{
    private readonly FakeTimeProvider _time = new(T0);
    private readonly PriceBook _prices = new() { Consumables = new ConsumableCatalog() };

    public PotionUseTests()
    {
        // Red Potion: 50 at the Henesys shop, 48 in Ellinia.
        _prices.Consumables!.Import([new ConsumableCsvRow(2, "Red Potion", ConsumableKind.Potion, null, 5,
            [new ShopOffer("Henesys Market", 50), new ShopOffer("Ellinia Store", 48)], 2000000)]);
    }

    private TrackerSession Session() => new(_prices, time: _time);

    /// <summary>One reading a second, each read twice as the engine confirms it.</summary>
    private void Count(TrackerSession s, int count)
    {
        _time.Advance(TimeSpan.FromSeconds(1));
        s.FeedPotionCount("Red Potion", count);
        s.FeedPotionCount("Red Potion", count);
    }

    [Fact]
    public void A_count_that_drops_is_use_and_costs_the_buy_price()
    {
        var s = Session();
        Count(s, 150);
        Count(s, 149);
        Count(s, 147);
        var snap = s.Snapshot();
        Assert.Equal(3, snap.PotionsUsed["Red Potion"]);
        Assert.Equal(3 * 48, snap.Profit.PotionCost); // the cheapest shop until a restock says where
        Assert.Equal(new PotionLine("Red Potion", 3, 0, 144), Assert.Single(snap.Potions!));
    }

    [Fact]
    public void A_big_drop_at_once_is_selling_or_dropping_not_use()
    {
        var s = Session();
        var notUsed = new List<(string, int)>();
        s.PotionNotUsed += (item, gone) => notUsed.Add((item, gone));
        Count(s, 150);
        Count(s, 120);
        Count(s, 119);
        Assert.Equal(1, s.Snapshot().PotionsUsed["Red Potion"]);
        Assert.Equal([("Red Potion", 30)], notUsed);
    }

    [Fact]
    public void A_rise_on_a_shop_map_remembers_that_shop()
    {
        var s = Session();
        s.FeedMapName("Henesys Market");
        Count(s, 10);
        Count(s, 110);
        Count(s, 109);
        Assert.Equal("Henesys Market", _prices.Consumables!.BoughtAt("Red Potion")!.Map);
        Assert.Equal(50, s.Snapshot().Profit.PotionCost);
    }

    [Fact]
    public void Looted_potions_are_used_first_and_cost_nothing()
    {
        var s = Session();
        s.FeedMapName("Snail Hunting Ground I");
        Count(s, 100);
        s.FeedPickupLog(["Red Potion (+5) earned (Use)"]);
        Count(s, 105); // just after the pickup: loot
        for (var c = 104; c >= 97; c--) Count(s, c); // 8 drunk
        var snap = s.Snapshot();
        Assert.Equal(new PotionLine("Red Potion", 8, 5, 3 * 48), Assert.Single(snap.Potions!));
        Assert.Equal(3 * 48, snap.Profit.PotionCost);
        Assert.Equal(3 * 48, snap.ByMap!.Single().PotionCost);
    }

    [Fact]
    public void A_pickup_read_after_the_count_rose_still_counts_as_loot()
    {
        var s = Session();
        Count(s, 100);
        Count(s, 102);
        _time.Advance(TimeSpan.FromSeconds(2));
        s.FeedPickupLog(["Red Potion (+2) earned (Use)"]);
        Count(s, 101);
        Count(s, 100);
        Assert.Equal(0, s.Snapshot().Profit.PotionCost);
    }

    [Fact]
    public void A_rise_without_a_pickup_is_bought_not_looted()
    {
        var s = Session();
        Count(s, 100);
        Count(s, 102);
        _time.Advance(TrackerSession.LootWindow + TimeSpan.FromSeconds(5));
        Count(s, 101);
        Assert.Equal(48, s.Snapshot().Profit.PotionCost);
    }

    // ── Counts seen now and then (on controller the potions are on a page shown only while a button is held) ──

    [Fact]
    public void A_big_drop_after_a_while_out_of_sight_is_use()
    {
        var s = Session();
        var notUsed = 0;
        s.PotionNotUsed += (_, _) => notUsed++;
        Count(s, 100);
        _time.Advance(TimeSpan.FromMinutes(1)); // the page wasn't shown
        Count(s, 70);
        Assert.Equal(30, s.Snapshot().PotionsUsed["Red Potion"]);
        Assert.Equal(0, notUsed);
    }

    [Fact]
    public void Loot_picked_up_out_of_sight_is_free_and_not_hidden_by_drinking()
    {
        var s = Session();
        s.FeedMapName("Snail Hunting Ground I");
        Count(s, 100);
        _time.Advance(TimeSpan.FromSeconds(20));
        s.FeedPickupLog(["Red Potion (+5) earned (Use)"]); // picked up while the page wasn't shown
        _time.Advance(TimeSpan.FromSeconds(20));
        Count(s, 97); // 8 drunk meanwhile: 100 + 5 − 8
        var line = Assert.Single(s.Snapshot().Potions!);
        Assert.Equal(new PotionLine("Red Potion", 8, 5, 3 * 48), line);
    }

    [Fact]
    public void A_pickup_before_the_count_was_ever_seen_is_part_of_the_first_count()
    {
        var s = Session();
        s.FeedPickupLog(["Red Potion (+5) earned (Use)"]);
        Count(s, 105);
        Count(s, 104);
        Assert.Equal(48, s.Snapshot().Profit.PotionCost);
    }

    [Fact]
    public void A_potion_without_a_buy_price_counts_as_used_and_unpriced()
    {
        var s = new TrackerSession(new PriceBook(), time: _time);
        _time.Advance(TimeSpan.FromSeconds(1));
        s.FeedPotionCount("Orange Potion", 50);
        s.FeedPotionCount("Orange Potion", 50);
        s.FeedPotionCount("Orange Potion", 49);
        s.FeedPotionCount("Orange Potion", 49);
        var snap = s.Snapshot();
        Assert.Equal(1, snap.PotionsUsed["Orange Potion"]);
        Assert.Equal(0, snap.Profit.PotionCost);
        Assert.Equal(1, snap.Profit.UnpricedPotions);
    }
}
