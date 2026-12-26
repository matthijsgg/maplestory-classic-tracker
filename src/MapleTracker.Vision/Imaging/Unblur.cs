namespace MapleTracker.Vision.Imaging;

/// <summary>
/// Gets the pixels the game drew back from the tracker's copy of a stretched window: the inverse of what
/// <see cref="StretchModel"/> describes (the game stretches its picture to the window, <see cref="ImageOps.Shrink"/> averages it
/// back to the drawn size). For 1.2–2.5× that is one set of linear equations per axis and well behaved (an error
/// of 1 level in the copy becomes less than 2 per axis), so sharp text comes back sharp.
/// <para>
/// Only for a small area, with <see cref="Margin"/> pixels of real picture around the part that is used: the
/// equations need the neighbours. The filter must be the right one; with the other one an error of up to 15% of the contrast is left.
/// </para>
/// </summary>
public sealed class Unblur
{
    /// <summary>What the game (or Windows) stretches its picture with. Which one isn't settled (docs/tasks/02-undo-the-stretch.md).</summary>
    public enum Filter { Bilinear, Bicubic }

    /// <summary>How far the pixels next to an area change the result inside it: beyond this by less than 1%.</summary>
    public const int Margin = 6;

    private const int MaxCached = 64;
    private readonly double _sx, _sy;
    private readonly Filter _filter;
    private readonly Dictionary<(bool Vertical, int From, int Count), double[]> _inverses = new();

    /// <param name="scaleX">Window width ÷ drawn width (1920 / 1366).</param>
    /// <param name="scaleY">Window height ÷ drawn height (1080 / 768).</param>
    public Unblur(double scaleX, double scaleY, Filter filter) => (_sx, _sy, _filter) = (scaleX, scaleY, filter);

    /// <summary>
    /// The drawn pixels behind <paramref name="copy"/>, whose top left pixel is drawn pixel (<paramref name="x"/>, <paramref name="y"/>).
    /// The outer <see cref="Margin"/> pixels aren't reliable.
    /// </summary>
    public Frame Restore(Frame copy, int x, int y)
    {
        int w = copy.Width, h = copy.Height;
        double[] across = Inverse(vertical: false, x, w), down = Inverse(vertical: true, y, h);
        var mid = new double[w * h * 3];
        for (var j = 0; j < h; j++)
        for (var i = 0; i < w; i++)
        {
            double b = 0, g = 0, r = 0;
            for (int k = Math.Max(0, i - Reach), end = Math.Min(w, i + Reach + 1); k < end; k++)
            {
                var weight = across[i * w + k];
                var p = (j * w + k) * 4;
                b += weight * copy.Bgra[p];
                g += weight * copy.Bgra[p + 1];
                r += weight * copy.Bgra[p + 2];
            }
            var m = (j * w + i) * 3;
            (mid[m], mid[m + 1], mid[m + 2]) = (b, g, r);
        }
        var data = new byte[w * h * 4];
        for (var j = 0; j < h; j++)
        for (var i = 0; i < w; i++)
        {
            double b = 0, g = 0, r = 0;
            for (int k = Math.Max(0, j - Reach), end = Math.Min(h, j + Reach + 1); k < end; k++)
            {
                var weight = down[j * h + k];
                var m = (k * w + i) * 3;
                b += weight * mid[m];
                g += weight * mid[m + 1];
                r += weight * mid[m + 2];
            }
            var o = (j * w + i) * 4;
            data[o] = Level(b);
            data[o + 1] = Level(g);
            data[o + 2] = Level(r);
            data[o + 3] = 255;
        }
        return new Frame(w, h, data);

        static byte Level(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
    }

    /// <summary>Entries of the inverse further than this from its diagonal are too small to matter.</summary>
    private const int Reach = 12;

    private double[] Inverse(bool vertical, int from, int count)
    {
        lock (_inverses)
        {
            if (_inverses.TryGetValue((vertical, from, count), out var known)) return known;
            if (_inverses.Count >= MaxCached) _inverses.Clear();
            var scale = vertical ? _sy : _sx;
            var a = new double[count * count];
            for (var i = 0; i < count; i++) AddRow(a, count, i, from, scale);
            return _inverses[(vertical, from, count)] = Invert(a, count);
        }
    }

    /// <summary>
    /// Copy pixel <paramref name="i"/> as a mix of drawn pixels: the window pixels it covers, each sampled from the drawn picture.
    /// Drawn pixels outside the area count as the nearest one inside.
    /// </summary>
    private void AddRow(double[] a, int count, int i, int from, double scale)
    {
        double start = (from + i) * scale, end = start + scale;
        for (var x = (int)Math.Floor(start); x < Math.Ceiling(end); x++)
        {
            var cover = Math.Min(end, x + 1) - Math.Max(start, x);
            if (cover <= 0) continue;
            var u = (x + 0.5) / scale - 0.5;
            for (var n = (int)Math.Floor(u) - 1; n <= (int)Math.Floor(u) + 2; n++)
                a[i * count + Math.Clamp(n - from, 0, count - 1)] += cover / scale * Weight(Math.Abs(u - n));
        }
    }

    private double Weight(double d)
    {
        if (_filter == Filter.Bilinear) return Math.Max(0, 1 - d);
        const double a = -0.5; // Catmull-Rom, as in StretchModel
        return d < 1 ? (a + 2) * d * d * d - (a + 3) * d * d + 1 : d < 2 ? a * d * d * d - 5 * a * d * d + 8 * a * d - 4 * a : 0;
    }

    /// <summary>Gauss-Jordan with row swaps, on the few columns around the diagonal that aren't zero.</summary>
    private static double[] Invert(double[] a, int n)
    {
        var inv = new double[n * n];
        for (var i = 0; i < n; i++) inv[i * n + i] = 1;
        for (var c = 0; c < n; c++)
        {
            var best = c;
            for (var r = c + 1; r < Math.Min(n, c + 4); r++)
                if (Math.Abs(a[r * n + c]) > Math.Abs(a[best * n + c])) best = r;
            if (best != c)
                for (var k = 0; k < n; k++)
                {
                    (a[c * n + k], a[best * n + k]) = (a[best * n + k], a[c * n + k]);
                    (inv[c * n + k], inv[best * n + k]) = (inv[best * n + k], inv[c * n + k]);
                }
            var pivot = a[c * n + c];
            for (var k = 0; k < n; k++)
            {
                a[c * n + k] /= pivot;
                inv[c * n + k] /= pivot;
            }
            for (var r = 0; r < n; r++)
            {
                var f = a[r * n + c];
                if (r == c || f == 0) continue;
                for (var k = 0; k < n; k++)
                {
                    a[r * n + k] -= f * a[c * n + k];
                    inv[r * n + k] -= f * inv[c * n + k];
                }
            }
        }
        return inv;
    }
}
