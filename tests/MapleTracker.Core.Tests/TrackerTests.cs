using MapleTracker.Core.Pricing;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

public class PickupLogDeduplicatorTests
{
    [Fact]
    public void Counts_each_line_once_as_the_log_scrolls()
    {
        var d = new PickupLogDeduplicator();
        Assert.Equal(["A (+7)"], d.Feed(["A (+7)"]));
        Assert.Equal(["B (+16)"], d.Feed(["A (+7)", "B (+16)"]));
        Assert.Empty(d.Feed(["A (+7)", "B (+16)"]));            // nothing new
        Assert.Equal(["C (+3)"], d.Feed(["B (+16)", "C (+3)"])); // A faded out at the top
        Assert.Empty(d.Feed(["C (+3)"]));                        // B faded too
    }

    [Fact]
    public void Identical_messages_in_a_row_are_counted_separately()
    {
        var d = new PickupLogDeduplicator();
        d.Feed(["mesos (+7)"]);
        Assert.Equal(["mesos (+7)"], d.Feed(["mesos (+7)", "mesos (+7)"]));
        Assert.Equal(["mesos (+7)"], d.Feed(["mesos (+7)", "mesos (+7)", "mesos (+7)"]));
    }

    [Fact]
    public void Tolerates_small_ocr_differences_but_not_different_numbers()
    {
        var d = new PickupLogDeduplicator();
        d.Feed(["You have gained mesos (+16)"]);
        Assert.Empty(d.Feed(["You have gainad mesos (+16)"]));               // one letter misread
        Assert.Single(d.Feed(["You have gainad mesos (+16)", "You have gained mesos (+18)"]));
    }
}

public class ExpTrackerTests
{
    private readonly FakeTimeProvider _time = new();

