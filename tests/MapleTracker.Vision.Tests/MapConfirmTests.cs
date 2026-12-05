namespace MapleTracker.Vision.Tests;

public class MapConfirmTests
{
    [Fact]
    public void A_name_read_twice_in_a_row_counts()
    {
        var readings = new List<string>();
        Assert.False(TrackerEngine.MapConfirmed(readings, "Dungeon: Damp Forest"));
        Assert.True(TrackerEngine.MapConfirmed(readings, "Dungeon: Damp Forest"));
    }

    [Fact]
    public void A_name_read_two_ways_by_turns_still_counts()
    {
        // Sleepywood, as read on the player's frames: the two spellings came by turns, so neither was read twice in
        // a row and the map stayed "Damp Forest" for six minutes.
        var readings = new List<string>();
        Assert.False(TrackerEngine.MapConfirmed(readings, "Dungeon: Sleepywoorl"));
        Assert.False(TrackerEngine.MapConfirmed(readings, "Dungeon: Sleepywoot"));
        Assert.True(TrackerEngine.MapConfirmed(readings, "Dungeon: Sleepywoorl"));
        Assert.True(TrackerEngine.MapConfirmed(readings, "Dungeon: Sleepywoot"));
    }

    [Fact]
    public void A_one_off_misreading_does_not_count()
    {
        var readings = new List<string>();
        TrackerEngine.MapConfirmed(readings, "Dungeon: Damp Forest");
        TrackerEngine.MapConfirmed(readings, "Dungeon: Damp Forest");
        Assert.False(TrackerEngine.MapConfirmed(readings, "War ning Street: Henesys Dunoeon Entrance"));
        Assert.True(TrackerEngine.MapConfirmed(readings, "Dungeon: Damp Forest"));
        Assert.False(TrackerEngine.MapConfirmed(readings, "Dungeon: Swampy Land"));
        Assert.False(TrackerEngine.MapConfirmed(readings, "Dungeon: Sleepywood"));
    }
}
