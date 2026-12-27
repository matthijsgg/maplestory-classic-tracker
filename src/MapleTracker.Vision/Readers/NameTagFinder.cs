using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Readers;

/// <summary>Where the character's name tag is: the name's area as the status bar's picture of it covers it, in the copy searched.</summary>
/// <param name="Score">How well it fits the status bar's name (normalised correlation, 1 is the same picture).</param>
public sealed record NameTag(PixelRect Text, double Score)
{
    /// <summary>The middle of the name: the character stands above it.</summary>
    public int CentreX => Text.X + Text.Width / 2;
}

/// <summary>
/// Finds the character's name tag in the game's picture by the status bar's picture of the name (<see cref="StatusName"/>): the same
/// font, white on a see-through dark box. Measured on 115 diagnostics frames of the 1920×1080 mode (2026-12-27): the tag fits at
/// 0.84–0.99, anything else at most 0.62. Not taken: two places that fit (the name in a game window as well), or one with a light or
/// blue background (a window).
/// </summary>
public static class NameTagFinder
{
    public const double MinScore = 0.85;

    /// <summary>A second place this good makes it unsure which one is the tag.</summary>
    public const double RivalScore = 0.8;

    /// <summary>The template's brightest pixels must be at least this bright where it is laid: it skips most places at once.</summary>
    private const float MinInk = 110;

    /// <summary>
    /// And at least this much brighter than where its darkest pixels (the tag's box between the letters) are laid: white letters on a
    /// dark box are far more apart than that, even blurred; most scenery isn't.
    /// </summary>
    private const float MinContrast = 40;

    /// <summary>The name tag in <paramref name="area"/> of <paramref name="frame"/>, or null.</summary>
    /// <param name="why">Told why there is none (for the calibrate tool).</param>
    public static NameTag? Find(Frame frame, StatusName name, PixelRect area, Action<string>? why = null)
    {
        NameTag? None(string reason)
        {
            why?.Invoke(reason);
            return null;
        }
        var r = area.ClampTo(frame.Width, frame.Height);
        int tw = name.Width, th = name.Height;
        if (r.Width < tw || r.Height < th) return None("area too small");

        var t = name.Luminance;
        var mean = t.Average();
        var tz = t.Select(v => v - mean).ToArray();
        var norm = Math.Sqrt(tz.Sum(v => (double)v * v));
        if (norm < 1e-3) return null;
        // The brightest pixels, as offsets: the letters' strokes.
        var order = Enumerable.Range(0, t.Length).OrderByDescending(i => t[i]).ToList();
        var bright = order.Take(4).Select(i => (X: i % tw, Y: i / tw)).ToArray();
        var dark = order.TakeLast(4).Select(i => (X: i % tw, Y: i / tw)).ToArray();

        var lum = CharacterNameReader.Luminance(frame, r);
        int w = r.Width, h = r.Height;
        // Sums of brightness and its square over every template-sized place.
        var s1 = new double[(w + 1) * (h + 1)];
        var s2 = new double[(w + 1) * (h + 1)];
        for (var y = 0; y < h; y++)
        {
            double row1 = 0, row2 = 0;
            for (var x = 0; x < w; x++)
            {
                double v = lum[y * w + x];
                row1 += v;
                row2 += v * v;
                s1[(y + 1) * (w + 1) + x + 1] = s1[y * (w + 1) + x + 1] + row1;
                s2[(y + 1) * (w + 1) + x + 1] = s2[y * (w + 1) + x + 1] + row2;
            }
        }
        double Box(double[] s, int x, int y) =>
            s[(y + th) * (w + 1) + x + tw] - s[y * (w + 1) + x + tw] - s[(y + th) * (w + 1) + x] + s[y * (w + 1) + x];

        var found = new System.Collections.Concurrent.ConcurrentBag<(int X, int Y, double Score)>();
        var n = tw * th;
        // Rows in parallel: a whole scene is about a million places.
        Parallel.For(0, h - th + 1, y =>
        {
            for (var x = 0; x + tw <= w; x++)
            {
                var least = float.MaxValue;
                foreach (var (bx, by) in bright)
                    least = Math.Min(least, lum[(y + by) * w + x + bx]);
                if (least < MinInk) continue;
                var most = float.MinValue;
                foreach (var (dx, dy) in dark)
                    most = Math.Max(most, lum[(y + dy) * w + x + dx]);
                if (least - most < MinContrast) continue;
                double sum = Box(s1, x, y), sq = Box(s2, x, y);
                var variance = sq - sum * sum / n;
                if (variance < 1) continue;
                double dot = 0;
                for (var yy = 0; yy < th; yy++)
                {
                    var row = (y + yy) * w + x;
                    var trow = yy * tw;
                    for (var xx = 0; xx < tw; xx++) dot += lum[row + xx] * tz[trow + xx];
                }
                var score = dot / (norm * Math.Sqrt(variance));
                if (score >= RivalScore) found.Add((x, y, score));
            }
        });
        if (found.IsEmpty) return None("nothing fits");

        // One place: neighbours of the best count as it (a pixel off fits nearly as well).
        var best = found.OrderByDescending(f => f.Score).ThenBy(f => f.Y).ThenBy(f => f.X).First(); // the same one whatever the order found
        if (best.Score < MinScore) return None($"best fit {best.Score:0.000}");
        if (found.FirstOrDefault(f => (Math.Abs(f.X - best.X) > tw / 2 || Math.Abs(f.Y - best.Y) > th) && f.Score >= RivalScore) is { Score: > 0 } rival)
            return None($"{best.Score:0.000} at {r.X + best.X},{r.Y + best.Y} and {rival.Score:0.000} at {r.X + rival.X},{r.Y + rival.Y}");
        var text = new PixelRect(r.X + best.X, r.Y + best.Y, tw, th);
        return LooksLikeTag(frame, text, why) ? new NameTag(text, best.Score) : None($"{best.Score:0.000} at {text.X},{text.Y} isn't a tag");
    }

    /// <summary>
    /// The tag's box is dark and see-through: over a light window or a blue selection bar (a list with the name in it) it is no tag.
    /// Text beside the name is allowed: a pet's tag often overlaps it. Chat ("Name : hello") can fit too, but it doesn't move with the
    /// scenery, so it never gives a picture (<see cref="CharacterCutout"/> needs other scenery behind every copy).
    /// </summary>
    internal static bool LooksLikeTag(Frame f, PixelRect text, Action<string>? why = null)
    {
        double sr = 0, sg = 0, sb = 0;
        var n = 0;
        for (var x = text.X; x < text.Right; x++)
            foreach (var y in new[] { text.Y - 2, text.Y - 1, text.Bottom, text.Bottom + 1 })
            {
                if (x < 0 || y < 0 || x >= f.Width || y >= f.Height) continue;
                var (b, g, r) = f.Pixel(x, y);
                (sr, sg, sb) = (sr + r, sg + g, sb + b);
                n++;
            }
        if (n == 0) return false;
        double mr = sr / n, mg = sg / n, mb = sb / n;
        var light = 0.299 * mr + 0.587 * mg + 0.114 * mb > 150;
        var blue = mb > mr + 35 && mb > mg + 35;
        if (light || blue) why?.Invoke($"background {mr:0},{mg:0},{mb:0}");
        return !light && !blue;
    }
}
