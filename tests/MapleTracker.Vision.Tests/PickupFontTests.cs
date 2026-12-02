using MapleTracker.Vision.Glyphs;

namespace MapleTracker.Vision.Tests;

public class PickupFontTests
{
    [Fact]
    public void Knows_every_letter_and_digit()
    {
        var known = GlyphClassifier.LoadPickupFont().Templates.Select(t => t.Char).ToHashSet();
        const string all = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789()+";
        Assert.Equal("", string.Concat(all.Where(c => !known.Contains(c)))); // lists any missing
    }

    [Theory]
    [InlineData("Maple Leaf", "Maple Leaf")]
    [InlineData("BIue Snail SheIl", "Blue Snail Shell")]
    [InlineData("lron Ore", "Iron Ore")]
    [InlineData("EXlT", "EXIT")]
    [InlineData("AIl", "All")]
    [InlineData("?Iue Po?on", "?lue Po?on")]
    public void Reads_a_bar_as_I_or_l_from_its_neighbours(string read, string expected) =>
        Assert.Equal(expected, GlyphLine.BarsToLetters(read));
}
