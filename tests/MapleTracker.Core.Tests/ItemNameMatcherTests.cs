using MapleTracker.Core.Parsing;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>Snapping drop readings to known item names (ITEM-NAMES-PLAN, part C0).</summary>
public class ItemNameMatcherTests
{
    private static readonly string[] Known =
    [
        "Squishy Liquid", "Blue Snail Shell", "Red Snail Shell", "Snail Shell", "Blue Mushroom Cap",
        "Green Mushroom Cap", "Orange Mushroom Cap", "Pumpkin Piece", "Arrows for Bows", "Arrows for Crossbows",
        "Mushroom Spore", "Pig's Ribbon", "Red Potion", "Blue Potion", "White Potion", "Tree Branch", "Stiff Feather",
        "Leather",
    ];

    /// <summary>The candidates the pickup reader draws and compares: the right name among the closest, also for poor readings.</summary>
    [Theory]
    [InlineData("Ora??ge ?otion", "Red Potion")] // not in the list: still a potion among the closest
    [InlineData("rnp?n Pi?ce", "Pumpkin Piece")]  // first letters lost
    [InlineData("BI?e S??il Shell", "Blue Snail Shell")]
    [InlineData("Green Mushroo...", "Green Mushroom Cap")]
    public void Closest_names_include_the_item(string reading, string item)
    {
        var closest = ItemNameMatcher.Closest(reading, Known, 5);
        Assert.Equal(5, closest.Count);
        Assert.Contains(item, closest);
    }

    /// <summary>
    /// 2026-12-29: "Curse Eye Tail" with "Curse" behind a tree trunk read as "Eye Tail": a capital, yet not the name's start
    /// (taken for one, only names as wide were drawn and "Emerald" won).
    /// </summary>
    [Theory]
    [InlineData("Eye Tail", true)]
    [InlineData("Eve Tail", true)]       // y read as v
    [InlineData("Mushroom Cap", true)]   // a later word of three names
    [InlineData("Snail Shell", false)]   // a name of its own
    [InlineData("Red Potion", false)]
    [InlineData("Emerald", false)]       // like no known name at all
    [InlineData("Cap", false)]           // too little of it to tell
    public void A_reading_may_start_at_a_later_word(string reading, bool later)
    {
        string[] names = [.. Known, "Curse Eye Tail", "Cold Eye Tail", "Emerald Ore"];
        Assert.Equal(later, ItemNameMatcher.StartsAtLaterWord(reading, ItemNameMatcher.Closest(reading, names, 30)));
    }

    [Fact]
    public void Closest_names_come_closest_first() =>
        Assert.Equal("Blue Snail Shell", ItemNameMatcher.Closest("BI?e S??il Shell", Known, 3)[0]);

    /// <summary>The misreadings of the session of 2026-12-02 (plan section 1), with the item they were.</summary>
    [Theory]
    [InlineData("Squishy Liquid", "Squishy Liquid")]
    [InlineData("Sguis?y Liquid", "Squishy Liquid")]    // g for q, '?' for h
    [InlineData("??y Liguid", "Squishy Liquid")]         // cut inside a word
    [InlineData("BI0e Snail Shell", "Blue Snail Shell")] // I for l, 0 for u
    [InlineData("Purnpkin Piece", "Pumpkin Piece")]      // rn for m
    [InlineData("r Bows", "Arrows for Bows")]            // cut inside a word
    [InlineData("room Spore", "Mushroom Spore")]
    [InlineData("Green Mushroo", "Green Mushroom Cap")]  // the game cuts long names
    [InlineData("??en Mushroo", "Green Mushroom Cap")]
    [InlineData("Green Mushraa... HI", "Green Mushroom Cap")] // aa for oo, a stray "HI" after the cut
    [InlineData("?Pig's Ribbon", "Pig's Ribbon")]
    [InlineData("R?? S?ail ?hell", "Red Snail Shell")]
    [InlineData("red potion", "Red Potion")]
    [InlineData("Tree Bran?", "Tree Branch")]
    public void Snaps_a_misreading_to_its_item(string reading, string item) =>
        Assert.Equal(item, ItemNameMatcher.Snap(reading, Known));

