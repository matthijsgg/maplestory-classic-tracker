using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Readers;

/// <summary>A count read from a stretched slot: the digits, how well the best reading fits, and by how much it beats the next.</summary>
/// <param name="Text">The digits; empty when the slot shows no count.</param>
/// <param name="Error">The best reading's mean difference per pixel and channel (0–255), over the count's rows.</param>
/// <param name="Margin">How much worse the next best reading fits, in the same unit.</param>
public sealed record StretchedCount(string Text, double Error, double Margin)
{
    public int? Count => Text.Length > 0 && int.TryParse(Text, out var n) ? n : null;
}

/// <summary>
/// Reads a quick slot's count when the game stretches its picture (its 1920×1080 mode): the digits are blurred, so
/// they can't be matched pixel for pixel. Instead each possible count is drawn the way the game draws it (the digits
/// of <see cref="QuickSlotReader.Glyphs"/>: fill in their row colours, hand-drawn black outline, over an empty slot), blurred
/// the way stretching and shrinking blurs it (<see cref="StretchModel"/>), and compared with the copy. The count that
/// fits best wins, built up a digit at a time (keeping the few best at each step).
/// <para>The item's icon is drawn behind the digits when it is known (named from the game data's icons, with the place
/// it was found at); either way each pixel's difference is capped (<see cref="Cap"/>), so what isn't drawn costs every
/// reading about the same.</para>
/// </summary>
public static class StretchedCountReader
{
    /// <summary>A pixel differs at most this much per channel in the score, whatever is behind the digits.</summary>
    public const double Cap = 90;

    /// <summary>
    /// A reading counts only when it fits this well (mean difference per pixel and channel) and beats the next by this
    /// much. On the player's frames the right count fitted 6–10 with a margin of 0.4 or more.
    /// </summary>
    public const double MaxError = 16, MinMargin = 0.25;

    /// <summary>Counts have at most this many digits.</summary>
    public const int MaxDigits = 4;

    private const int Beam = 4;

    // The compared area, relative to the slot: the count's rows and a row of blur around them, the slot's width.
    private const int Left = -1, Right = 33, Top = QuickSlotReader.DigitTop - 2, Bottom = QuickSlotReader.DigitTop + QuickSlotReader.DigitRows + 2;

    /// <summary>
    /// The empty slot's lower part at 1366×768 (rows 16–31 of the slot, columns −2…33), behind the count: the
    /// interior, its shading, the border and the dark gap around the slot.
    /// </summary>
    private static readonly string[] EmptyRows =
    [
        "aabbcddddddddddddddddddddddddddebbaa",
        "aabbcddddddddddddddddddddddddddebbaa",
        "aabbfddddddddddddddddddddddddddebbaa",
        "aabbgddddddddddddddddddddddddddebbaa",
        "aabbhddddddddddddddddddddddddddebbaa",
        "aabbddddddddddddddddddddddddddiebbaa",
        "aabbjdddddddddddddddddddddddddekbbaa",
        "aabblddddddddddddddddddddddddmejbbaa",
        "aabbnodddddddddddddddddddddieepqbbaa",
        "aabbbnljdddddddddddddddireeekjqbbbaa",
        "aabbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbaa",
        "aasbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbsaa",
        "aatubbbbbbbbbbbbbbbbbbbbbbbbbbbbutaa",
        "aaatsbbbbbbbbbbbbbbbbbbbbbbbbbbstaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
    ];

    private const int EmptyTop = 16, EmptyLeft = -2;

    private static readonly (float B, float G, float R)[] EmptyPalette = Palette(
        "171717,798396,E2E3E5,F8F9FA,FFFFFF,E4E5E7,EAEBED,F2F3F4,FAFBFC,E9EBEE,FDFDFD,C5CAD2,FBFCFD,99A1AF,DFE1E6,FAFAFB,B4B9C4,FEFEFF,525863,303237,656D7D");

    private static readonly (float B, float G, float R) Gap = (0x17, 0x17, 0x17), Black = (0, 0, 0);

