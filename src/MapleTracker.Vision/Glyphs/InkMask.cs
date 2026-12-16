using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Glyphs;

/// <summary>
/// A black-and-white view of a region: true where there is text "ink".
/// </summary>
public sealed class InkMask(int width, int height, bool[] ink)
{
    public int Width { get; } = width;
    public int Height { get; } = height;

    public bool this[int x, int y] => ink[y * Width + x];

    /// <summary>
    /// Light, unsaturated pixels (white or grey text) on a darker background. Coloured pixels
    /// (yellow labels, red/blue bars) are ignored. The brightness cut-off adapts to the region.
    /// </summary>
    public static InkMask LightText(Frame frame, PixelRect region, int maxSaturation = 80, int minContrast = 50,
        double cutFraction = 0.35)
    {
        var r = region.ClampTo(frame.Width, frame.Height);
        var lum = new int[r.Width * r.Height];
        var sat = new int[r.Width * r.Height];
        var histogram = new int[256];
        for (var y = 0; y < r.Height; y++)
        for (var x = 0; x < r.Width; x++)
        {
            var (b, g, rd) = frame.Pixel(r.X + x, r.Y + y);
            var l = (rd * 77 + g * 150 + b * 29) >> 8;
            var i = y * r.Width + x;
            lum[i] = l;
            sat[i] = Math.Max(rd, Math.Max(g, b)) - Math.Min(rd, Math.Min(g, b));
            histogram[l]++;
        }

        var background = Percentile(histogram, lum.Length, 0.5);
        var bright = Percentile(histogram, lum.Length, 0.98);
        var mask = new bool[lum.Length];
        if (bright - background >= minContrast)
        {
            var cut = background + (int)((bright - background) * cutFraction);
            for (var i = 0; i < mask.Length; i++)
                mask[i] = lum[i] >= cut && sat[i] <= maxSaturation;
        }
        return new InkMask(r.Width, r.Height, mask);
    }

    /// <summary>
    /// Text drawn with a dark drop shadow one pixel down and right, such as the pickup log: a pixel is ink
    /// when the pixel diagonally below-right of it (its shadow) is clearly darker, or when both the pixel to
    /// its right and the one below are. Light scenery (clouds, sky) has no such shadow and drops out, and
    /// fading text still counts because text and shadow fade together. Pixels whose diagonal neighbour is
    /// more text (in '\' strokes) are missed, the same way every time, so glyph shapes stay consistent.
    /// <para>
    /// Text pixels are also white, or white fading into the background: their luminance minus their
    /// saturation (max − min channel) stays high (faded text over blue sky ≈ 110, opaque text ≈ 240), while
    /// sky, grass, leaves and hay are far lower (≈ 40), so their sharp edges don't count as text.
    /// </para>
    /// <para>
    /// With <paramref name="yellow"/>: the yellow lines of a party instead ("Bonus EXP for PARTY (+2)", and the EXP of
    /// a party member's kill). Their ink has red = green and almost no blue, (162, 162, 20) on black at 1366×768, so
    /// a pixel's brightness is taken from min(red, green) and the whiteness test becomes a yellowness test. The yellow
    /// cave of the Ant Tunnel is orange (red well above green) or dull, and its edges have no dark shadow. Over white
    /// clouds yellow ink blends to pale yellow, which still counts.
    /// </para>
    /// <para>
    /// Old lines fade out before they scroll away. The brightness floor, the shadow contrast and the whiteness
    /// test are scaled per line by how faded its text is (<see cref="Fade"/>), so a faded line keeps its strokes
    /// (faded yellow on black is only 50–90 bright) without letting dim scenery into full-strength lines.
    /// </para>
    /// </summary>
    public static InkMask ShadowedText(Frame frame, PixelRect region, int minContrast = 40, int minLuminance = 90,
        int minWhiteness = 90, bool yellow = false)
    {
        var r = region.ClampTo(frame.Width, frame.Height);
        // Luminance of the region plus a 3-pixel border (for the background samples below).
        const int border = 3;
        int lw = r.Width + 2 * border, lh = r.Height + 2 * border;
        var lum = new int[lw * lh];
        var tint = new int[lw * lh]; // white mode: saturation (max − min channel); yellow mode: 1 when not yellow
        for (var y = 0; y < lh; y++)
        for (var x = 0; x < lw; x++)
        {
            int fx = Math.Clamp(r.X - border + x, 0, frame.Width - 1), fy = Math.Clamp(r.Y - border + y, 0, frame.Height - 1);
            var (b, g, rd) = frame.Pixel(fx, fy);
            var i = y * lw + x;
            if (yellow)
            {
                var low = Math.Min(rd, g);
                // Yellow is drawn at about 0.68 of white's brightness (139 where white text is 203): scaled up, the
                // shadow test keeps the same pixels as for white text, so the letters match the pickup font.
                lum[i] = Math.Min(255, low * 147 / 100);
                // Over white clouds (Perion) the edges of the strokes blend into pale yellow, (236, 236, 115): too
                // much blue for the test below, which then drops the strokes of X, Y, A, R and 7. Pale yellow is still
                // red = green, far more of both than of blue, and bright. Beige rock is red above green.
                var pale = low >= 180 && low - b >= 40 && Math.Abs(rd - g) <= 8;
                tint[i] = Math.Abs(rd - g) > Math.Max(10, Math.Max(rd, g) / 8) || b * 20 > low * 9 && !pale ? 1 : 0;
            }
            else
            {
                lum[i] = (rd * 77 + g * 150 + b * 29) >> 8;
                tint[i] = Math.Max(rd, Math.Max(g, b)) - Math.Min(rd, Math.Min(g, b));
            }
        }
        int Lum(int x, int y) => lum[(y + border) * lw + x + border];
        int Tint(int x, int y) => tint[(y + border) * lw + x + border];
        bool Shadowed(int x, int y, int l, int contrast) =>
            l - Lum(x + 1, y + 1) >= contrast || (l - Lum(x + 1, y) >= contrast && l - Lum(x, y + 1) >= contrast);

        var fade = Fade(r, yellow, Lum, Tint, Shadowed);
        var mask = new bool[r.Width * r.Height];
        for (var y = 0; y < r.Height; y++)
        {
            // A faded line (about to disappear, or a dim yellow line) has its text and its contrast scaled down
            // together: so are the thresholds, for its rows only. Rows of full-strength text are read as before.
            var f = fade[y];
            int floor = (int)(minLuminance * f), contrast = (int)(minContrast * f), whiteness = (int)(minWhiteness * f);
            for (var x = 0; x < r.Width; x++)
            {
                if (r.X + x + 1 >= frame.Width || r.Y + y + 1 >= frame.Height) continue;
                var l = Lum(x, y);
                if (l < floor) continue;
                // The text is white (fading into the background): grass, hay and leaves are far more colourful.
                if (yellow ? Tint(x, y) != 0 : l - Tint(x, y) < whiteness) continue;
                mask[y * r.Width + x] = Shadowed(x, y, l, contrast);
            }
        }
        return new InkMask(r.Width, r.Height, mask);
    }