    private static readonly string[] DampForest =
    [
        "Jr. Necki Skin", "Jr. Necki Leather", "Octopus Leg", "Pie Flour", "Milk Jug", "Pumpkin Piece", "Red Potion",
        "Orange Potion", "Squishy Liquid", "Slime Bubble", "Fragment of Magic Rock", "Red Thief Hood",
    ];

    /// <summary>Misreadings of the session of 2026-12-04 (Damp Forest, with a controller) that stayed unnamed.</summary>
    [Theory]
    [InlineData("Jr..Necki Skin", "Jr. Necki Skin")]          // its space read as a dot: no "..." cut mark
    [InlineData("Ie Flour", "Pie Flour")]                     // cut inside a word, its "i" read as I
    [InlineData("Fragment of Ma...", "Fragment of Magic Rock")] // the real cut mark still is one
    public void Snaps_a_misreading_from_the_damp_forest(string reading, string item) =>
        Assert.Equal(item, ItemNameMatcher.Snap(reading, DampForest));

    private static readonly string[] Arrows =
    [
        "Arrows for Bows", "Bronze Arrows for Bows", "Steel Arrows for Bows", "Arrows for Crossbows",
        "Bronze Arrows for Crossbows", "Steel Arrows for Crossbows", "Aquamarine Ore", "Aquamarine", "Amethyst Ore",
    ];

    /// <summary>Misreadings of the session of 2026-12-05 that stayed unnamed.</summary>
    [Theory]
    [InlineData("Arrows for Cros...", "Arrows for Crossbows")] // names are cut at the end only: no "Bronze Arrows..."
    [InlineData("Aquamanne Ore", "Aquamarine Ore")]            // "ri" run together into an n
    public void Snaps_a_misreading_from_the_rocky_mountains(string reading, string item) =>
        Assert.Equal(item, ItemNameMatcher.Snap(reading, Arrows));

    [Fact]
    public void A_reading_cut_at_its_start_stays_unsure_between_names_it_ends()
    {
        // "rows for Cros..." could be the end of each of them.
        Assert.Null(ItemNameMatcher.Snap("rows for Cros...", Arrows));
    }

    [Theory]
    [InlineData("?l Shell")]      // a shell, but which one
    [InlineData("KI")]            // too little to go on
    [InlineData("earned Potion")] // part of another line
    [InlineData("Snail")]
    [InlineData("Maple Leaf")]    // not in the list
    [InlineData("Leathr")]        // under 8 letters: a real letter missing is too much
    public void Leaves_a_reading_alone_when_no_name_clearly_fits(string reading) =>
        Assert.Null(ItemNameMatcher.Snap(reading, Known));

    [Theory]
    [InlineData("Blue Snail Shell", "Red Snail Shell")]
    [InlineData("Blue Potion", "Red Potion")]
    [InlineData("Arrows for Bows", "Arrows for Crossbows")]
    [InlineData("Leather", "Stiff Feather")]
    public void Names_that_differ_in_a_real_letter_stay_apart(string a, string b)
    {
        Assert.Equal(a, ItemNameMatcher.Snap(a, [b, a]));
        Assert.Equal(b, ItemNameMatcher.Snap(b, [a, b]));
        Assert.Null(ItemNameMatcher.Snap(a, [b]));
    }

    [Theory]
    [InlineData("Blue Mushroorn Cap", "Blue Mushroom Cap")] // rn ↔ m
    [InlineData("Blue Mushrooom Cap", "Blue Mushroom Cap")] // one letter too many, in a long name
    [InlineData("Arrovvs for Bows", "Arrows for Bows")]     // vv ↔ w
    [InlineData("Tree Brancl", "Tree Branch")]              // one wrong letter in 10
    [InlineData("5quishy L1quid", "Squishy Liquid")]        // 5 for S, 1 for i
    [InlineData("TreeBranch", "Tree Branch")]               // a lost space
    public void Look_alikes_and_small_slips(string reading, string item) =>
        Assert.Equal(item, ItemNameMatcher.Snap(reading, Known));

