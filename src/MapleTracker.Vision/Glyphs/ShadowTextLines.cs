using System.Text;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Glyphs;

/// <summary>One line of right-aligned, shadowed text (the pickup log), cut into glyphs.</summary>
/// <param name="Box">The line, in the coordinates of the frame it was found in.</param>
/// <param name="SpaceBefore">Per glyph: a word gap precedes it.</param>
public sealed partial record GlyphLine(PixelRect Box, IReadOnlyList<Glyph> Glyphs, IReadOnlyList<bool> SpaceBefore)
{
    /// <summary>Features relative to the whole line (ascender top to descender bottom), so they don't depend on the words.</summary>
    public IReadOnlyList<GlyphFeatures> Features =>
        GlyphFeatureExtractor.Extract(Glyphs, Math.Max(1, Glyphs.Max(g => g.Bottom) - Glyphs.Min(g => g.Top)), Glyphs.Min(g => g.Top));

    /// <param name="before">Only the glyphs that end before this column (an item's name, before the end read as a sentence).</param>
    public string Read(GlyphClassifier classifier, int before = int.MaxValue)
    {
        var features = Features;
        var sb = new StringBuilder();
        for (var i = 0; i < Glyphs.Count; i++)
        {
            if (Glyphs[i].Left + Glyphs[i].Width > before) break;
            if (SpaceBefore[i] && sb.Length > 0) sb.Append(' ');
            sb.Append(classifier.Classify(features[i]).Char);
        }
        // Narrow digits ("1") leave a word-sized gap inside a number: "(+1 0)" is "(+10)".
        return BarsToLetters(DigitGap().Replace(sb.ToString(), ""));
    }

    /// <summary>
    /// In this font (Arial) a capital I and a small l are the same bar. It is an I at the start of a word
    /// ("Iron") or among capitals ("EXIT"), and an l elsewhere ("Maple", "Blue", "All").
    /// </summary>
    public static string BarsToLetters(string text)
    {
        static bool Bar(char c) => c is 'I' or 'l';
        static bool Upper(char c) => char.IsUpper(c) && !Bar(c);
        static bool Lower(char c) => char.IsLower(c) || Bar(c);
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (!Bar(text[i])) continue;
            var prev = i > 0 ? text[i - 1] : ' ';
            var next = i + 1 < text.Length ? text[i + 1] : ' ';
            var wordStart = !char.IsLetterOrDigit(prev) && prev != '?';
            var capital = wordStart && char.IsLetter(next) && !Bar(next)
                          || Upper(prev) && !Lower(next)
                          || Upper(next) && !Lower(prev);
            chars[i] = capital ? 'I' : 'l';
        }
        return new string(chars);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=[\d+(,]) (?=[\d),])")]
    private static partial System.Text.RegularExpressions.Regex DigitGap();
}

/// <summary>
/// Finds the lines of the pickup log: small text with a drop shadow, right-aligned at the right edge of the
/// window and stacked upwards. Windows OCR misreads this pixel font ("Yau frag gafrrgd"), so the lines are cut
/// into glyphs here and read with templates (<see cref="GlyphClassifier.LoadPickupFont"/>).
/// </summary>
public static class ShadowTextLines
{
    /// <summary>Lines end this close to the area's right edge (the log is right-aligned to the window).</summary>
    private const int RightMargin = 45;
    private const int MaxGlyphHeight = 16, MaxGlyphWidth = 14;

    /// <summary>The log's lines are this far apart, so their tops lie on a grid (every <see cref="LinePitch"/> rows).</summary>
    public const int LinePitch = 14;

    /// <summary>A line from the top of its capitals to the bottom of its parentheses.</summary>
    public const int LineHeight = 11;

    /// <summary>In Classic (1366×768) the bottom line of the log starts this far above the window's bottom edge.</summary>
    public const int BottomLineOffset = 162;

    /// <summary>The grid row of the log's bottom line in a window of this height, before any line has been seen.</summary>
    public static int DefaultGridPhase(int frameHeight) => Mod(frameHeight - BottomLineOffset, LinePitch);

    public static int Mod(int a, int m) => ((a % m) + m) % m;