    /// <summary>
    /// Reads the count of the slot whose box starts at (<paramref name="slotX"/>, <paramref name="slotY"/>) in
    /// <paramref name="copy"/>, a shrunk copy whose top left is drawn pixel (<paramref name="originX"/>,
    /// <paramref name="originY"/>). The origin matters: how a pixel blurs depends on where it is on screen.
    /// </summary>
    /// <param name="icon">The slot's item icon (straight alpha), when known, and its top left in the slot's icon area
    /// (<see cref="SlotIconMatch.At"/>).</param>
    public static StretchedCount Read(Frame copy, int slotX, int slotY, int originX, int originY, StretchModel model,
        (Frame Image, (int X, int Y) At)? icon = null, IReadOnlyDictionary<char, string[]>? patterns = null)
    {
        patterns ??= QuickSlotReader.Glyphs;
        return Search(Scorer(copy, slotX, slotY, originX, originY, model, icon, patterns), patterns);
    }

    /// <summary>How well a reading fits the copy (mean capped difference per pixel and channel), for searching and for fitting digits.</summary>
    internal static Func<string, double> Scorer(Frame copy, int slotX, int slotY, int originX, int originY, StretchModel model,
        (Frame Image, (int X, int Y) At)? icon, IReadOnlyDictionary<char, string[]> patterns)
    {
        var absX = originX + slotX;
        var absY = originY + slotY;
        var area = new PixelRect(absX + Left, absY + Top, Right - Left, Bottom - Top);
        var observed = new float[area.Width * area.Height * 3];
        for (var j = 0; j < area.Height; j++)
        for (var i = 0; i < area.Width; i++)
        {
            var (x, y) = (slotX + Left + i, slotY + Top + j);
            var o = (j * area.Width + i) * 3;
            if (x < 0 || y < 0 || x >= copy.Width || y >= copy.Height)
            {
                (observed[o], observed[o + 1], observed[o + 2]) = (float.NaN, float.NaN, float.NaN);
                continue;
            }
            var (b, g, r) = copy.Pixel(x, y);
            (observed[o], observed[o + 1], observed[o + 2]) = (b, g, r);
        }

        return text =>
        {
            var layer = Layer(text, patterns);
            var predicted = model.Blur(area, (x, y) =>
            {
                var (rx, ry) = (x - absX, y - absY);
                return layer.TryGetValue((rx, ry), out var c) ? c : Behind(rx, ry, icon);
            });
            double sum = 0;
            var n = 0;
            for (var k = 0; k < predicted.Length; k++)
            {
                if (float.IsNaN(observed[k])) continue;
                sum += Math.Min(Cap, Math.Abs(predicted[k] - observed[k]));
                n++;
            }
            return n == 0 ? double.MaxValue : sum / n;
        };
    }

    private static StretchedCount Search(Func<string, double> Score, IReadOnlyDictionary<char, string[]> patterns)
    {
        // A digit at a time: keep the best few readings of each length; a reading may also end there.
        var finished = new List<(string Text, double Score)> { ("", Score("")) };
        var beam = new List<string> { "" };
        for (var length = 1; length <= MaxDigits && beam.Count > 0; length++)
        {
            var next = beam.SelectMany(prefix => patterns.Keys.Select(d => prefix + d))
                .Where(t => Width(t, patterns) <= Right)
                .Select(t => (Text: t, Score: Score(t)))
                .OrderBy(x => x.Score)
                .Take(Beam)
                .ToList();
            finished.AddRange(next);
            beam = next.Select(x => x.Text).ToList();
        }
        var ranked = finished.OrderBy(x => x.Score).ToList();
        var best = ranked[0];
        var second = ranked.Skip(1).FirstOrDefault(x => x.Text != best.Text);
        return new StretchedCount(best.Text, best.Score, (second.Text is null ? double.MaxValue : second.Score) - best.Score);
    }

