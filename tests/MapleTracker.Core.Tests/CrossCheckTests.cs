using MapleTracker.Core.Diagnostics;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

public class CrossCheckTests
{
    private static void Confirm(MesoTracker m, long mesos)
    {
        m.FeedInventory(mesos);
        m.FeedInventory(mesos);
    }

    [Fact]
    public void Meso_pickups_are_checked_against_the_inventory()
    {
        var m = new MesoTracker(new FakeTimeProvider());
        Confirm(m, 1000);
        Assert.Null(m.Stats(TimeSpan.FromMinutes(1)).Check);

        m.AddPickup(14);
        m.AddPickup(20);
        Confirm(m, 1034);              // matches
        m.AddPickup(14);
        m.AddPickup(14);               // counted twice, picked up once
        Confirm(m, 1048);

        var check = m.Stats(TimeSpan.FromMinutes(1)).Check!;
        Assert.Equal(2, check.Stretches);
        Assert.Equal(48, check.InventoryGain);
        Assert.Equal(62, check.PickedUp);
        Assert.Equal(14, check.Difference);
    }

    [Fact]
    public void Meso_stretches_with_spending_are_left_out()
    {
        var m = new MesoTracker(new FakeTimeProvider());
        Confirm(m, 1000);
        m.AddPickup(30);
        Confirm(m, 500);               // bought something
        m.AddPickup(10);
        Confirm(m, 505);               // a message of 10, but the inventory rose 5

        var check = m.Stats(TimeSpan.FromMinutes(1)).Check!;
        Assert.Equal(1, check.Stretches);
        Assert.Equal(5, check.InventoryGain);
        Assert.Equal(10, check.PickedUp);
    }

    [Fact]
    public void Meso_messages_missed_between_two_inventory_readings_are_filled_in()
    {
        // 2026-12-06: between two looks at the inventory 2–16% of the mesos had no message read.
        var m = new MesoTracker(new FakeTimeProvider());
        Confirm(m, 166728);
        for (var i = 0; i < 50; i++) m.AddPickup(58); // 2,900 read
        Confirm(m, 170199);                            // 3,471 gained: 571 missed
        m.AddPickup(40);
        Confirm(m, 175240);                            // an NPC sale: far more than any missed pickup
        Confirm(m, 175300);                            // nothing counted in between: no pickup to fill in

        var s = m.Stats(TimeSpan.FromMinutes(10));
        Assert.Equal(571, s.FilledIn);
        Assert.Equal(2900 + 571 + 40, s.PickedUp);
        Assert.Equal(2900 + 40, s.Check!.PickedUp); // the check stays on the messages
    }

    [Fact]
    public void Exp_messages_the_bar_never_shows_are_over_counted()
    {
        var time = new FakeTimeProvider();
        var k = new KillTracker(time);
        k.Kill(10, "Map");
        k.BarGain(10, "Map");       // matched
        k.Kill(10, "Map");
        k.Kill(10, "Map");          // the same message counted twice
        time.Advance(TimeSpan.FromSeconds(1));
        k.BarGain(10, "Map");
        Assert.Equal(0, k.Stats(TimeSpan.FromMinutes(1)).OverCountedExp); // the bar may still catch up

        time.Advance(KillTracker.CreditExpiry + TimeSpan.FromSeconds(1));
        var stats = k.Stats(TimeSpan.FromMinutes(1));
        Assert.Equal(10, stats.OverCountedExp);
        Assert.Equal(0, stats.EstimatedMissed);
    }

    [Fact]
    public void Exp_message_read_before_the_bar_moves_is_not_over_counted()
    {
        var time = new FakeTimeProvider();
        var k = new KillTracker(time);
        k.Kill(26, "Map");
        time.Advance(TimeSpan.FromSeconds(3));
        k.BarGain(26, "Map");
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, k.Stats(TimeSpan.FromMinutes(2)).OverCountedExp);
    }

    [Fact]
    public void Consumable_counts_are_confirmed_and_can_start_over()
    {
        var c = new ConsumableTracker();
        c.Feed("r0c3", 152);
        Assert.False(c.Counts.ContainsKey("r0c3"));
        c.Feed("r0c3", 152);
        Assert.Equal(152, c.Counts["r0c3"]);
        c.Feed("r0c3", 150);
        c.Feed("r0c3", 150);
        Assert.Equal(2, c.Used["r0c3"]);

        // Something else in the slot: its count is not a drop from the old one.
        c.Forget("r0c3");
        c.Feed("r0c3", 20);
        c.Feed("r0c3", 20);
        Assert.Equal(20, c.Counts["r0c3"]);
        Assert.Equal(2, c.Used["r0c3"]);
    }

    [Fact]
    public void Unknown_quick_slot_digit_saves_a_screenshot()
    {
        var policy = new ScreenshotPolicy();
        var signals = new ScreenshotSignals(StatusReadable: true, PickupLineUnread: false, PickupRecognized: false,
            InventoryOpen: false, HpOrMpJumped: false, MapChanged: false, LevelUp: false, Death: false,
            QuickSlotUnknownDigit: true);
        Assert.Equal("quickslot-unknown-digit", policy.Decide(DateTimeOffset.UnixEpoch, signals));
    }
}