    /// <param name="area">Where to look; its right edge must be the window's right edge.</param>
    /// <param name="gridPhase">
    /// Where the lines lie, if known: their tops are the rows y (in <paramref name="frame"/>) with
    /// y ≡ gridPhase (mod <see cref="LinePitch"/>). Then each row of the grid is read on its own, which keeps
    /// lines apart over busy scenery (grass, hay) that otherwise joins them into one tall band.
    /// </param>
    /// <param name="yellow">Read the yellow lines (party bonus, a party member's kill) instead of the white ones.</param>
    public static IReadOnlyList<GlyphLine> Find(Frame frame, PixelRect area, int? gridPhase = null, bool yellow = false)
    {
        area = area.ClampTo(frame.Width, frame.Height);
        if (area.IsEmpty) return [];
        var mask = InkMask.ShadowedText(frame, area, yellow: yellow);
        var parts = GlyphSegmenter.Components(mask)
            .Where(g => g.Height <= MaxGlyphHeight && g.Width <= MaxGlyphWidth).ToList();

        // Rows of text: where glyph-sized ink touches the right end of the area, where every line ends.
        var rows = new int[mask.Height];
        foreach (var p in parts.Where(p => p.Right >= mask.Width - RightMargin && p.Height >= 2))
            for (var y = p.Top; y < p.Bottom; y++) rows[y]++;

        var lines = new List<GlyphLine>();
        var gridTops = new List<int>();
        if (gridPhase is { } phase)
            for (var top = Mod(phase - area.Y, LinePitch); top + LineHeight <= mask.Height; top += LinePitch)
            {
                gridTops.Add(top);
                if (ReadBand(mask, parts, top, top + LineHeight) is { } line) lines.Add(line);
            }

        // Lines off the grid (or all lines, without one): bands of rows with ink.
        foreach (var (top, bottom) in Bands(rows))
        {
            if (bottom - top is < 6 or > MaxGlyphHeight + 2) continue;
            if (gridTops.Any(t => Math.Abs(t - top) <= 3)) continue;
            if (ReadBand(mask, parts, top, bottom) is { } line) lines.Add(line);
        }
        return lines.OrderBy(l => l.Box.Y)
            .Select(l => l with { Box = l.Box with { X = l.Box.X + area.X, Y = l.Box.Y + area.Y } }).ToList();
    }

    /// <summary>Runs of non-empty rows; a single empty row inside a line (between a dot and a letter) is bridged.</summary>
    private static IEnumerable<(int Top, int Bottom)> Bands(int[] rows)
    {
        var start = -1;
        for (var y = 0; y <= rows.Length; y++)
        {
            var on = y < rows.Length && (rows[y] > 0 || (y + 1 < rows.Length && y > 0 && rows[y - 1] > 0 && rows[y + 1] > 0));
            if (on && start < 0) start = y;
            else if (!on && start >= 0)
            {
                yield return (start, y);
                start = -1;
            }
        }
    }

    private static GlyphLine? ReadBand(InkMask mask, List<Glyph> parts, int top, int bottom)
    {
        var height = bottom - top;
        var inBand = parts
            .Where(p => p.Top >= top - 2 && p.Bottom <= bottom + 2 && p.Top + p.Height / 2.0 >= top && p.Top + p.Height / 2.0 <= bottom)
            .OrderBy(p => p.Left).ToList();
        if (inBand.Count == 0) return null;

        // Pieces that overlap horizontally belong to one character (a letter broken where its shadow is hidden).
        var boxes = new List<(int L, int T, int R, int B)>();
        foreach (var p in inBand)
        {
            if (boxes.Count > 0 && p.Left < boxes[^1].R)
            {
                var b = boxes[^1];
                boxes[^1] = (b.L, Math.Min(b.T, p.Top), Math.Max(b.R, p.Right), Math.Max(b.B, p.Bottom));
            }
            else boxes.Add((p.Left, p.Top, p.Right, p.Bottom));
        }

        // Letters never touch and are mostly 2 columns apart; the mask breaks some letters into pieces that
        // touch (Y, u, v, M), or with a 1-column gap: a 1-pixel wide stem after the rest (n, h, a, u, M, the
        // stem of 1), a fleck before it (the flag of 1, the arm of +, the left end of T's bar), or the short
        // arm of a 4 beside its stem. Merge those. A lone l or i stands 2 columns from its neighbours and stays apart.
        // (An m broken into "rn" can't be told from "rn".)
        for (var i = boxes.Count - 1; i > 0; i--)
        {
            var (a, b) = (boxes[i - 1], boxes[i]);
            var gap = b.L - a.R;
            int aw = a.R - a.L, ah = a.B - a.T, bw = b.R - b.L, bh = b.B - b.T;
            var stemAfter = gap == 1 && bw == 1 && bh >= 5 && !IsDottedStem(mask, b);
            var fleckBefore = gap == 1 && aw == 1 && ah <= 2;
            // The left end of T's crossbar, cut off where its shadow falls on the stem.
            var barBefore = gap == 1 && aw <= 3 && ah == 1 && a.T == b.T && bh >= 5;
            var armBeforeStem = gap == 1 && aw <= 3 && bw <= 2 && bh >= 5 && 2 * ah <= bh + 1
                                && a.T >= b.T && a.B <= b.B;
            // Over bright sky the mask loses the "\" stroke of X and x, leaving two halves of equal size.
            // (Not for two r's: those are 3 wide but lower case, while an X is a capital.)
            var halves = gap == 1 && aw == bw && Math.Abs(a.T - b.T) <= 1 && Math.Abs(a.B - b.B) <= 1 &&
                         (aw == 3 && Math.Min(ah, bh) >= 8 || aw == 2 && Math.Min(ah, bh) >= 5 && Math.Max(ah, bh) <= 8);
            // (An m broken into "rn" can't be told from a real "rn" by its pieces: in some frames the n of
            // "earned" has the same two-pixel top as the right half of an m.)
            if (gap > 0 && !stemAfter && !fleckBefore && !barBefore && !armBeforeStem && !halves) continue;
            boxes[i - 1] = (a.L, Math.Min(a.T, b.T), b.R, Math.Max(a.B, b.B));
            boxes.RemoveAt(i);
        }

        // The line is the run that ends at the right edge; a wide gap ends it (scenery further left).
        if (boxes[^1].R < mask.Width - RightMargin) return null;
        var maxGap = Math.Max(6, (int)(height * 0.7));
        var first = boxes.Count - 1;
        while (first > 0 && boxes[first].L - boxes[first - 1].R <= maxGap) first--;
        var run = boxes.Skip(first).ToList();
        if (run.Count < 4) return null;

        var glyphs = run.Select(b => Cut(mask, b)).ToList();
        var spaces = run.Select((b, i) => i > 0 && b.L - run[i - 1].R >= 3).ToList();
        var box = PixelRect.FromEdges(run[0].L, run.Min(b => b.T), run[^1].R, run.Max(b => b.B));
        return new GlyphLine(box, glyphs, spaces);
    }