    /// <summary>Full-strength text: the brightness 1 in 10 of a line's text pixels reach (white ≈ 203, yellow scaled to it).</summary>
    public static int FullTextLevel = 190;

    /// <summary>The faintest line read: thresholds are never scaled below this share.</summary>
    public static double MinFade = 0.5;

    /// <summary>
    /// Per row of the region, how faded the text around it is (1 = full strength): the brightness that 1 in 10 of the
    /// pixels standing out from their shadow reach, in the line-high band of rows around it, against
    /// <see cref="FullTextLevel"/>. Pixels too colourful for text don't count. Rows with too few such pixels, or
    /// with text (or scenery) bright enough, keep 1.
    /// </summary>
    private static double[] Fade(PixelRect r, bool yellow, Func<int, int, int> lum, Func<int, int, int> tint,
        Func<int, int, int, int, bool> shadowed)
    {
        const int half = 5, minPixels = 25;
        var rows = new int[r.Height][];
        for (var y = 0; y < r.Height; y++)
        {
            var hist = rows[y] = new int[256];
            for (var x = 0; x < r.Width - 1; x++)
            {
                var l = lum(x, y);
                if (l < 25 || (yellow ? tint(x, y) != 0 : tint(x, y) * 2 > l)) continue;
                if (shadowed(x, y, l, Math.Max(12, l / 3))) hist[l]++;
            }
        }
        var fade = new double[r.Height];
        var sum = new int[256];
        for (var y = 0; y < r.Height; y++)
        {
            Array.Clear(sum);
            for (var k = Math.Max(0, y - half); k <= Math.Min(r.Height - 1, y + half); k++)
                for (var v = 0; v < 256; v++) sum[v] += rows[k][v];
            var total = sum.Sum();
            fade[y] = total < minPixels ? 1 : Math.Clamp((double)Percentile(sum, total, 0.9) / FullTextLevel, MinFade, 1);
        }
        return fade;
    }

    private static int Percentile(int[] histogram, int total, double p)
    {
        var target = (int)(total * p);
        var seen = 0;
        for (var v = 0; v < histogram.Length; v++)
        {
            seen += histogram[v];
            if (seen > target) return v;
        }
        return 255;
    }
}
