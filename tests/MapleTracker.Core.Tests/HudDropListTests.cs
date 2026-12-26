using MapleTracker.Core.Tracking;
using Xunit;

namespace MapleTracker.Core.Tests;

public class HudDropListTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static DropLine Drop(string item, long count, bool known = true, long? value = null) =>
        new(item, count, null, null, Value: value) { Known = known };

    [Fact]
    public void Rows_are_the_most_valuable_first_and_unpriced_items_last()
    {
        var hud = new HudDropList().Update(
            [Drop("Horny Mushroom Cap", 23, value: 460), Drop("Firewood", 40), Drop("Opal Ore", 1, value: 1000), Drop("Quest Item", 2, value: 0), Drop("Wild Boar Tooth", 50)],
            T0, maxRows: 4);

        Assert.Equal(["Opal Ore", "Horny Mushroom Cap", "Quest Item", "Wild Boar Tooth"], hud.Rows.Select(r => r.Item));
        Assert.Equal(1, hud.MoreItems);
    }

    [Fact]
    public void Unpriced_rows_are_the_most_picked_up_first_and_the_rest_is_counted()
    {
        var list = new HudDropList();
        var hud = list.Update([Drop("Blue Potion", 3), Drop("Horny Mushroom Cap", 23), Drop("Orange Potion", 5), Drop("Firewood", 1)], T0, maxRows: 3);

        Assert.Equal(["Horny Mushroom Cap", "Orange Potion", "Blue Potion"], hud.Rows.Select(r => r.Item));
        Assert.Equal(1, hud.MoreItems);
        Assert.Equal(32, hud.Total);
    }

    [Fact]
    public void Unidentified_drops_are_counted_apart_and_get_no_row()
    {
        var hud = new HudDropList().Update([Drop("Firewood", 2), Drop("??y Liguid", 1, known: false), Drop("r Bows", 2, known: false)], T0, 5);

        Assert.Equal(["Firewood"], hud.Rows.Select(r => r.Item));
        Assert.Equal(2, hud.Total);
        Assert.Equal(3, hud.Unidentified);
    }

    [Fact]
    public void Unidentified_drops_take_one_of_the_rows()
    {
        var hud = new HudDropList().Update([Drop("Firewood", 2), Drop("Opal Ore", 1), Drop("r Bows", 2, known: false)], T0, maxRows: 2);

        Assert.Equal(["Firewood"], hud.Rows.Select(r => r.Item));
        Assert.Equal(1, hud.MoreItems);
    }

    [Fact]
    public void The_last_item_picked_up_is_remembered_after_it_stops_being_lit()
    {
        var list = new HudDropList();
        Assert.Null(list.Update([Drop("Firewood", 6), Drop("Opal Ore", 1)], T0, 5).Last);
        list.Update([Drop("Firewood", 6), Drop("Opal Ore", 2)], T0.AddSeconds(1), 5);

        var later = list.Update([Drop("Firewood", 6), Drop("Opal Ore", 2)], T0.AddMinutes(1), 5);

        Assert.Equal("Opal Ore", later.Last);
        Assert.All(later.Rows, r => Assert.Equal(0, r.Added));
    }

    [Fact]
    public void Nothing_is_lit_at_the_first_look()
    {
        var hud = new HudDropList().Update([Drop("Firewood", 6)], T0, 5);

        Assert.All(hud.Rows, r => Assert.Equal(0, r.Added));
    }

    [Fact]
    public void An_item_just_counted_is_lit_for_a_few_seconds()
    {
        var list = new HudDropList();
        list.Update([Drop("Firewood", 6)], T0, 5);

        var now = list.Update([Drop("Firewood", 7)], T0.AddSeconds(1), 5);
        var later = list.Update([Drop("Firewood", 7)], T0.AddSeconds(1) + HudDropList.LitFor, 5);

        Assert.Equal(1, now.Rows.Single().Added);
        Assert.Equal(0, later.Rows.Single().Added);
    }

    [Fact]
    public void Quick_pickups_add_up_while_lit()
    {
        var list = new HudDropList();
        list.Update([Drop("Firewood", 6)], T0, 5);
        list.Update([Drop("Firewood", 7)], T0.AddSeconds(1), 5);

        var hud = list.Update([Drop("Firewood", 8)], T0.AddSeconds(3), 5);

        Assert.Equal(2, hud.Rows.Single().Added);
    }

    [Fact]
    public void A_new_item_is_lit_and_shown_even_below_the_top_rows()
    {
        var list = new HudDropList();
        list.Update([Drop("Horny Mushroom Cap", 23), Drop("Orange Potion", 5)], T0, maxRows: 2);

        var hud = list.Update([Drop("Horny Mushroom Cap", 23), Drop("Orange Potion", 5), Drop("Opal Ore", 1)], T0.AddSeconds(1), maxRows: 2);

        Assert.Equal(["Horny Mushroom Cap", "Opal Ore"], hud.Rows.Select(r => r.Item));
        Assert.Equal(1, hud.Rows[1].Added);
        Assert.Equal(1, hud.MoreItems);
    }

    [Fact]
    public void A_new_session_lights_nothing()
    {
        var list = new HudDropList();
        list.Update([Drop("Firewood", 6)], T0, 5);

        var hud = list.Update([Drop("Wild Boar Tooth", 1)], T0.AddSeconds(1), 5);

        Assert.Equal(0, hud.Rows.Single().Added);
    }

    // What hovering shows.

    [Fact]
    public void A_row_carries_its_line_with_the_prices()
    {
        var line = new DropLine("Opal Ore", 2, 480, 600, Value: 600, FreeMarketNote: "typed in");

        Assert.Equal(line, new HudDropList().Update([line], T0, 5).Rows.Single().Line);
    }

    [Fact]
    public void Several_lines_of_one_item_are_added_up_to_the_number_in_the_cell()
    {
        var row = new HudDropList().Update(
            [
                new DropLine("Opal Ore", 2, 480, 600, Value: 600, FreeMarketNote: "typed in"),
                new DropLine("opal ore", 3, 720, 900, Value: 900, FreeMarketNote: "typed in"),
            ], T0, 5).Rows.Single();

        Assert.Equal(5, row.Count);
        Assert.Equal(new DropLine("Opal Ore", 5, 1200, 1500, Value: 1500, FreeMarketNote: "typed in"), row.Line);
    }

    [Fact]
    public void A_price_on_only_one_line_of_an_item_stays_the_price_of_one()
    {
        var line = HudDropList.Combine([new DropLine("Opal Ore", 2, 480, null, Value: 480), new DropLine("Opal Ore", 3, null, null)]);

        Assert.Equal(240, line.NpcValue / line.Count);
        Assert.Equal(1200, line.Value);
        Assert.Null(line.FreeMarketValue);
    }

    [Fact]
    public void An_unpriced_item_has_no_value_rather_than_zero()
    {
        var line = new HudDropList().Update([Drop("Firewood", 2), Drop("Firewood", 1)], T0, 5).Rows.Single().Line;

        Assert.Equal((3, null, null, null), (line.Count, line.NpcValue, line.FreeMarketValue, line.Value));
    }

    [Fact]
    public void An_item_not_counted_or_valued_at_npc_says_so_after_adding_up()
    {
        var potion = new DropLine("Red Potion", 1, 5, null, IsConsumable: true, Counted: false, Value: 5, AtNpcForLackOfFm: true);

        var line = new HudDropList().Update([potion, potion], T0, 5).Rows.Single().Line;

        Assert.False(line.Counted);
        Assert.True(line.AtNpcForLackOfFm);
        Assert.Equal(10, line.Value);
    }

    [Fact]
    public void Unidentified_drops_list_their_readings_the_most_picked_up_first()
    {
        var hud = new HudDropList().Update([Drop("??y Liguid", 1, known: false), Drop("Firewood", 2), Drop("r Bows", 2, known: false)], T0, 5);

        Assert.Equal(["r Bows", "??y Liguid"], hud.Readings.Select(d => d.Item));
        Assert.Equal(hud.Unidentified, hud.Readings.Sum(d => d.Count));
    }

    [Fact]
    public void The_hidden_items_are_those_without_a_row_the_most_valuable_first()
    {
        var list = new HudDropList();
        DropLine[] before = [Drop("Opal Ore", 1, value: 1000), Drop("Horny Mushroom Cap", 23, value: 460), Drop("Firewood", 40), Drop("Quest Item", 1), Drop("quest item", 1)];
        list.Update(before, T0, maxRows: 2);

        // Firewood is lit, so it takes the cap's row.
        var hud = list.Update([.. before, Drop("Firewood", 1)], T0.AddSeconds(1), maxRows: 2);

        Assert.Equal(["Opal Ore", "Firewood"], hud.Rows.Select(r => r.Item));
        Assert.Equal([("Horny Mushroom Cap", 23L, 460L), ("Quest Item", 2L, null)], hud.Hidden.Select(d => (d.Item, d.Count, d.Value)));
        Assert.Equal(hud.Total, hud.Rows.Sum(r => r.Count) + hud.Hidden.Sum(d => d.Count));
    }
}
