using System.Text.Json;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>Kills per monster next to pickups per item, per map: what drop rates per monster are worked out from.</summary>
public class LootByMapTests
{
    private readonly FakeTimeProvider _time = new();

    private TrackerSession Session()
    {
        var prices = new PriceBook();
        foreach (var item in new[] { "Snail Shell", "Red Potion" }) prices.Set(new ItemPrice(item, 1, null, null, PriceSource.Manual));
        return new TrackerSession(prices, time: _time)
        {
            MobsForMap = map => map == "Snail Garden" ? [new MobInfo("Snail", 2), new MobInfo("Shroom", 5)]
                : map == "Snail Hill" ? [new MobInfo("Snail", 2)] : null,
        };
    }

    /// <summary>One message at a time, each on an otherwise empty log.</summary>
    private void Log(TrackerSession s, params string[] messages)
    {
        foreach (var m in messages)
        {
            s.FeedPickupLog([m]);
            for (var i = 0; i < 4; i++) // a line is gone once several reads in a row miss it
            {
                _time.Advance(TimeSpan.FromSeconds(5));
                s.FeedPickupLog(Array.Empty<string>());
            }
        }
    }

    private static SessionLootRecord On(SessionRecord r, string map) => r.LootByMap!.Single(m => m.Map == map);

    [Fact]
    public void Kills_and_pickups_stay_with_their_map()
    {
        var s = Session();
        s.FeedMapName("Snail Garden");
        Log(s, "You received EXP (+2)", "You received EXP (+5)", "You received EXP (+2)",
            "Snail Shell (+1) earned (Etc)", "Red Potion (+3) earned (Use)", "Red Potion (+1) earned (Use)", "You have gained mesos (+20)");
        s.FeedMapName("Snail Hill");
        Log(s, "You received EXP (+2)");

        var record = SessionRecord.From(_time.GetUtcNow(), s.Snapshot());
        var garden = On(record, "Snail Garden");
        Assert.Equal([("Snail", 2L), ("Shroom", 1L)], garden.Mobs.Select(m => (m.Mob, m.Kills)));
        Assert.All(garden.Mobs, m => Assert.Equal(0, m.Party));
        Assert.Equal(new LootLine("Red Potion", 2, 4), garden.Items[0]); // two pickups, four potions
        Assert.Equal(new LootLine("Snail Shell", 1, 1), garden.Items[1]);
        Assert.Equal(1, garden.MesoPickups);

        var hill = On(record, "Snail Hill"); // kills without loot count: they say what doesn't drop
        Assert.Equal(1, hill.Mobs.Single().Kills);
        Assert.Empty(hill.Items);
    }

    [Fact]
    public void Kills_of_no_known_monster_are_counted_apart()
    {
        var s = Session();
        s.FeedMapName("Somewhere Else");
        Log(s, "You received EXP (+7)");

        var map = On(SessionRecord.From(_time.GetUtcNow(), s.Snapshot()), "Somewhere Else");
        Assert.Empty(map.Mobs);
        Assert.Equal(1, map.UnnamedKills);
    }

    [Fact]
    public void It_is_written_to_the_log_line_and_read_back()
    {
        var s = Session();
        s.FeedMapName("Snail Hill");
        Log(s, "You received EXP (+2)", "Snail Shell (+1) earned (Etc)");

        var json = JsonSerializer.Serialize(SessionRecord.From(_time.GetUtcNow(), s.Snapshot()), SessionLog.Json);
        var map = On(JsonSerializer.Deserialize<SessionRecord>(json, SessionLog.Json)!, "Snail Hill");
        Assert.Equal(new MobKills("Snail", 1, 0, 0), map.Mobs.Single());
        Assert.Equal(new LootLine("Snail Shell", 1, 1), map.Items.Single());

        // Lines from older versions don't have it.
        Assert.Null(JsonSerializer.Deserialize<SessionRecord>("{}", SessionLog.Json)!.LootByMap);
    }
}
