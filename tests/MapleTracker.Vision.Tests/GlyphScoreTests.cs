using MapleTracker.Vision.Diagnostics;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using Xunit.Abstractions;

namespace MapleTracker.Vision.Tests;

/// <summary>The glyph reader's score over the live glyphs in the font files (see Calibrate "score" for the rest).</summary>
public class GlyphScoreTests(ITestOutputHelper output)
{
    [Fact]
    public void The_pickup_font_reads_the_live_glyphs()
    {
        var templates = GlyphClassifier.LoadPickupFont().Templates;
        foreach (var margin in new[] { 0, 0.02, GlyphClassifier.PickupMinMargin, 0.05, 0.08, 0.10 })
            output.WriteLine($"margin {margin:0.00}: {GlyphScore.CrossCheck(templates, t => GlyphClassifier.PickupFont(t, margin))}");

        var score = GlyphScore.CrossCheck(templates, t => GlyphClassifier.PickupFont(t));
        Assert.True(score.Wrong <= 1, score.ToString()); // a g read as q when this was written
        Assert.True(score.Right >= 532, score.ToString()); // 532 of 536 when this was written
    }

    [Fact]
    public void The_status_font_reads_every_live_glyph()
    {
        var score = GlyphScore.CrossCheck(GlyphClassifier.LoadDefault().Templates, t => new GlyphClassifier(t));
        output.WriteLine(score.ToString());
        Assert.Equal(score.Total, score.Right);
    }

    [Fact]
    public void A_glyph_between_two_characters_is_unknown_with_a_margin()
    {
        float[] Grid(float v) => Enumerable.Repeat(v, GlyphFeatureExtractor.GridWidth * GlyphFeatureExtractor.GridHeight).ToArray();
        GlyphTemplate[] templates = [new('a', Grid(0.40f), 0.6f, 0.7f, 0.3f, "x"), new('b', Grid(0.46f), 0.6f, 0.7f, 0.3f, "x")];
        var between = new GlyphFeatures(Grid(0.42f), 0.6f, 0.7f, 0.3f); // 0.02 from a, 0.04 from b
        Assert.Equal('a', new GlyphClassifier(templates).Classify(between).Char);
        Assert.Equal('?', new GlyphClassifier(templates, minMargin: 0.03).Classify(between).Char);
        Assert.Equal('a', new GlyphClassifier(templates, minMargin: 0.01).Classify(between).Char);
    }

    [Fact]
    public void A_bar_close_to_both_I_and_l_is_not_unknown()
    {
        float[] grid = Enumerable.Repeat(0.5f, GlyphFeatureExtractor.GridWidth * GlyphFeatureExtractor.GridHeight).ToArray();
        GlyphTemplate[] templates = [new('I', grid, 0.2f, 0.7f, 0.3f, "x"), new('l', grid, 0.2f, 0.7f, 0.3f, "x")];
        Assert.NotEqual('?', new GlyphClassifier(templates, minMargin: 0.05).Classify(new GlyphFeatures(grid, 0.2f, 0.7f, 0.3f)).Char);
    }

    [Theory]
    [InlineData("You received EXP (+26)", "You received EXP (+26)", 19, 0, 0)]
    [InlineData("You received EXP (+26)", "You rece?ved EXP (+28)", 17, 1, 1)]
    [InlineData("You have gained ??esos (+13)", "You have gained mesos (+13)", 22, 0, 0)] // '?' in the truth is skipped
    [InlineData("Maple Leaf", "MapleLeaf", 9, 0, 0)] // spaces don't count
    [InlineData("Maple Leaf", "Mple Leaf", 8, 1, 0)] // a character not read at all is unknown
    [InlineData("BIue", "Blue", 4, 0, 0)] // I and l are one bar
    public void Scores_a_line_by_its_characters(string truth, string read, int right, int unknown, int wrong)
    {
        var score = GlyphScore.Count(GlyphScore.Align(truth, read));
        Assert.Equal((right, unknown, wrong), (score.Right, score.Unknown, score.Wrong));
    }

    [Fact]
    public void Stretching_blurs_an_edge_and_keeps_flat_areas()
    {
        var bgra = new byte[1366 * 768 * 4];
        for (var y = 0; y < 768; y++)
        for (var x = 0; x < 1366; x++)
        {
            var v = (byte)(x < 683 ? 0 : 255);
            var i = (y * 1366 + x) * 4;
            (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (v, v, v, 255);
        }
        var stretched = GlyphScore.Stretched(new Frame(1366, 768, bgra));
        Assert.Equal((1366, 768), (stretched.Width, stretched.Height));
        Assert.Equal(0, stretched.Pixel(100, 300).R);
        Assert.Equal(255, stretched.Pixel(1200, 300).R);
        Assert.InRange(new[] { stretched.Pixel(682, 300).R, stretched.Pixel(683, 300).R }.Count(v => v is > 10 and < 245), 1, 2);
    }
}
