using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;

/// <summary>
/// Synthetic pickup-log lines, for templates of characters that no screenshot has shown yet. Classic draws the
/// log in Arial 12px without anti-aliasing (checked pixel for pixel against live screenshots: Y, o, u, h, a, v,
/// e, g, m, s, parentheses, + and digits are identical), white with a black shadow one pixel down and right,
/// fading into the scene. The lines are drawn that way over plain backgrounds the log is seen over (grass,
/// dirt, sky, clouds), at full strength and faded, and cut with the same <see cref="ShadowTextLines"/> as live
/// frames, so the templates have the same mask artefacts (lost '\' strokes, broken letters) as live reading.
/// Letters are 2 columns apart: the spacing of the game's lines differs by a column here and there, which
/// doesn't change the glyphs.
/// </summary>
internal static class PickupSynth
{
    public const string Characters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+&%!/:";

    private static readonly (string Name, byte R, byte G, byte B)[] Backgrounds =
    [
        ("dark", 40, 45, 30), ("grass", 70, 120, 40), ("dirt", 125, 100, 60), ("sky", 90, 170, 225),
        ("pale-sky", 165, 200, 232), ("cloud", 222, 226, 234),
    ];

    private static readonly double[] Fades = [1.0, 0.8, 0.6];

    private sealed record GlyphBitmap(int Width, int Top, int Height, bool[] Ink);

    /// <summary>Templates for every character in <see cref="Characters"/>, over every background and fade.</summary>
    public static List<GlyphTemplate> Templates(Action<string> log)
    {
        var glyphs = Characters.Append('(').Append(')').Distinct().ToDictionary(c => c, Render);
        // One character per line, in double parentheses: the parentheses give every line the height of a
        // live line (top of the capitals to the bottom of the parentheses), which the glyph features are
        // relative to, and the 4 glyphs a line needs. A character the mask breaks apart only loses its line.
        var chunks = Characters.Select(c => $"(({c}))").ToList();
        var result = new List<GlyphTemplate>();
        foreach (var bg in Backgrounds)
        foreach (var fade in Fades)
        {
            var frame = Draw(glyphs, chunks, bg, fade, out var phase);
            var found = ShadowTextLines.Find(frame, frame.Bounds, phase);
            var built = 0;
            var missed = new List<string>();
            foreach (var chunk in chunks)
            {
                // Each chunk is on its own grid row; find it by its row.
                var row = chunks.IndexOf(chunk);
                var line = found.FirstOrDefault(l => Math.Abs(l.Box.Y - (phase + row * ShadowTextLines.LinePitch)) <= 2);
                var templates = line is null ? null
                    : GlyphClassifier.BuildTemplates(line.Features, chunk, $"synth:{bg.Name}:{fade:0.0}");
                if (templates is null)
                {
                    missed.Add($"{chunk} ({line?.Glyphs.Count.ToString() ?? "no line"})");
                    continue;
                }
                templates.RemoveAll(t => t.Char is '(' or ')'); // live lines have plenty
                result.AddRange(templates);
                built += templates.Count;
            }
            log($"synth {bg.Name,-8} fade {fade:0.0}: +{built}" + (missed.Count > 0 ? $"  missed: {string.Join(", ", missed)}" : ""));
        }
        return result;
    }

