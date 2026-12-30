using MapleTracker.Core.GameData;

namespace MapleTracker.Core.Tests;

/// <summary>
/// Saved minimap readings → the game data's own map name, as shared totals name maps (docs/shared-data/CONTRACT.md, section 0).
/// The readings are real ones from saved sessions; the maps are maplestory.io's MCW 3.1 entries for them (id, name, street).
/// </summary>
public sealed class GameMapNamesTests
{
    public static readonly GameMapInfo[] Maps =
    [
        new(10, "Mushroom Town", "Maple Road"),
        new(20, "Mushroom Town", "Maple Road"),
        new(10001000, "Henesys", "Victoria Road"),
        new(10001010, "Henesys Hunting Ground I", "Victoria Road"),
        new(10001011, "Henesys Hunting Ground II", "Victoria Road"),
        new(10001012, "Henesys Hunting Ground III", "Victoria Road"),
        new(10001050, "Henesys Park", "Victoria Road"),
        new(10001060, "The Hill East of Henesys", "Victoria Road"),
        new(10001070, "The Rain-Forest East of Henesys", "Victoria Road"),
        new(10001080, "The Forest East of Henesys", "Victoria Road"),
        new(10001081, "The Blue Mushroom Forest", "Hidden Street"),
        new(10001082, "Utah's Pig Farm", "Hidden Street"),
        new(10001090, "The Road to the Dungeon", "Warning Street"),
        new(10001103, "Golem's Temple I", "Victoria Road"),
        new(10001104, "Golem's Temple II", "Victoria Road"),
        new(10001105, "Golem's Temple III", "Victoria Road"),
        new(10001106, "Golem's Temple IV", "Victoria Road"),
        new(10002004, "Marr's Forest", "Hidden Street"),
        new(10004000, "Perion", "Victoria Road"),
        new(10005060, "Ant Tunnel I", "Dungeon"),
        new(10005061, "Ant Tunnel II", "Dungeon"),
    ];

    public static readonly GameMapNames Names = new("3.1", Maps);

    [Theory]
    // The real readings.
    [InlineData("Victoria Road: Henesys", "Henesys")]
    [InlineData("Victoria Road: The Forest East of Henesy", "The Forest East of Henesys")] // cut off
    [InlineData("Victoria Road: The Rain-Forest East of He", "The Rain-Forest East of Henesys")] // cut off: the start of one name only
    [InlineData("Dungeon: Ant Tunnel I", "Ant Tunnel I")]
    [InlineData("Dunoeon: Ant Tunnel I", "Ant Tunnel I")] // a misread street
    [InlineData("D unoeon: Ant Tunnel I", "Ant Tunnel I")]
    [InlineData("Hidden Street: Lujj'", null)] // garbled past knowing
    [InlineData("Hidden Street: Lilli'", null)]
    [InlineData("Hidden Street: The Blue Mushroon Forest", "The Blue Mushroom Forest")]
    [InlineData("Warning Street: The Road to the Dungeon", "The Road to the Dungeon")]
    [InlineData("Victoria Road: Henesys Hunting Groundl", "Henesys Hunting Ground I")] // a space lost, l for I
    [InlineData("Victoria Road: Henesys Huntino Ground I", "Henesys Hunting Ground I")] // a letter misread, none lost: not II
    [InlineData("Unknown map", null)]
    // Other ways a reading comes.
    [InlineData("Henesys", "Henesys")] // already the bare name
    [InlineData("Victoria Road Henesys", "Henesys")] // the colon not read
    [InlineData("Dungeon: Ant Tunnel l", "Ant Tunnel I")] // l for I
    [InlineData("Dungeon: AntTunnel II", "Ant Tunnel II")] // a space lost
    [InlineData("Maple Road: Mushroom Town", "Mushroom Town")] // two maps of one name: one name
    [InlineData("Mushroom Town", "Mushroom Town")]
    // Left out: never guessed.
    [InlineData("Dungeon: Ant Tunnel", null)] // I and II both one letter or two away
    [InlineData("Victoria Road: Golem's Temple", null)] // I, II, III
    [InlineData("Victoria Road: Henesys Hunting Ground", null)] // I, II, III
    [InlineData("Victoria Road: Golem's Tem", null)] // cut off: the start of four names
    [InlineData("Victoria Road: The Rai", null)] // cut off too short to tell
    [InlineData("Victoria Road: Kerning City", null)] // not in the data
    [InlineData("", null)]
    public void A_reading_becomes_the_game_datas_name_or_is_left_out(string reading, string? expected) =>
        Assert.Equal(expected, Names.Canonical(reading));

    [Fact]
    public void Equally_close_names_are_told_apart_by_the_street()
    {
        // Made up: two names one letter from the reading, in different streets.
        var names = new GameMapNames("1.0", [new(1, "Sand Field", "Desert Road"), new(2, "Band Field", "Rainbow Street")]);
        Assert.Equal("Sand Field", names.Canonical("Desert Road: Hand Field"));
        Assert.Equal("Band Field", names.Canonical("Rainbow Streel: Hand Field")); // the street read with a mistake still fits
        Assert.Null(names.Canonical("Hand Field")); // no street: can't tell
        Assert.Null(names.Canonical("Florina Road: Hand Field")); // a street of neither
    }

    [Theory]
    [InlineData("Ant Tunnel I", "Ant Tunnel I")]
    [InlineData("Dungeon: Ant Tunnel I", "Ant Tunnel I")]
    [InlineData("Dunoeon: Ant Tunnel I", "Ant Tunnel I")] // the street doesn't name the map
    [InlineData("Dungeon:Ant Tunnel l", "Ant Tunnel I")]
    [InlineData("victoria road: the forest east of henesys", "The Forest East of Henesys")]
    [InlineData("Victoria Road: The Forest East of Henesy", null)] // a guess: the app's to make, not the aggregator's
    [InlineData("Hidden Street: The Blue Mushroon Forest", null)]
    [InlineData("Unknown map", null)]
    public void Exact_takes_only_names_equal_but_for_the_street_spaces_case_and_l_for_I(string name, string? expected) =>
        Assert.Equal(expected, Names.Exact(name));
}
