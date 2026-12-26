using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// Draws party panels with invented names, laid out as Maple.GD and Maple Classic Exp Overlay describe the game's (see
/// <c>PartyNameReader.Look</c>). No picture of a real one is in the repo, so what isn't known is drawn in more than one <see cref="Style"/>.
/// </summary>
public static class PartyPanelPainter
{
    /// <param name="Panel">How much of the panel's light grey covers the map: 0 none, 1 all.</param>
    /// <param name="Lit">Grey level of the names of members on your map.</param>
    /// <param name="Away">The same for members elsewhere.</param>
    /// <param name="Shadow">A black shadow one pixel down and right of the letters, as in the pickup log.</param>
    public sealed record Style(double Panel, byte Lit, byte Away, bool Shadow);

    /// <summary>As the two other projects describe it: black on a see-through light grey, #404040 when away.</summary>
    public static readonly Style BlackOnGrey = new(0.6, 0, 0x40, false);

    /// <summary>As our notes of 2026-12-02 describe it (white, and grey when away), if there were no panel behind it at all.</summary>
    public static readonly Style WhiteOnMap = new(0, 255, 160, true);

    public enum Icon { None, Member, Leader }

    public sealed record Member(string Name, bool Lit = true, Icon Icon = Icon.Member, double Hp = 0.8);

    public const int RowStep = 17;

    /// <summary>The panel over <paramref name="picture"/>, its top left at (x, y).</summary>
    public static void Draw(Frame picture, int x, int y, Style style, params Member[] members)
    {
        var face = PickupTypeface.Embedded()!;
        var width = Math.Max(150, members.Max(m => (int)Math.Ceiling(m.Name.Sum(c => face[c].Advance))) + 100);
        for (var yy = 0; yy < members.Length * RowStep + 5; yy++)
        for (var xx = 0; xx < width; xx++)
            Blend(picture, x + xx, y + yy, 225, 225, 225, style.Panel);
        for (var i = 0; i < members.Length; i++)
        {
            var m = members[i];
            var top = y + i * RowStep + 5;
            DrawIcon(picture, x, top, m);
            var level = m.Lit ? style.Lit : style.Away;
            var ink = face.Ink(m.Name).Select(p => (X: x + 22 + p.X, Y: top + 2 + p.Y)).ToList();
            if (style.Shadow) foreach (var p in ink) Blend(picture, p.X + 1, p.Y + 1, 0, 0, 0, 1);
            foreach (var p in ink) Blend(picture, p.X, p.Y, level, level, level, 1);
            DrawBar(picture, x + width - 75, top, m.Lit ? m.Hp : 0);
        }
    }

    private static void DrawIcon(Frame f, int x, int top, Member m)
    {
        if (m.Icon == Icon.None) return;
        var (left, r) = m.Icon == Icon.Leader ? (4, 7) : (8, 5);
        for (var yy = 0; yy < 2 * r; yy++)
        for (var xx = 0; xx < 2 * r; xx++)
        {
            var d = Math.Sqrt(Math.Pow(xx - r + 0.5, 2) + Math.Pow(yy - r + 0.5, 2));
            if (d > r) continue;
            var (red, green, blue) = d > r - 1.2 ? (70, 40, 10) : (xx + yy) % 5 == 0 ? (255, 255, 255) : (250, 160, 40);
            if (!m.Lit) red = green = blue = (red + green + blue) / 3;
            Blend(f, x + left + xx, top + 5 - r + yy, red, green, blue, 1);
        }
    }

    /// <summary>A bar: a 67 × 11 black frame without its corners, a white line inside it, red up to the HP and dark grey after it.</summary>
    private static void DrawBar(Frame f, int x, int y, double hp)
    {
        for (var yy = 0; yy < 11; yy++)
        for (var xx = 0; xx < 67; xx++)
        {
            bool edgeX = xx is 0 or 66, edgeY = yy is 0 or 10;
            if (edgeX && edgeY) continue;
            bool innerX = xx is 1 or 65, innerY = yy is 1 or 9;
            var (r, g, b) = edgeX || edgeY || innerX && innerY ? (0, 0, 0)
                : innerX || innerY ? (255, 255, 255)
                : xx - 2 < 63 * hp ? (221, 0, 0) : (75, 63, 66);
            Blend(f, x + xx, y + yy, r, g, b, 1);
        }
    }

    public static void Blend(Frame f, int x, int y, int r, int g, int b, double part)
    {
        if (x < 0 || y < 0 || x >= f.Width || y >= f.Height) return;
        var i = (y * f.Width + x) * 4;
        f.Bgra[i] = (byte)Math.Round(f.Bgra[i] * (1 - part) + b * part);
        f.Bgra[i + 1] = (byte)Math.Round(f.Bgra[i + 1] * (1 - part) + g * part);
        f.Bgra[i + 2] = (byte)Math.Round(f.Bgra[i + 2] * (1 - part) + r * part);
    }