    private ExpTracker Feed(ExpTracker t, long exp, decimal pct, int seconds = 1, int times = 2)
    {
        for (var i = 0; i < times; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(seconds));
            t.Feed(exp, pct);
        }
        return t;
    }

    [Fact]
    public void First_reading_must_be_seen_twice()
    {
        var t = new ExpTracker(_time);
        Assert.False(t.Feed(1000, 10.00m));
        Assert.True(t.Feed(1000, 10.00m));
    }

    [Fact]
    public void Learns_requirement_and_rate()
    {
        var t = new ExpTracker(_time); // level needs 34,320 EXP
        Feed(t, 23785, 69.30m);
        Feed(t, 24128, 70.30m, seconds: 30);
        Feed(t, 24471, 71.30m, seconds: 30);

        Assert.InRange(t.Requirement!.Value, 34_300, 34_340);
        var s = t.Stats();
        Assert.Equal(686, s.GainedSession);
        Assert.True(s.PerHourRecent > 0);
        Assert.InRange(s.ExpToLevel!.Value, 9_830, 9_870);
        Assert.NotNull(s.TimeToLevel);
    }

    [Fact]
    public void Rejects_a_one_off_misread()
    {
        var t = new ExpTracker(_time);
        Feed(t, 23785, 69.30m);
        Feed(t, 24128, 70.30m);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(t.Feed(84128, 70.31m)); // digit misread: doesn't fit 34,320 per level
        Feed(t, 24130, 70.31m);
        Assert.Equal(24130 - 23785, t.GainedSession);
    }

    [Fact]
    public void Level_up_counts_the_rest_of_the_old_level()
    {
        var t = new ExpTracker(_time);
        Feed(t, 30000, 87.41m);
        Feed(t, 34000, 99.07m);
        Feed(t, 100, 0.25m); // new level (40,000 needed)

        Assert.Equal(1, t.LevelUps);
        Assert.InRange(t.GainedSession, 4000 + 320 + 100 - 10, 4000 + 320 + 100 + 10);
    }

    [Fact]
    public void Small_drop_is_a_death()
    {
        var t = new ExpTracker(_time);
        Feed(t, 30000, 87.41m);
        Feed(t, 27000, 78.67m);
        Assert.Equal(1, t.Deaths);
        Assert.Equal(3000, t.LostSession);
        Assert.Equal(0, t.LevelUps);
    }

    [Fact]
    public void Long_gaps_are_not_play_time()
    {
        var t = new ExpTracker(_time);
        Feed(t, 1000, 10.00m);
        _time.Advance(TimeSpan.FromMinutes(30)); // alt-tabbed
        Feed(t, 1100, 11.00m);
        Assert.True(t.PlayTime < TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void Misread_percentage_flipping_back_and_forth_counts_nothing()
    {
        var t = new ExpTracker(_time);
        Feed(t, 23785, 69.30m);
        // A dropped % digit read twice in a row ("6.93" for "69.30"), then the right value again, many times.
        // This used to count as a level-up (and a whole level of EXP) every time.
        for (var i = 0; i < 5; i++)
        {
            Feed(t, 23785, 6.93m);
            Feed(t, 23785, 69.30m);
        }
        Assert.Equal(0, t.GainedSession);
        Assert.Equal(0, t.LevelUps);
        Assert.Equal(0, t.Deaths);

        // Real gains still count afterwards.
        Feed(t, 24128, 70.30m);
        Feed(t, 24471, 71.30m);
        Assert.Equal(686, t.GainedSession);
    }

    [Fact]
    public void Misread_exp_digit_read_twice_counts_nothing()
    {
        var t = new ExpTracker(_time);
        Feed(t, 23785, 69.30m);
        Feed(t, 2378, 69.30m);  // lost a digit, read twice
        Feed(t, 23785, 69.30m); // and back
        Feed(t, 24128, 70.30m);
        Assert.Equal(0, t.LevelUps);
        Assert.Equal(0, t.Deaths);
        Assert.InRange(t.GainedSession, 0, 343);
    }

    [Fact]
    public void No_rate_in_the_first_minute()
    {
        var t = new ExpTracker(_time);
        Feed(t, 23785, 69.30m);
        Feed(t, 24128, 70.30m);
        Assert.Equal(0, t.Stats().PerHourRecent);
        Assert.Equal(0, t.Stats().PerHourSession);

        for (var i = 1; i <= 30; i++) Feed(t, 24128 + 10 * i, Math.Round((24128 + 10 * i) * 100m / 34_320m, 2));
        var s = t.Stats();
        Assert.Equal(343 + 300, s.GainedSession);
        Assert.InRange(s.PerHourRecent, 30_000, 40_000); // 643 EXP in 64 s
    }
}

public class MesoAndProfitTests
{
    [Fact]
    public void Inventory_mesos_need_two_equal_readings()
    {
        var m = new MesoTracker(new FakeTimeProvider());
        Assert.False(m.FeedInventory(443173));
        Assert.True(m.FeedInventory(443173));
        m.FeedInventory(450000);
        m.FeedInventory(450000);
        Assert.Equal(6827, m.Stats(TimeSpan.FromMinutes(10)).NetChange);
    }

    [Fact]
    public void Session_combines_pickups_prices_and_potions()
    {
        var prices = new PriceBook();
        prices.Set(new ItemPrice("Charm of the Undead", 15, null, 40, PriceSource.Manual));
        prices.Set(new ItemPrice("Red Potion", 25, 50, null, PriceSource.Manual));
        var time = new FakeTimeProvider();
        var s = new TrackerSession(prices, time: time);

        s.FeedPickupLog(["You have gained mesos (+16)", "Charm of the Undead (+1) earned (Etc)"]);
        s.FeedPickupLog(["You have gained mesos (+16)", "Charm of the Undead (+1) earned (Etc)", "Mystery Item (+1) earned (Etc)"]);
        foreach (var c in new[] { 100, 100, 97, 97 }) s.FeedPotionCount("Red Potion", c);

        var snap = s.Snapshot();
        Assert.Equal(16, snap.Mesos.PickedUp);
        Assert.Equal(2, snap.Drops.Count);
        var charm = snap.Drops.Single(d => d.Item == "Charm of the Undead");
        Assert.Equal("FM", charm.BetterChannel);
        Assert.Equal(15, snap.Profit.DropsNpcValue);
        Assert.Equal(40, snap.Profit.DropsFreeMarketValue);
        Assert.Equal(150, snap.Profit.PotionCost); // 3 potions × 50
        Assert.Equal(16 + 15 - 150, snap.Profit.Profit);
        Assert.Equal(1, snap.Profit.UnpricedItems);
    }

    [Fact]
    public void Price_book_round_trips()
    {
        var path = Path.Combine(Path.GetTempPath(), "mct-tests", Guid.NewGuid() + ".json");
        try
        {
            var book = new PriceBook();
            book.Set(new ItemPrice("Red Potion", 25, 50, null, PriceSource.Manual));
            book.Save(path);
            Assert.Equal(50, PriceBook.Load(path).Get("red potion")?.NpcBuyPrice);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
