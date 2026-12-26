using System.IO.Compression;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// The status bar in the game's 1920×1080 mode, shrunk back to 1366×768 the way the tracker does: the HP, MP and EXP
/// fields of a live frame (x 454–868, y 735–750; no character name). The lime-green brackets blur to about the ink
/// cut-off, so a plain read gives "?P5.682?12.03%?" and "HP?871/974?".
/// </summary>
public class StretchedStatusBarTests
{
    [Fact]
    public void Reads_status_bar_whose_brackets_blurred()
    {
        var frame = Strip();
        var layout = new StatusBarLayout(Hp: new PixelRect(46, 0, 223, 15), Mp: null, Exp: new PixelRect(268, 0, 146, 15),
            RatioFallback: new PixelRect(0, 0, 269, 15));
        var r = new StatusBarReader(GlyphClassifier.LoadDefault()).Read(frame, layout);
        Assert.Equal(5682, r.Exp);
        Assert.Equal(12.03m, r.ExpPercent);
        Assert.Equal((871, 974), (r.Hp, r.HpMax));
        Assert.Equal((98, 443), (r.Mp, r.MpMax));
    }

    [Fact]
    public void A_lower_ink_cut_off_keeps_the_brackets_whole()
    {
        var reader = new StatusBarReader(GlyphClassifier.LoadDefault());
        Assert.EndsWith("5.682?12.03%?", reader.ReadText(Strip(), new PixelRect(268, 0, 146, 15)));
        Assert.EndsWith("5.682[12.03%]", reader.ReadText(Strip(), new PixelRect(268, 0, 146, 15), cutFraction: 0.30));
        Assert.EndsWith("[871/974]", reader.ReadText(Strip(), new PixelRect(46, 0, 223, 15), cutFraction: 0.30));
    }

    /// <summary>
    /// A level 57+ bar, made from the real strip by cutting its number out: the label, then the bracket. None was seen on a
    /// real screen yet.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Reads_a_bar_with_only_a_percentage(int gap)
    {
        var strip = Strip();
        var exp = new PixelRect(268, 0, 146, 15);
        // "?P5.682?12.03%?": the bracket is the glyph after the number.
        var glyphs = GlyphSegmenter.Segment(InkMask.LightText(strip, exp, maxSaturation: 255));
        var (label, bracket) = (glyphs[1], glyphs[7]);
        var removed = bracket.Left - label.Right - gap;
        var bgra = new byte[strip.Width * strip.Height * 4];
        for (var y = 0; y < strip.Height; y++)
        for (var x = 0; x < strip.Width; x++)
        {
            var from = x < exp.X + label.Right + gap ? x : Math.Min(strip.Width - 1, x + removed);
            Buffer.BlockCopy(strip.Bgra, (y * strip.Width + from) * 4, bgra, (y * strip.Width + x) * 4, 4);
        }
        var frame = new Frame(strip.Width, strip.Height, bgra);
        var layout = new StatusBarLayout(new PixelRect(46, 0, 223, 15), null, exp, new PixelRect(0, 0, 269, 15));
        var r = new StatusBarReader(GlyphClassifier.LoadDefault()).Read(frame, layout);
        Assert.True(r.HasExp, r.RawExp);
        Assert.False(r.HasExactExp);
        Assert.Null(r.Exp);
        Assert.Equal(12.03m, r.ExpPercent);
        Assert.Equal((871, 974), (r.Hp, r.HpMax));
    }

    /// <summary>The same drawn from the status bar's glyph templates: the label's E and X, which have none, as one blot.</summary>
    [Theory]
    [InlineData("EXP.[58.47%]", null, 58.47)]
    [InlineData("EXP.[60.92%]", null, 60.92)]
    [InlineData("EXP.23785[58.47%]", 23785, 58.47)]
    public void Reads_a_bar_drawn_with_the_glyph_font(string text, int? exp, double percent)
    {
        const int h = 50, textHeight = 18, top = 14;
        var bgra = new byte[400 * h * 4];
        for (var i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (40, 40, 40, 255);
        void Set(int x, int y)
        {
            var i = (y * 400 + x) * 4;
            bgra[i] = bgra[i + 1] = bgra[i + 2] = 235;
        }
        var templates = GlyphClassifier.LoadDefault().Templates;
        var left = 4;
        foreach (var c in text.Replace("EX", "#"))
        {
            if (c is '.' or '#')
            {
                var (w, height) = c == '.' ? (3, 3) : (22, textHeight);
                for (var y = 0; y < height; y++)
                for (var x = 0; x < w; x++)
                    Set(left + x, top + textHeight - 1 - y);
                left += w + 2;
                continue;
            }
            var t = templates.Last(t => t.Char == c);
            var gh = (int)Math.Round(t.RelHeight * textHeight);
            var gw = Math.Max(1, (int)Math.Round(t.Aspect * gh));
            for (var y = 0; y < gh; y++)
            for (var x = 0; x < gw; x++)
                if (t.Grid[y * GlyphFeatureExtractor.GridHeight / gh * GlyphFeatureExtractor.GridWidth + x * GlyphFeatureExtractor.GridWidth / gw] >= (c == '%' ? 0.35f : 0.5f))
                    Set(left + x, top + (int)Math.Round(t.RelTop * textHeight) + y);
            left += gw + 2;
        }
        var frame = new Frame(400, h, bgra);
        var reader = new StatusBarReader(GlyphClassifier.LoadDefault());
        var r = reader.Read(frame, new StatusBarLayout(null, null, frame.Bounds, new PixelRect(0, 0, 1, 1)));
        Assert.True(r.HasExp, r.RawExp);
        Assert.Equal((exp, (decimal)percent), ((int?)r.Exp, r.ExpPercent!.Value));
        Assert.Equal(exp is not null, r.HasExactExp);
    }

    private static Frame Strip()
    {
        const int width = 414, height = 15;
        using var gzip = new GZipStream(new MemoryStream(Convert.FromBase64String(StripRgb)), CompressionMode.Decompress);
        using var rgb = new MemoryStream();
        gzip.CopyTo(rgb);
        var src = rgb.ToArray();
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            bgra[i * 4] = src[i * 3 + 2];
            bgra[i * 4 + 1] = src[i * 3 + 1];
            bgra[i * 4 + 2] = src[i * 3];
            bgra[i * 4 + 3] = 255;
        }
        return new Frame(width, height, bgra);
    }

    // RGB, gzipped.
    private const string StripRgb =
        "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";
}