    /// <summary>
    /// Made-up scenery: soft shapes of a few sizes in the colours of a kind of map, with speckles and hard edges as leaves, bricks and
    /// clouds have. Another seed is another place.
    /// </summary>
    public static Frame Scenery(int width, int height, int seed)
    {
        var rng = new Random(seed);
        (int R, int G, int B)[][] maps =
        [
            [(20, 20, 30), (60, 50, 70), (110, 95, 90)],         // cave
            [(60, 110, 40), (120, 170, 60), (200, 220, 120)],    // leaves
            [(70, 140, 220), (150, 200, 240), (255, 255, 255)],  // sky with clouds
            [(90, 70, 50), (150, 120, 85), (215, 195, 160)],     // rock
            [(60, 60, 60), (128, 128, 128), (200, 200, 200)],    // stone
        ];
        var colours = maps[seed % maps.Length];
        double[][] waves = Enumerable.Range(0, 7).Select(i =>
        {
            double angle = rng.NextDouble() * Math.PI, length = 6 * Math.Pow(1.7, i);
            return new[] { Math.Cos(angle) * 6.28 / length, Math.Sin(angle) * 6.28 / length, rng.NextDouble() * 6.28, Math.Sqrt(length) };
        }).ToArray();
        var total = waves.Sum(w => w[3]) * 0.6;
        var data = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var v = Math.Clamp(0.5 + waves.Sum(w => w[3] * Math.Sin(x * w[0] + y * w[1] + w[2])) / total + (rng.NextDouble() - 0.5) * 0.15, 0, 1);
            if (seed % 2 == 1) v = Math.Round(v * 4) / 4; // flat patches with hard edges
            var (from, to, part) = v < 0.5 ? (colours[0], colours[1], v * 2) : (colours[1], colours[2], v * 2 - 1);
            var i = (y * width + x) * 4;
            data[i] = (byte)(from.B + (to.B - from.B) * part);
            data[i + 1] = (byte)(from.G + (to.G - from.G) * part);
            data[i + 2] = (byte)(from.R + (to.R - from.R) * part);
            data[i + 3] = 255;
        }
        return new Frame(width, height, data);
    }

    public enum Window { Native, Solved, Averaged, AveragedBicubic }

    /// <summary>The area as the tracker gets it when the game draws <paramref name="picture"/> (1366 × 768) in this window.</summary>
    public static (Frame Copy, GameView View) Capture(Frame picture, PixelRect area, Window window, int width = 1920, int height = 1080)
    {
        if (window == Window.Native) return (picture.Crop(area), GameView.For(picture.Bounds));
        var view = GameView.For(new PixelRect(0, 0, width, height)) with { Solved = window == Window.Solved };
        return (view.Capture(area, part => Stretch(picture, part, width, height, bicubic: window == Window.AveragedBicubic))!, view);
    }

    /// <summary>
    /// A part of the window the game stretches <paramref name="f"/> to: bilinear, as measured (<see cref="Unstretch.Stretch"/>, which
    /// does whole windows), or bicubic, as <see cref="StretchModel"/> says.
    /// </summary>
    public static Frame Stretch(Frame f, PixelRect part, int width, int height, bool bicubic)
    {
        var cols = Enumerable.Range(part.X, part.Width).Select(x => Taps((x + 0.5) * f.Width / width - 0.5, f.Width)).ToArray();
        var rows = Enumerable.Range(part.Y, part.Height).Select(y => Taps((y + 0.5) * f.Height / height - 0.5, f.Height)).ToArray();
        var data = new byte[part.Width * part.Height * 4];
        for (var y = 0; y < part.Height; y++)
        for (var x = 0; x < part.Width; x++)
        {
            double b = 0, g = 0, r = 0;
            foreach (var (fy, wy) in rows[y])
            foreach (var (fx, wx) in cols[x])
            {
                var p = (fy * f.Width + fx) * 4;
                b += wy * wx * f.Bgra[p];
                g += wy * wx * f.Bgra[p + 1];
                r += wy * wx * f.Bgra[p + 2];
            }
            var o = (y * part.Width + x) * 4;
            data[o] = Level(b);
            data[o + 1] = Level(g);
            data[o + 2] = Level(r);
            data[o + 3] = 255;
        }
        return new Frame(part.Width, part.Height, data);

        static byte Level(double v) => (byte)Math.Clamp(v + 0.5, 0, 255);

        (int At, double Weight)[] Taps(double u, int size) => Enumerable.Range((int)Math.Floor(u) - 1, 4)
            .Select(n => (Math.Clamp(n, 0, size - 1), Weight(Math.Abs(u - n)))).Where(t => t.Item2 != 0).ToArray();

        double Weight(double d) => !bicubic ? Math.Max(0, 1 - d)
            : d < 1 ? 1.5 * d * d * d - 2.5 * d * d + 1 : d < 2 ? -0.5 * d * d * d + 2.5 * d * d - 4 * d + 2 : 0;
    }
}