    [Fact]
    public void Misreadings_of_the_session_of_2026_12_04()
    {
        // Every drop name of that name start in the game data, so these must win clearly.
        string[] names =
        [
            "Charm of the Undead", "Gold Ore", "Gold Brace", "Gold Brist", "Gold Ingot", "Gold Earrings", "Gold Rover",
            "Gold Pow", "Gold Eyes", "Bronze Ore", "Silver Ore", "Horny Mushroom Cap",
        ];
        Assert.Equal("Charm of the Undead", ItemNameMatcher.Snap("Charm of the IJ... x1", names)); // U broken in two
        Assert.Equal("Charm of the Undead", ItemNameMatcher.Snap("Charm of the U", names));        // the game's cut
        Assert.Equal("Gold Ore", ItemNameMatcher.Snap("Gold ?r?", names));                          // faded line
    }

    [Fact]
    public void A_name_listed_twice_is_one_name() =>
        Assert.Equal("Tree Branch", ItemNameMatcher.Snap("Tree Bran?h", ["Tree Branch", "tree branch", "Pie Flour"]));

    [Fact]
    public void Nothing_known_snaps_nothing() => Assert.Null(ItemNameMatcher.Snap("Tree Branch", []));
}

public class DropSnappingTests
{
    [Fact]
    public void A_snapped_line_keeps_its_real_name()
    {
        var drops = new DropTracker();
        drops.Add("Squishy Liquid", 1, "Etc", known: true);
        drops.Add("?quishy Liquid", 1, "Etc");  // not snapped, but a reading of it
        drops.Add("Squishy Liquid", 2, "Etc", known: true);

        var line = Assert.Single(drops.Entries);
        Assert.Equal(("Squishy Liquid", 4L, true), (line.Item, line.Count, line.Known));
    }

    [Fact]
    public void A_known_name_takes_over_a_line_of_readings()
    {
        var drops = new DropTracker();
        drops.Add("Tree Bran?", 1, "Etc");
        drops.Add("Tree Branch", 1, "Etc", known: true);
        drops.Add("Tree Bran??", 1, "Etc");

        var line = Assert.Single(drops.Entries);
        Assert.Equal(("Tree Branch", 3L), (line.Item, line.Count));
    }

    [Fact]
    public void Two_known_items_never_merge()
    {
        var drops = new DropTracker();
        drops.Add("Red Snail Shell", 1, "Etc", known: true);
        drops.Add("Snail Shell", 1, "Etc", known: true);

        Assert.Equal(2, drops.Entries.Count);
    }

    [Fact]
    public void The_session_counts_misreadings_under_the_names_the_price_book_knows()
    {
        var prices = new PriceBook();
        foreach (var name in new[] { "Squishy Liquid", "Blue Snail Shell", "Red Snail Shell", "Pumpkin Piece" })
            prices.Set(new ItemPrice(name, 10, null, null, PriceSource.Manual));
        var s = new TrackerSession(prices, time: new FakeTimeProvider());

        s.FeedPickupLog(["Sguis?y Liquid (+1) earned (Etc)"]);
        s.FeedPickupLog(["Sguis?y Liquid (+1) earned (Etc)", "BI0e Snail Shell (+1) earned (Etc)"]);
        s.FeedPickupLog(["Sguis?y Liquid (+1) earned (Etc)", "BI0e Snail Shell (+1) earned (Etc)", "Purnpkin Piece (+1) earned (Etc)"]);
        s.FeedPickupLog(["??y Liguid (+2) earned (Etc)"]);
        s.FeedPickupLog(["??y Liguid (+2) earned (Etc)"]); // a line counts once it has been read twice

        var drops = s.Snapshot().Drops.ToDictionary(d => d.Item, d => d.Count);
        Assert.Equal(new Dictionary<string, long> { ["Squishy Liquid"] = 3, ["Blue Snail Shell"] = 1, ["Pumpkin Piece"] = 1 }, drops);
        Assert.Equal(50, s.Snapshot().Profit.DropsNpcValue);
    }
}
