using MapleTracker.Core.Diagnostics;

namespace MapleTracker.Core.Tests;

public class ScreenshotPolicyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static ScreenshotSignals Quiet(
        bool readable = true, bool pickupText = false, bool pickup = false, bool inventory = false,
        bool jump = false, bool map = false, bool levelUp = false, bool death = false) =>
        new(readable, pickupText, pickup, inventory, jump, map, levelUp, death);

    [Fact]
    public void First_reading_gets_a_screenshot_then_one_after_every_quiet_ten_minutes()
    {
        var policy = new ScreenshotPolicy();
        Assert.Equal("periodic", policy.Decide(T0, Quiet()));
        Assert.Null(policy.Decide(T0.AddMinutes(9), Quiet()));
        Assert.Equal("periodic", policy.Decide(T0.AddMinutes(10), Quiet()));
    }

    [Fact]
    public void Quiet_period_counts_from_any_screenshot()
    {
        var policy = new ScreenshotPolicy();
        Assert.Equal("potion", policy.Decide(T0, Quiet(jump: true)));
        Assert.Null(policy.Decide(T0.AddMinutes(5), Quiet()));
        Assert.Equal("periodic", policy.Decide(T0.AddMinutes(10), Quiet()));
    }

    [Fact]
    public void Constant_activity_gives_many_early_shots_then_few()
    {
        var policy = new ScreenshotPolicy();
        int firstHour = 0, secondHour = 0;
        for (var s = 0; s < 7200; s++)
        {
            var busy = Quiet(pickupText: true, pickup: s % 3 == 0, inventory: s % 2 == 0, jump: s % 20 == 0, map: s % 600 == 0);
            if (policy.Decide(T0.AddSeconds(s), busy) is null) continue;
            if (s < 3600) firstHour++;
            else secondHour++;
        }
        Assert.InRange(firstHour, 15, 50);
        Assert.InRange(secondHour, 5, 25);
    }

    [Fact]
    public void Each_kind_backs_off_by_doubling()
    {
        var policy = new ScreenshotPolicy();
        Assert.Equal("potion", policy.Decide(T0, Quiet(jump: true)));
        Assert.Null(policy.Decide(T0.AddSeconds(59), Quiet(jump: true)));
        Assert.Equal("potion", policy.Decide(T0.AddMinutes(1), Quiet(jump: true)));      // waited 1 min
        Assert.Null(policy.Decide(T0.AddMinutes(2.5), Quiet(jump: true)));
        Assert.Equal("potion", policy.Decide(T0.AddMinutes(3), Quiet(jump: true)));      // waited 2 min
        Assert.Equal("potion", policy.Decide(T0.AddMinutes(7), Quiet(jump: true)));      // waited 4 min
    }

    [Fact]
    public void Shots_are_at_least_twenty_seconds_apart()
    {
        var policy = new ScreenshotPolicy();
        Assert.Equal("periodic", policy.Decide(T0, Quiet()));
        Assert.Null(policy.Decide(T0.AddSeconds(10), Quiet(map: true)));
        Assert.Equal("map", policy.Decide(T0.AddSeconds(20), Quiet(map: true)));
    }

    [Fact]
    public void Level_ups_and_deaths_are_never_skipped()
    {
        var policy = new ScreenshotPolicy();
        Assert.Equal("periodic", policy.Decide(T0, Quiet()));
        Assert.Equal("levelup", policy.Decide(T0.AddSeconds(1), Quiet(levelUp: true)));
        Assert.Equal("death", policy.Decide(T0.AddSeconds(2), Quiet(death: true)));
    }

    [Fact]
    public void Unrecognized_pickup_text_comes_before_recognized_pickups()
    {
        var policy = new ScreenshotPolicy();
        // A line that didn't read is worth a screenshot even when other lines did.
        Assert.Equal("pickup-unrecognized", policy.Decide(T0, Quiet(pickupText: true, pickup: true)));
        Assert.Equal("pickup", policy.Decide(T0.AddSeconds(30), Quiet(pickupText: true, pickup: true)));
    }

    [Fact]
    public void Potion_inventory_and_unreadable_status_each_get_their_own_shots()
    {
        var policy = new ScreenshotPolicy();
        Assert.Equal("potion", policy.Decide(T0, Quiet(jump: true)));
        Assert.Equal("inventory", policy.Decide(T0.AddSeconds(20), Quiet(inventory: true)));
        Assert.Equal("unreadable", policy.Decide(T0.AddSeconds(40), Quiet(readable: false)));
    }

    [Fact]
    public void An_opened_shop_window_and_an_unknown_quick_slot_icon_get_a_screenshot()
    {
        var policy = new ScreenshotPolicy();
        Assert.Equal("shop-window", policy.Decide(T0, Quiet() with { ShopWindowOpened = true }));
        Assert.Equal("quickslot-unknown-icon", policy.Decide(T0.AddMinutes(1), Quiet() with { QuickSlotUnknownIcon = true }));
    }
}
