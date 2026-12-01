using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Tests;

/// <summary>Synthetic checks of the glyph pipeline that need no screenshots.</summary>
public class GlyphTests
{
    // 3×5 pixel digits drawn on a dark background, then scaled, to check scale independence.
    private static readonly Dictionary<char, string[]> Font = new()
    {
        ['1'] = [".#.", "##.", ".#.", ".#.", "###"],
        ['2'] = ["##.", "..#", ".#.", "#..", "###"],
        ['7'] = ["###", "..#", ".#.", ".#.", ".#."],
        ['0'] = ["###", "#.#", "#.#", "#.#", "###"],
    };

    private static Frame Render(string text, int scale)
    {
        int w = (text.Length * 4 + 2) * scale, h = 9 * scale;
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4) { data[i] = data[i + 1] = data[i + 2] = 40; data[i + 3] = 255; }
        for (var c = 0; c < text.Length; c++)
        {
            var rows = Font[text[c]];
            for (var y = 0; y < 5; y++)
            for (var x = 0; x < 3; x++)
            {
                if (rows[y][x] != '#') continue;
                for (var sy = 0; sy < scale; sy++)
                for (var sx = 0; sx < scale; sx++)
                {
                    var px = (1 + c * 4 + x) * scale + sx;
                    var py = (2 + y) * scale + sy;
                    var i = (py * w + px) * 4;
                    data[i] = data[i + 1] = data[i + 2] = 235;
                }
            }
        }
        return new Frame(w, h, data);
    }

    [Fact]
    public void Templates_learned_at_one_scale_read_another()
    {
        var small = Render("1270", 1);
        var glyphs = GlyphSegmenter.Segment(InkMask.LightText(small, small.Bounds, maxSaturation: 255));
        var templates = GlyphClassifier.BuildTemplates(glyphs, "1270", "synthetic")!;
        var classifier = new GlyphClassifier(templates);

        var big = Render("7021", 3);
        var read = classifier.Read(GlyphSegmenter.Segment(InkMask.LightText(big, big.Bounds, maxSaturation: 255)));
        Assert.Equal("7021", read);
    }

    [Fact]
    public void Unknown_shapes_are_not_guessed()
    {
        var classifier = new GlyphClassifier([]);
        var frame = Render("0", 2);
        Assert.Equal("?", classifier.Read(GlyphSegmenter.Segment(InkMask.LightText(frame, frame.Bounds, maxSaturation: 255))));
    }

    [Fact]
    public void Default_templates_are_embedded()
    {
        var digits = GlyphClassifier.LoadDefault().Templates.Select(t => t.Char).ToHashSet();
        foreach (var c in "0123456789[]/%") Assert.Contains(c, digits);
    }
}
