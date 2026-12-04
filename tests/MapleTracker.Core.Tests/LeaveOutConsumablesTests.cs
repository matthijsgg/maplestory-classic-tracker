using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;
using static MapleTracker.Core.Tests.Snapshots;

namespace MapleTracker.Core.Tests;

/// <summary>"Remove consumables from profit" (docs/MAPLESTORY-IO-PLAN.md, step 0).</summary>
public class LeaveOutConsumablesTests
{
    private readonly FakeTimeProvider _time = new(T0);
    private readonly ProfitSettings _profit = new();

    /// <summary>Red Potion ×10 (NPC 5, in the potion list) and Snail Shell ×10 (NPC 1) looted on Snail Hunting Ground I.</summary>
    private TrackerSession Looted()
    {
        var prices = new PriceBook { Consumables = new ConsumableCatalog() };
        prices.Consumables.Import([new ConsumableCsvRow(2, "Red Potion", ConsumableKind.Potion, new ConsumableEffect(Hp: 50), 5, [], null)]);
        prices.Set(new ItemPrice("Snail Shell", 1, null, null, PriceSource.Manual));
        var s = new TrackerSession(prices, time: _time, profit: _profit);
        s.FeedMapName("Snail Hunting Ground I");
        s.FeedPickupLog(["Red Potion (+10) earned (Use)", "Snail Shell (+10) earned (Etc)"]);
        return s;
    }

    [Fact]
    public void Profit_follows_the_box_and_the_drops_stay_listed()
    {
        var s = Looted();
        var off = s.Snapshot();
        Assert.Equal(60, off.Profit.Profit);
        Assert.All(off.Drops, d => Assert.True(d.Counted));

        _profit.LeaveOutConsumables = true;
        var on = s.Snapshot();
        Assert.Equal(10, on.Profit.Profit);
        Assert.Equal(10, on.Profit.DropsNpcValue);
        Assert.Equal(2, on.Drops.Count);
        var potion = on.Drops.Single(d => d.Item == "Red Potion");
        Assert.True(potion.IsConsumable);
        Assert.False(potion.Counted);
        Assert.Equal(50, potion.NpcValue);
    }

    [Fact]
    public void An_unpriced_consumable_left_out_is_not_counted_as_unpriced_either()
    {
        var prices = new PriceBook { Consumables = new ConsumableCatalog() };
        prices.Consumables.Import([new ConsumableCsvRow(2, "Pure Water", ConsumableKind.Food, null, null, [], null)]);
        var s = new TrackerSession(prices, time: _time, profit: _profit);
        s.FeedPickupLog(["Pure Water (+3) earned (Use)", "Snail Shell (+2) earned (Etc)"]);
        Assert.Equal(2, s.Snapshot().Profit.UnpricedItems);
        _profit.LeaveOutConsumables = true;
        Assert.Equal(1, s.Snapshot().Profit.UnpricedItems);
    }

    [Fact]
    public void Map_lines_keep_the_consumables_value_apart()
    {
        _profit.LeaveOutConsumables = true; // the line keeps everything either way
        var line = Looted().Snapshot().ByMap!.Single();
        Assert.Equal(60, line.ItemsNpcValue);
        Assert.Equal(50, line.ConsumablesNpcValue);

        var saved = SessionRecord.From(T0, Looted().Snapshot()).ByMap!.Single();
        Assert.Equal(50, saved.ConsumablesNpcValue);
    }

    [Fact]
    public void The_map_list_follows_the_box_for_saved_sessions()
    {
        var line = new SessionMapRecord
        {
            Map = "Snail Hunting Ground I", PlayMinutes = 60, ExpGained = 1000, MesosPickedUp = 0,
            ItemsNpcValue = 60, ConsumablesNpcValue = 50,
        };
        var history = new[] { new SessionRecord { Started = T0.AddHours(-2), Ended = T0.AddHours(-1), PlayMinutes = 60, ByMap = [line] } };
        double Rate(bool leaveOut) => MapTierList.Build(history, null,
            new MapTierQuery(Mesos: true, MesosWithItems: true, LeaveOutConsumables: leaveOut), T0).Ranked.Single().Rate;
        Assert.Equal(60, Rate(false), 3);
        Assert.Equal(10, Rate(true), 3);
    }

    [Fact]
    public void Older_lines_without_the_field_count_everything()
    {
        var line = System.Text.Json.JsonSerializer.Deserialize<SessionMapRecord>(
            """{"map":"Ant Tunnel I","playMinutes":60,"itemsNpcValue":60}""", SessionLog.Json)!;
        Assert.Equal(0, line.ConsumablesNpcValue);
        Assert.Null(line.ConsumablesFmValue);
    }

    [Fact]
    public void Meso_goals_leave_out_what_is_not_counted()
    {
        var book = new GoalBook();
        var s = Make(drops:
        [
            new DropLine("Red Potion", 10, 50, null, IsConsumable: true, Counted: false, Value: 50),
            new DropLine("Snail Shell", 10, 10, null, Value: 10),
        ]);
        Assert.Equal(10, book.Worth(new Goal { Kind = GoalKind.MesoWorth }, s).Worth);
    }
}