    /// <summary>The count's pixels at 1366×768, relative to the slot: each digit's fill in its row colour, and its black outline.</summary>
    private static Dictionary<(int X, int Y), (float B, float G, float R)> Layer(string text, IReadOnlyDictionary<char, string[]> glyphs)
    {
        var layer = new Dictionary<(int, int), (float, float, float)>();
        var x0 = 1;
        foreach (var d in text)
        {
            var rows = glyphs[d];
            for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++)
            {
                var at = (x0 - 1 + c, QuickSlotReader.DigitTop - 1 + r);
                switch (rows[r][c])
                {
                    case '#':
                        var (cr, cg, cb) = QuickSlotReader.DigitFill[Math.Clamp(r - 1, 0, QuickSlotReader.DigitRows - 1)];
                        layer[at] = (cb, cg, cr);
                        break;
                    case 'o':
                        layer.TryAdd(at, Black); // a neighbour's fill stays fill
                        break;
                }
            }
            x0 += rows[0].Length; // its width + 2
        }
        return layer;
    }

    private static int Width(string text, IReadOnlyDictionary<char, string[]> glyphs) =>
        1 + text.Sum(d => glyphs[d][0].Length) - 1;

    /// <summary>What is behind the count at 1366×768: the icon (blended by its alpha) over the empty slot.</summary>
    private static (float B, float G, float R) Behind(int rx, int ry, (Frame Image, (int X, int Y) At)? icon)
    {
        var back = Background(rx, ry);
        if (icon is not { } ic) return back;
        var (x, y) = (rx - QuickSlotReader.IconLeft - ic.At.X, ry - QuickSlotReader.IconTop - ic.At.Y);
        if (x < 0 || y < 0 || x >= ic.Image.Width || y >= ic.Image.Height) return back;
        var i = (y * ic.Image.Width + x) * 4;
        var a = ic.Image.Bgra[i + 3] / 255f;
        return (ic.Image.Bgra[i] * a + back.B * (1 - a), ic.Image.Bgra[i + 1] * a + back.G * (1 - a), ic.Image.Bgra[i + 2] * a + back.R * (1 - a));
    }

    /// <summary>The empty slot at 1366×768 around the count, relative to the slot; the panel's dark gap outside the table.</summary>
    private static (float B, float G, float R) Background(int rx, int ry)
    {
        var row = ry - EmptyTop;
        var col = rx - EmptyLeft;
        if (row < 0) row = 0; // above the table: the interior goes on upwards (the icon isn't drawn)
        if (row >= EmptyRows.Length || col < 0 || col >= EmptyRows[row].Length) return Gap;
        return EmptyPalette[EmptyRows[row][col] - 'a'];
    }

    private static (float B, float G, float R)[] Palette(string hex) =>
        hex.Split(',').Select(h => ((float)Convert.ToInt32(h[4..6], 16), (float)Convert.ToInt32(h[2..4], 16), (float)Convert.ToInt32(h[..2], 16))).ToArray();
}

/// <summary>
/// Counts read from stretched slots, by what the slot's count rows looked like and which item was behind them: an
/// unchanged slot isn't read again (reading draws and compares a few hundred possible counts).
/// </summary>
public sealed class StretchedCountCache
{
    private const int MaxEntries = 256;
    private readonly Dictionary<(int Hash, string? Item), StretchedCount> _known = new();

    public StretchedCount Read(Frame copy, int slotX, int slotY, int originX, int originY, StretchModel model,
        (Frame Image, (int X, int Y) At)? icon, string? item)
    {
        var hash = new HashCode();
        hash.Add(originX + slotX);
        hash.Add(originY + slotY);
        for (var y = slotY + QuickSlotReader.DigitTop - 2; y < slotY + QuickSlotReader.DigitTop + QuickSlotReader.DigitRows + 2 && y < copy.Height; y++)
        for (var x = Math.Max(0, slotX - 1); x < slotX + 33 && x < copy.Width; x++)
        {
            var (b, g, r) = copy.Pixel(x, y);
            hash.Add(b | g << 8 | r << 16);
        }
        var key = (hash.ToHashCode(), item);
        if (_known.TryGetValue(key, out var known)) return known;
        if (_known.Count >= MaxEntries) _known.Clear();
        return _known[key] = StretchedCountReader.Read(copy, slotX, slotY, originX, originY, model, icon);
    }
}