    private static GlyphBitmap Render(char c)
    {
        const int size = 48, origin = 12;
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Black);
            g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
            using var font = new Font("Arial", 12, FontStyle.Regular, GraphicsUnit.Pixel);
            g.DrawString(c.ToString(), font, Brushes.White, origin, origin, StringFormat.GenericTypographic);
        }
        int left = size, right = -1, top = size, bottom = -1;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            if (bmp.GetPixel(x, y).R < 128) continue;
            left = Math.Min(left, x);
            right = Math.Max(right, x);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
        }
        if (right < 0) throw new InvalidOperationException($"'{c}' has no pixels in Arial");
        int w = right - left + 1, h = bottom - top + 1;
        var ink = new bool[w * h];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            ink[y * w + x] = bmp.GetPixel(left + x, top + y).R >= 128;
        return new GlyphBitmap(w, top - origin, h, ink);
    }

    /// <summary>The lines right-aligned 7 pixels from the right edge, one per grid row, like the live log.</summary>
    private static Frame Draw(Dictionary<char, GlyphBitmap> glyphs, List<string> lines,
        (string Name, byte R, byte G, byte B) bg, double fade, out int phase)
    {
        const int width = 400, gap = 2, rightMargin = 7;
        phase = 6;
        var height = phase + lines.Count * ShadowTextLines.LinePitch + 10;
        var text = new bool[width * height];
        var parenTop = glyphs['('].Top;
        for (var row = 0; row < lines.Count; row++)
        {
            var line = lines[row];
            var x = width - rightMargin - (line.Sum(c => glyphs[c].Width) + gap * (line.Length - 1));
            var top = phase + row * ShadowTextLines.LinePitch;
            foreach (var c in line)
            {
                var gb = glyphs[c];
                for (var y = 0; y < gb.Height; y++)
                for (var gx = 0; gx < gb.Width; gx++)
                    if (gb.Ink[y * gb.Width + gx]) text[(top + gb.Top - parenTop + y) * width + x + gx] = true;
                x += gb.Width + gap;
            }
        }

        return Compose(text, width, height, bg, fade);
    }

    /// <summary>
    /// A whole line as Windows lays out Arial 12px (letters 1 or 2 columns apart, like the game's), drawn
    /// right-aligned over a background, then found and read like a live frame. For checking the reader on
    /// words no screenshot has shown.
    /// </summary>
    public static IEnumerable<string> ReadBack(IEnumerable<string> lines, GlyphClassifier font)
    {
        foreach (var bg in Backgrounds)
        foreach (var fade in Fades)
        {
            var list = lines.ToList();
            const int width = 400, rightMargin = 7;
            var phase = 6;
            var height = phase + list.Count * ShadowTextLines.LinePitch + 10;
            var text = new bool[width * height];
            using var font12 = new Font("Arial", 12, FontStyle.Regular, GraphicsUnit.Pixel);
            for (var row = 0; row < list.Count; row++)
            {
                using var bmp = new Bitmap(width, 30, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Black);
                    g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
                    g.DrawString(list[row], font12, Brushes.White, 2, 5, StringFormat.GenericTypographic);
                }
                var ink = new List<(int X, int Y)>();
                for (var y = 0; y < 30; y++)
                for (var x = 0; x < width; x++)
                    if (bmp.GetPixel(x, y).R >= 128) ink.Add((x, y));
                // Align the line's right end with the log's, and the top of its parentheses with the grid row.
                int dx = width - rightMargin - 1 - ink.Max(p => p.X), dy = phase + row * ShadowTextLines.LinePitch - ParenTop(font12);
                foreach (var (x, y) in ink) text[(y + dy) * width + x + dx] = true;
            }
            var frame = Compose(text, width, height, bg, fade);
            foreach (var l in ShadowTextLines.Find(frame, frame.Bounds, phase))
                yield return $"{bg.Name,-8} {fade:0.0}  {l.Read(font)}";
        }
    }

    /// <summary>The row where '(' starts when drawn at y = 5 (as in <see cref="ReadBack"/>).</summary>
    private static int ParenTop(Font font)
    {
        using var bmp = new Bitmap(30, 30, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Black);
            g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
            g.DrawString("(", font, Brushes.White, 2, 5, StringFormat.GenericTypographic);
        }
        for (var y = 0; y < 30; y++)
        for (var x = 0; x < 30; x++)
            if (bmp.GetPixel(x, y).R >= 128) return y;
        return 0;
    }

    private static Frame Compose(bool[] text, int width, int height, (string Name, byte R, byte G, byte B) bg, double fade)
    {
        var bgra = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var (r, g, b) = ((double)bg.R, (double)bg.G, (double)bg.B);
            if (text[y * width + x]) (r, g, b) = Blend(255, bg, fade);
            else if (x > 0 && y > 0 && text[(y - 1) * width + x - 1]) (r, g, b) = Blend(0, bg, fade);
            var i = (y * width + x) * 4;
            bgra[i] = (byte)Math.Round(b);
            bgra[i + 1] = (byte)Math.Round(g);
            bgra[i + 2] = (byte)Math.Round(r);
            bgra[i + 3] = 255;
        }
        return new Frame(width, height, bgra);
    }

    private static (double R, double G, double B) Blend(double v, (string Name, byte R, byte G, byte B) bg, double a) =>
        (a * v + (1 - a) * bg.R, a * v + (1 - a) * bg.G, a * v + (1 - a) * bg.B);
}
