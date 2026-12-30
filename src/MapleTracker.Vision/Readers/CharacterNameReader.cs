using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// The character's name as the status bar shows it, as a picture: under the job, right of the level boxes ("LV. [3][8]  Fighter / Name").
/// It isn't read as text here: its picture is what the name tag under the character is found by (<see cref="NameTagFinder"/>), and
/// what tells one character from another. As private as the name itself: never in logs, exports or diagnostics.
/// </summary>
/// <param name="Area">Where it is, in the copy it was read from: the ink and one pixel round it.</param>
/// <param name="Luminance">The area's brightness, row by row.</param>
public sealed record StatusName(PixelRect Area, float[] Luminance)
{
    public int Width => Area.Width;
    public int Height => Area.Height;

    /// <summary>Without the picture, so that logging it gives nothing away.</summary>
    public override string ToString() => $"name {Width}x{Height}";

    private const string Version = "sn1";

    /// <summary>The picture as text, to store and compare with <see cref="Same"/>.</summary>
    public string Fingerprint
    {
        get
        {
            var bytes = Luminance.Select(v => (byte)Math.Clamp((int)Math.Round(v), 0, 255)).ToArray();
            return $"{Version}:{Width}x{Height}:{Convert.ToBase64String(bytes)}";
        }
    }

    /// <summary>A stored <see cref="Fingerprint"/> back; null when it isn't one.</summary>
    public static StatusName? FromFingerprint(string? fingerprint)
    {
        var parts = fingerprint?.Split(':') ?? [];
        if (parts.Length != 3 || parts[0] != Version) return null;
        var size = parts[1].Split('x');
        if (size.Length != 2 || !int.TryParse(size[0], out var w) || !int.TryParse(size[1], out var h) || w is < 4 or > 300 || h is < 4 or > 40)
            return null;
        var bytes = new byte[w * h];
        if (!Convert.TryFromBase64String(parts[2], bytes, out var n) || n != bytes.Length) return null;
        return new StatusName(new PixelRect(0, 0, w, h), bytes.Select(b => (float)b).ToArray());
    }

    /// <summary>
    /// Whether two fingerprints are the same name: the same size (a pixel either way) and the same picture. The status bar doesn't move,
    /// so one name gives the same pixels every time; another name differs in its width or its letters.
    /// </summary>
    public static bool Same(string a, string b)
    {
        if (a == b) return true;
        if (FromFingerprint(a) is not { } x || FromFingerprint(b) is not { } y) return false;
        if (Math.Abs(x.Width - y.Width) > 1 || Math.Abs(x.Height - y.Height) > 1) return false;
        var best = double.MinValue;
        for (var dy = -1; dy <= 1; dy++)
        for (var dx = -1; dx <= 1; dx++)
            best = Math.Max(best, Overlap(x, y, dx, dy));
        return best >= SameScore;
    }

    private const double SameScore = 0.95;

    /// <summary>Normalised correlation where the two overlap, <paramref name="b"/> moved by (dx, dy).</summary>
    private static double Overlap(StatusName a, StatusName b, int dx, int dy)
    {
        double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
        var n = 0;
        for (var y = 0; y < a.Height; y++)
        for (var x = 0; x < a.Width; x++)
        {
            int bx = x - dx, by = y - dy;
            if (bx < 0 || by < 0 || bx >= b.Width || by >= b.Height) continue;
            double va = a.Luminance[y * a.Width + x], vb = b.Luminance[by * b.Width + bx];
            sa += va;
            sb += vb;
            saa += va * va;
            sbb += vb * vb;
            sab += va * vb;
            n++;
        }
        if (n < a.Luminance.Length / 2) return double.MinValue;
        var cov = sab - sa * sb / n;
        var var = Math.Sqrt(Math.Max(0, saa - sa * sa / n) * Math.Max(0, sbb - sb * sb / n));
        return var < 1e-6 ? double.MinValue : cov / var;
    }
}

public static class CharacterNameReader
{
    /// <summary>Empty columns that end the name: wider than between two letters, and there are no spaces in names.</summary>
    private const int MaxGap = 6;

    /// <summary>
    /// The name in <paramref name="frame"/>, in the status bar laid out as <paramref name="layout"/> says (coordinates of the same copy).
    /// Null when the level boxes or two lines of text right of them (the job, then the name) aren't there.
    /// </summary>
    /// <param name="why">Told why there is none (for the calibrate tool; says nothing about the name).</param>
    public static StatusName? Read(Frame frame, StatusBarLayout layout, Action<string>? why = null)
    {
        if (StatusLines.Find(frame, layout, why) is not { } lines) return null;
        var (lineTop, lineBottom) = lines.Name;
        if (StatusLines.Ink(frame, lines.Text, lineTop, lineBottom, MaxGap) is not { } ink || ink.Last - ink.First < 8)
        {
            why?.Invoke("no ink on the second line");
            return null;
        }
        var (first, last) = ink;
        var rect = PixelRect.FromEdges(first - 1, lineTop - 1, last + 2, lineBottom + 1).ClampTo(frame.Width, frame.Height);
        return new StatusName(rect, StatusLines.Luminance(frame, rect));
    }

    internal static float[] Luminance(Frame f, PixelRect r) => StatusLines.Luminance(f, r);
}