    /// <summary>
    /// How strongly the line whose top is at <paramref name="top"/> stands out from its drop shadow: the median, over its
    /// ink, of a pixel's brightness minus that of its shadow (one pixel down and right). Text and shadow fade together,
    /// so this is the line's opacity times a constant whatever is behind it, while brightness alone isn't (white text
    /// over white clouds stays bright as it fades). At 1366×768 a new line starts at about 145 and loses about
    /// <see cref="PickupLogTracker.DefaultFadePerSecond"/> a second until it is gone, some 5 seconds later (measured on two
    /// recordings, 2026-12-23, over rock and over clouds alike); other screens start stronger and fade faster
    /// (<see cref="LineFade"/>). Null when the line has too little ink to tell.
    /// </summary>
    public static int? Strength(Frame crop, int top, bool yellow)
    {
        var band = new PixelRect(0, top - 1, crop.Width, LineHeight + 2).ClampTo(crop.Width, crop.Height);
        if (band.IsEmpty) return null;
        var mask = InkMask.ShadowedText(crop, band, yellow: yellow);
        var diffs = new List<int>();
        for (var y = 0; y < mask.Height; y++)
        for (var x = 0; x < mask.Width; x++)
        {
            int fx = band.X + x, fy = band.Y + y;
            if (!mask[x, y] || fx + 1 >= crop.Width || fy + 1 >= crop.Height) continue;
            diffs.Add(Lum(crop, fx, fy, yellow) - Lum(crop, fx + 1, fy + 1, yellow));
        }
        if (diffs.Count < MinStrengthInk) return null;
        diffs.Sort();
        return diffs[diffs.Count / 2];

        static int Lum(Frame f, int x, int y, bool yellow)
        {
            var (b, g, r) = f.Pixel(x, y);
            return yellow ? Math.Min(255, Math.Min(r, g) * 147 / 100) : (r * 77 + g * 150 + b * 29) >> 8;
        }
    }

    /// <summary>A line with less ink than this (a few letters, or scenery) has no <see cref="Strength"/>.</summary>
    private const int MinStrengthInk = 30;

    /// <summary>An i (a dot, a gap, a stem): a letter of its own, even 1 column from the one before ("ti", "Li").</summary>
    private static bool IsDottedStem(InkMask mask, (int L, int T, int R, int B) b) =>
        b.B - b.T >= 6 && mask[b.L, b.T] && !mask[b.L, b.T + 1] && mask[b.L, b.T + 2];

    private static Glyph Cut(InkMask mask, (int L, int T, int R, int B) b)
    {
        int w = b.R - b.L, h = b.B - b.T;
        var pixels = new bool[w * h];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            pixels[y * w + x] = mask[b.L + x, b.T + y];
        return new Glyph(b.L, b.T, w, h, pixels);
    }
}
