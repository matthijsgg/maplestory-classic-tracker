namespace MapleTracker.Vision.Imaging;

/// <summary>
/// How a pixel the game draws ends up in the tracker's copy when the game stretches its picture to fill a larger
/// window (its 1920×1080 mode stretches 1366×768) and the tracker shrinks that back (<see cref="ImageOps.Shrink"/>).
/// <para>
/// The game stretches with a bicubic filter (Catmull-Rom, a = −0.5): fitted on empty quick slots, whose pixels are known
/// from 1366×768 frames, it leaves a mean error of 1.25 (of 255) against 1.83 for bilinear and 4.31 with no blur.
/// Each drawn pixel of the copy is then a fixed mix of the drawn pixels around it, by its place on screen: this model
/// gives that mix, so a reader can draw what it expects (digits, an icon) and blur it the same way before comparing.
/// </para>
/// </summary>
public sealed class StretchModel
{
    private readonly double _sx, _sy;
    private readonly Dictionary<int, (int From, double[] Weights)> _x = new(), _y = new();

    /// <param name="scaleX">Window width ÷ drawn width (1920 / 1366).</param>
    /// <param name="scaleY">Window height ÷ drawn height (1080 / 768).</param>
    public StretchModel(double scaleX, double scaleY)
    {
        _sx = scaleX;
        _sy = scaleY;
    }

    /// <summary>The model for a window of this size, or null when the game draws at the window's own size.</summary>
    public static StretchModel? For(int windowWidth, int windowHeight, int drawnWidth, int drawnHeight) =>
        windowWidth == drawnWidth && windowHeight == drawnHeight
            ? null
            : new StretchModel((double)windowWidth / drawnWidth, (double)windowHeight / drawnHeight);

    /// <summary>
    /// The copy's pixels over <paramref name="area"/> (drawn coordinates), from the drawn picture
    /// <paramref name="drawn"/>(x, y) → (B, G, R), which is asked for around the area (two pixels beyond each edge).
    /// </summary>
    public float[] Blur(PixelRect area, Func<int, int, (float B, float G, float R)> drawn)
    {
        var result = new float[area.Width * area.Height * 3];
        var rows = new (int From, double[] Weights)[area.Height];
        for (var j = 0; j < area.Height; j++) rows[j] = Weights(_y, area.Y + j, _sy);
        // Horizontal pass over every source row the vertical weights need.
        var top = rows.Min(r => r.From);
        var bottom = rows.Max(r => r.From + r.Weights.Length);
        var mid = new float[(bottom - top) * area.Width * 3];
        for (var y = top; y < bottom; y++)
        for (var i = 0; i < area.Width; i++)
        {
            var (from, w) = Weights(_x, area.X + i, _sx);
            float b = 0, g = 0, r = 0;
            for (var k = 0; k < w.Length; k++)
            {
                var p = drawn(from + k, y);
                b += (float)w[k] * p.B;
                g += (float)w[k] * p.G;
                r += (float)w[k] * p.R;
            }
            var m = ((y - top) * area.Width + i) * 3;
            (mid[m], mid[m + 1], mid[m + 2]) = (b, g, r);
        }
        for (var j = 0; j < area.Height; j++)
        for (var i = 0; i < area.Width; i++)
        {
            var (from, w) = rows[j];
            float b = 0, g = 0, r = 0;
            for (var k = 0; k < w.Length; k++)
            {
                var m = ((from + k - top) * area.Width + i) * 3;
                b += (float)w[k] * mid[m];
                g += (float)w[k] * mid[m + 1];
                r += (float)w[k] * mid[m + 2];
            }
            var o = (j * area.Width + i) * 3;
            (result[o], result[o + 1], result[o + 2]) = (b, g, r);
        }
        return result;
    }

    /// <summary>
    /// The drawn pixels that make up copy pixel <paramref name="i"/> along one axis, and how much of each: the window
    /// pixels it covers (by the part covered), each sampled from the drawn picture with the bicubic filter.
    /// </summary>
    private static (int From, double[] Weights) Weights(Dictionary<int, (int, double[])> cache, int i, double s)
    {
        lock (cache)
            if (cache.TryGetValue(i, out var known)) return known;
        var from = (int)Math.Floor(i - 2.0);
        var w = new double[6];
        double start = i * s, end = start + s, total = 0;
        for (var x = (int)Math.Floor(start); x < Math.Ceiling(end); x++)
        {
            var cover = Math.Min(end, x + 1) - Math.Max(start, x);
            if (cover <= 0) continue;
            var u = (x + 0.5) / s - 0.5;
            for (var n = (int)Math.Floor(u) - 1; n <= (int)Math.Floor(u) + 2; n++)
            {
                var k = CatmullRom(u - n);
                if (n - from is < 0 or >= 6 || k == 0) continue;
                w[n - from] += cover * k;
                total += cover * k;
            }
        }
        for (var k = 0; k < w.Length; k++) w[k] /= total;
        lock (cache) cache[i] = (from, w);
        return (from, w);
    }

    private static double CatmullRom(double d)
    {
        const double a = -0.5;
        var x = Math.Abs(d);
        return x < 1 ? (a + 2) * x * x * x - (a + 3) * x * x + 1
            : x < 2 ? a * x * x * x - 5 * a * x * x + 8 * a * x - 4 * a
            : 0;
    }
}