/// <summary>
/// The two lines of text right of the level boxes in the status bar: the job on top ("Fighter"), the character's name under it. Found by
/// their pixels: the name's picture (<see cref="CharacterNameReader"/>) and the job's text (<see cref="JobReader"/>) are cut from them.
/// </summary>
/// <param name="Text">The area right of the boxes, up to the box's light edge.</param>
/// <param name="Job">The job's rows (top inclusive, bottom exclusive).</param>
/// <param name="Name">The name's rows.</param>
public sealed record StatusLines(PixelRect Text, (int Top, int Bottom) Job, (int Top, int Bottom) Name)
{
    /// <summary>Text is light on the status bar's dark grey: a pixel this bright is ink.</summary>
    private const int InkLevel = 140;

    /// <summary>A line of text is this many rows high (capitals 9, with tails 11; blurred one more each side).</summary>
    private const int MinLine = 6, MaxLine = 16;

    /// <summary>The columns from the box's left that the lines are found in.</summary>
    private const int LineColumns = 40;

    /// <summary>The lines in <paramref name="frame"/>; null (and why) when the level boxes or two lines right of them aren't there.</summary>
    public static StatusLines? Find(Frame frame, StatusBarLayout layout, Action<string>? why = null)
    {
        StatusLines? None(string reason)
        {
            why?.Invoke(reason);
            return null;
        }
        if (layout.Level is not { } area) return None("no level area");
        area = area.ClampTo(frame.Width, frame.Height);
        var boxes = LevelReader.FindBoxes(frame, area);
        if (boxes.Count == 0) return None($"no level boxes in {area}");
        var left = boxes[^1].X + LevelReader.BoxWidth + 4;
        var text = PixelRect.FromEdges(left, area.Y, area.Right, area.Bottom).ClampTo(frame.Width, frame.Height);
        // The box ends at a light line (and the bar has light edges above and below): rows and columns that are mostly light aren't text.
        // The line is light in one stretch; two letters' stems one above the other ("F" over "H") are two.
        for (var x = text.X; x < text.Right; x++)
            if (Column(frame, x, text.Y, text.Bottom) >= text.Height * 0.6)
            {
                text = PixelRect.FromEdges(text.X, text.Y, x, text.Bottom);
                break;
            }
        if (text.Width < 20) return None($"no room right of the boxes: {text}");

        // The lines: rows with ink, apart by at least two empty rows (an i's dot is one row above its stem). Both start at the box's left,
        // and a name has 4 letters or more, so its first columns tell; further right the box's edge has light bits.
        var lines = new List<(int Top, int Bottom)>();
        int? top = null;
        var empty = 0;
        var start = Math.Min(text.Right, text.X + LineColumns);
        for (var y = text.Y; y < text.Bottom; y++)
        {
            var count = 0;
            for (var x = text.X; x < start; x++)
                if (Bright(frame, x, y)) count++;
            var any = count > 0 && count < (start - text.X) * 0.6;
            if (any)
            {
                top ??= y;
                empty = 0;
            }
            else if (top is { } t && ++empty >= 2)
            {
                lines.Add((t, y - empty + 1));
                top = null;
            }
        }
        if (top is { } open) lines.Add((open, text.Bottom - empty));
        lines = lines.Where(l => l.Bottom - l.Top is >= MinLine - 2 and <= MaxLine).ToList();
        if (lines.Count < 2) return None($"{lines.Count} lines in {text}");
        return new StatusLines(text, lines[^2], lines[^1]);
    }

    /// <summary>The first and last column with ink on rows [top, bottom), from the left until <paramref name="maxGap"/> empty columns; null without ink.</summary>
    public static (int First, int Last)? Ink(Frame frame, PixelRect text, int top, int bottom, int maxGap)
    {
        int first = -1, last = -1, gap = 0;
        for (var x = text.X; x < text.Right; x++)
        {
            var any = false;
            for (var y = top; y < bottom && !any; y++) any = Bright(frame, x, y);
            if (any)
            {
                if (first < 0) first = x;
                last = x;
                gap = 0;
            }
            else if (first >= 0 && ++gap > maxGap) break;
        }
        return first < 0 ? null : (first, last);
    }

    /// <summary>The longest run of light pixels in column <paramref name="x"/>.</summary>
    private static int Column(Frame f, int x, int top, int bottom)
    {
        int n = 0, longest = 0;
        for (var y = top; y < bottom; y++)
            longest = Math.Max(longest, n = Bright(f, x, y) ? n + 1 : 0);
        return longest;
    }

    private static bool Bright(Frame f, int x, int y)
    {
        var (b, g, r) = f.Pixel(x, y);
        return 0.299 * r + 0.587 * g + 0.114 * b >= InkLevel;
    }

    internal static float[] Luminance(Frame f, PixelRect r)
    {
        var result = new float[r.Width * r.Height];
        for (var y = 0; y < r.Height; y++)
        for (var x = 0; x < r.Width; x++)
        {
            var i = ((r.Y + y) * f.Width + r.X + x) * 4;
            result[y * r.Width + x] = (float)(0.299 * f.Bgra[i + 2] + 0.587 * f.Bgra[i + 1] + 0.114 * f.Bgra[i]);
        }
        return result;
    }
}
