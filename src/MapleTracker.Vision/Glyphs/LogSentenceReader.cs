using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Glyphs;

/// <summary>
/// Reads a row of the pickup log as one of its fixed sentences ("You have gained mesos (+52)", "You received EXP (+20)",
/// "Bonus EXP for PARTY (+4)", the end of an item line "x1 earned. (Etc)", "You can't get anymore items.") as a whole,
/// rather than letter by letter. Each sentence is drawn the way the game draws it (<see cref="PickupTypeface"/>, right-aligned
/// 7 columns from the window's edge, a black shadow one pixel down and right), blurred the way stretching blurs it
/// (<see cref="StretchModel"/>), and fitted to the row: copy ≈ a·text + b·shadow + c, so fading (a, b) and the level of
/// what is behind the log (c) don't matter. The share of the row's variation the fit explains is the score.
/// <para>
/// Numbers are right-aligned too and every digit is 7 columns wide, so for each count of digits the sentence's place is
/// fixed: the digits are then picked one cell at a time, with the fit of the rest of the sentence.
/// </para>
/// </summary>
public sealed class LogSentenceReader(PickupTypeface face, StretchModel? stretch)
{
    /// <summary>The log's lines end this many columns before the window's right edge (their last ink column is one more in).</summary>
    public const int RightMargin = 7;

    public const int MaxDigits = 5;

    /// <summary>Sentences, '#' for the number.</summary>
    public static readonly string[] Sentences =
    [
        "You have gained mesos (+#)", "You received EXP (+#)", "Bonus EXP for PARTY (+#)", "You can't get anymore items.",
    ];

    /// <summary>The end of an item line, after its name; the inventory tab in parentheses.</summary>
    public static readonly string[] ItemEnds =
        ["x# earned. (Etc)", "x# earned. (Use)", "x# earned. (Setup)", "x# earned. (Eqp)", "x# earned. (Equip)", "x# earned. (Cash)"];

    /// <param name="Text">The sentence with its number; for an item line only its end ("x1 earned. (Etc)").</param>
    /// <param name="Fit">The share of the row's variation (0–1) the drawn sentence explains.</param>
    /// <param name="Margin">How much better it fits than the best other sentence or number.</param>
    /// <param name="Yellow">Drawn yellow (a party's line) rather than white.</param>
    /// <param name="Left">The first column of its ink, in the crop.</param>
    /// <param name="Top">The top of its grid row ('(' top), in the crop.</param>
    /// <param name="Right">One past its last ink column, in the crop.</param>
    public sealed record Reading(string Text, double Fit, double Margin, bool Yellow, int Left, int Top, int Right)
    {
        public bool IsItemEnd => Text.StartsWith('x');

        /// <summary>How clearly the least clear digit beat the next best digit for its cell (in 1 − fit of the cell).</summary>
        public double DigitMargin { get; init; } = double.MaxValue;
    }

    private sealed record Patch(int X, int Y, int W, int H, float[] Text, float[] Shadow);

    private readonly Dictionary<(char C, int X, int Y), Patch> _patches = new();

    /// <summary>
    /// The sentence that fits the log row whose top ('(' top) is <paramref name="top"/> in <paramref name="crop"/>, a copy whose
    /// top left is drawn pixel (<paramref name="originX"/>, <paramref name="originY"/>) and whose right edge is the window's.
    /// (The lines lie exactly on the log's grid and end exactly <see cref="RightMargin"/> from the edge: on the player's frames
    /// 293 of 295 rows read best there, the others as well.)
    /// </summary>
    public Reading? Read(Frame crop, int originX, int originY, int top)
    {
        var right = crop.Width - RightMargin;
        var band = new Band(crop, top - 2, top + _bottom + 3);
        if (band.Top < 0 || band.Bottom > crop.Height) return null;
        var candidates = new List<Reading>();
        foreach (var sentence in Sentences)
        for (var digits = sentence.Contains('#') ? 1 : 0; digits <= (sentence.Contains('#') ? MaxDigits : 0); digits++)
            if (Fit(band, originX, originY, sentence, digits, right, top) is { } r) candidates.Add(r);

        // An item line: its tab first (its end is fixed), then the quantity.
        var tab = ItemEnds.Select(e => (End: e, Fit: Fit(band, originX, originY, e[(e.IndexOf(' ') + 1)..], 0, right, top, openLeft: true)))
            .Where(e => e.Fit is not null).OrderByDescending(e => e.Fit!.Fit).Select(e => e.End).FirstOrDefault();
        if (tab is not null)
            for (var digits = 1; digits <= MaxDigits; digits++)
                if (Fit(band, originX, originY, tab, digits, right, top) is { } r) candidates.Add(r);

        if (candidates.Count == 0) return null;
        var best = candidates.MaxBy(c => c.Fit)!;
        var second = candidates.Where(c => c.Text != best.Text).Select(c => c.Fit).DefaultIfEmpty(0).Max();
        return best with { Margin = best.Fit - second };
    }

    /// <summary>
    /// How well each of <paramref name="names"/> fits as the name before an item line's <paramref name="end"/> ("x1 earned. (Etc)",
    /// as <see cref="Read"/> found it) in the row at <paramref name="top"/>: the whole line drawn, best first. All are compared
    /// over one box, from a little before the longest line, so a name that is only the end of the real one fits worse (the
    /// real one's first letters stand unexplained) as much as one that is too long. Names too wide for the copy are left out.
    /// </summary>
    public IReadOnlyList<(string Name, double Fit)> FitNames(Frame crop, int originX, int originY, int top, string end,
        IEnumerable<string> names, int? inkLeft = null, bool startSeen = true)
    {
        var right = crop.Width - RightMargin;
        var band = new Band(crop, top - 2, top + _bottom + 3);
        if (band.Top < 0 || band.Bottom > crop.Height) return [];
        // Each name as the log shows it (long ones cut short), and where its line would start: near where ink was seen
        // starting, when that is known (scenery can stick to a line's start), or anywhere before it when the line's first
        // letters weren't seen.
        bool Near(int left) => inkLeft is not { } seen ||
                               left <= seen + NameLeftSlack && (!startSeen || left >= seen - NameLeftSlack);
        var lines = names.Select(n => (Name: n, Shown: face.ShownName(n))).Where(n => n.Shown.All(face.Has))
            .Select(n => (n.Name, Text: n.Shown + " " + end, Left: right - InkWidth(n.Shown + " " + end)))
            .Where(l => l.Left - 4 >= 0 && Near(l.Left)).ToList();
        if (lines.Count == 0) return [];
        var boxLeft = lines.Min(l => l.Left) - 4;
        return lines.Select(l => (l.Name, Fit: Fit(band, originX, originY, l.Text, 0, right, top, boxLeft: boxLeft)?.Fit ?? 0))
            .OrderByDescending(l => l.Fit).ToList();
    }

    /// <summary>How far (in columns) a name's drawn start may lie from where the letters saw the line's ink start.</summary>
    public static int NameLeftSlack = 12;

    private int InkWidth(string text)
    {
        var inked = face.Place(text).Where(p => p.Glyph.Rows.Length > 0).ToList();
        return inked.Max(p => p.Pen + p.Glyph.Left + p.Glyph.Rows[0].Length) - inked.Min(p => p.Pen + p.Glyph.Left);
    }

    /// <summary>The lowest row of ink below a row's top, over all characters.</summary>
    private readonly int _bottom = face.Glyphs.Where(g => g.Rows.Length > 0).Max(g => g.Top + g.Rows.Length);

    /// <summary>The rows of the crop a log row is compared over, as min(red, green) and blue.</summary>
    private sealed class Band
    {
        public readonly int Top, Bottom, Width;
        public readonly float[] Light, Blue;

        public Band(Frame crop, int top, int bottom)
        {
            (Top, Bottom, Width) = (top, bottom, crop.Width);
            if (top < 0 || bottom > crop.Height) (Light, Blue) = ([], []);
            else
            {
                Light = new float[Width * (bottom - top)];
                Blue = new float[Light.Length];
                for (var y = top; y < bottom; y++)
                for (var x = 0; x < Width; x++)
                {
                    var (b, g, r) = crop.Pixel(x, y);
                    Light[(y - top) * Width + x] = Math.Min(r, g);
                    Blue[(y - top) * Width + x] = b;
                }
            }
        }
    }

    /// <summary>
    /// One sentence with this many digits, its last ink column at <paramref name="right"/> − 1: the digits that fit best.
    /// With <paramref name="openLeft"/> the text is the end of a line (an item's, after its name): no empty columns before it.
    /// </summary>
    private Reading? Fit(Band band, int originX, int originY, string sentence, int digits, int right, int top, bool openLeft = false,
        int? boxLeft = null)
    {
        var text = sentence.Replace("#", new string('0', digits));
        var placed = face.Place(text);
        var inked = placed.Where(p => p.Glyph.Rows.Length > 0).ToList();
        var shift = right - 1 - inked.Max(p => p.Pen + p.Glyph.Left + p.Glyph.Rows[0].Length - 1);
        var left = inked.Min(p => p.Pen + p.Glyph.Left) + shift;
        // A few empty columns before the text, so a longer line fits worse; an item's name comes right before its end.
        var box = PixelRect.FromEdges(boxLeft ?? left - (openLeft || sentence.StartsWith('x') ? 1 : 4), band.Top, right + 2, band.Bottom);
        if (box.X < 0 || box.Right > band.Width) return null;

        var cells = new List<int>(); // indexes in placed of the digits
        var hash = sentence.IndexOf('#');
        for (var i = 0; i < text.Length; i++)
            if (hash >= 0 && i >= hash && i < hash + digits) cells.Add(i);

        var w = box.Width;
        var observed = new float[w * box.Height];
        var blue = new float[w * box.Height];
        for (var y = 0; y < box.Height; y++)
        {
            Array.Copy(band.Light, y * band.Width + box.X, observed, y * w, w);
            Array.Copy(band.Blue, y * band.Width + box.X, blue, y * w, w);
        }

        // The fixed part of the sentence, fitted without the digits' columns.
        var t = new float[observed.Length];
        var s = new float[observed.Length];
        for (var i = 0; i < placed.Count; i++)
            if (!cells.Contains(i) && placed[i].Glyph.Rows.Length > 0)
                Add(t, s, box, PatchAt(placed[i].Glyph, originX, originY, placed[i].Pen + shift, top));
        var exclude = new bool[observed.Length];
        foreach (var i in cells)
        {
            var x0 = placed[i].Pen + shift - box.X;
            for (var y = 0; y < box.Height; y++)
            for (var x = Math.Max(0, x0 - 1); x < Math.Min(w, x0 + 9); x++)
                exclude[y * w + x] = true;
        }
        var fixedFit = Solve(observed, t, s, exclude);
        if (fixedFit is not { } f || f.A <= 0) return null;

        // Each digit: the one that fits its cell best, fitted on the cell alone (what is behind the number may differ
        // from what is behind the words).
        var chars = text.ToCharArray();
        var digitMargin = double.MaxValue;
        foreach (var i in cells)
        {
            var x0 = placed[i].Pen + shift;
            var bestDigit = i == cells[0] ? '1' : '0';
            var bestError = double.MaxValue;
            var secondError = double.MaxValue;
            int cx0 = Math.Max(box.X, x0 - 1), cx1 = Math.Min(box.Right, x0 + 9), cw = cx1 - cx0;
            var co = new float[cw * box.Height];
            var ct = new float[co.Length];
            var cs = new float[co.Length];
            // Amounts have no leading zero.
            for (var d = i == cells[0] ? '1' : '0'; d <= '9'; d++)
            {
                var p = PatchAt(face[d], originX, originY, x0, top);
                for (var y = 0; y < box.Height; y++)
                for (var x = cx0; x < cx1; x++)
                {
                    var k = (y * w) + x - box.X;
                    var (pt, ps) = Sample(p, x, box.Y + y);
                    var m = y * cw + x - cx0;
                    (co[m], ct[m], cs[m]) = (observed[k], t[k] + pt, s[k] + ps);
                }
                // A digit drawn brighter where the cell is darker fits worse than any that fits the right way round.
                var error = Solve(co, ct, cs, null) is not { } cf ? 3 : cf.A > 0 ? 1 - cf.R2 : 1 + cf.R2;
                if (error < bestError) (secondError, bestError, bestDigit) = (bestError, error, d);
                else if (error < secondError) secondError = error;
            }
            chars[i] = bestDigit;
            digitMargin = Math.Min(digitMargin, secondError - bestError);
            Add(t, s, box, PatchAt(face[bestDigit], originX, originY, x0, top));
        }

        var all = Solve(observed, t, s, null);
        if (all is not { } fit || fit.A <= 0) return null;
        var colour = Solve(blue, t, s, null);
        var yellow = colour is not { } cb || cb.A < 0.5 * fit.A;
        return new Reading(new string(chars), fit.R2, 0, yellow, left, top, right) { DigitMargin = digitMargin };
    }

    /// <summary>
    /// For checking by eye: <paramref name="text"/> drawn with its last ink column at <paramref name="right"/> − 1, fitted to the
    /// row: the compared box (crop coordinates), what the copy shows there (min of red and green) and what the fit predicts.
    /// </summary>
    public (PixelRect Box, float[] Observed, float[] Predicted, double Fit)? Explain(Frame crop, int originX, int originY, int top,
        int right, string text)
    {
        var placed = face.Place(text).Where(p => p.Glyph.Rows.Length > 0).ToList();
        var shift = right - 1 - placed.Max(p => p.Pen + p.Glyph.Left + p.Glyph.Rows[0].Length - 1);
        var left = placed.Min(p => p.Pen + p.Glyph.Left) + shift;
        var box = PixelRect.FromEdges(Math.Max(0, left - 4), Math.Max(0, top - 2), Math.Min(crop.Width, right + 2),
            Math.Min(crop.Height, top + placed.Max(p => p.Glyph.Top + p.Glyph.Rows.Length) + 3));
        var observed = new float[box.Width * box.Height];
        for (var y = 0; y < box.Height; y++)
        for (var x = 0; x < box.Width; x++)
        {
            var (_, g, r) = crop.Pixel(box.X + x, box.Y + y);
            observed[y * box.Width + x] = Math.Min(r, g);
        }
        var t = new float[observed.Length];
        var s = new float[observed.Length];
        foreach (var (glyph, pen) in placed) Add(t, s, box, PatchAt(glyph, originX, originY, pen + shift, top));
        if (Solve(observed, t, s, null) is not { } f) return null;
        var predicted = observed.Select((_, k) => (float)(f.C + f.A * t[k] + f.B * s[k])).ToArray();
        return (box, observed, predicted, f.R2);
    }

    private static (float Text, float Shadow) Sample(Patch p, int x, int y)
    {
        var (i, j) = (x - p.X, y - p.Y);
        if (i < 0 || j < 0 || i >= p.W || j >= p.H) return (0, 0);
        return (p.Text[j * p.W + i], p.Shadow[j * p.W + i]);
    }

    private static void Add(float[] t, float[] s, PixelRect box, Patch p)
    {
        for (var j = 0; j < p.H; j++)
        for (var i = 0; i < p.W; i++)
        {
            var (x, y) = (p.X + i - box.X, p.Y + j - box.Y);
            if (x < 0 || y < 0 || x >= box.Width || y >= box.Height) continue;
            t[y * box.Width + x] += p.Text[j * p.W + i];
            s[y * box.Width + x] += p.Shadow[j * p.W + i];
        }
    }

    /// <summary>
    /// A glyph drawn with its ink starting at pen column <paramref name="pen"/> and its row's top at <paramref name="top"/> (crop
    /// coordinates), as the copy shows it: text 1 and shadow 1 layers, blurred. Kept by place on screen (the blur depends on it).
    /// </summary>
    private Patch PatchAt(PickupTypeface.Glyph g, int originX, int originY, int pen, int top)
    {
        var (ax, ay) = (originX + pen + g.Left, originY + top + g.Top);
        var key = (g.Char, ax, ay);
        lock (_patches)
            if (_patches.TryGetValue(key, out var known))
                return known with { X = known.X - originX, Y = known.Y - originY };

        int gw = g.Rows[0].Length, gh = g.Rows.Length;
        bool Ink(int x, int y) => x >= 0 && y >= 0 && x < gw && y < gh && g.Rows[y][x] == '#';
        var pad = stretch is null ? 1 : 3;
        var area = new PixelRect(ax - pad, ay - pad, gw + 2 * pad, gh + 2 * pad);
        float[] text, shadow;
        if (stretch is null)
        {
            text = new float[area.Width * area.Height];
            shadow = new float[text.Length];
            for (var y = 0; y < area.Height; y++)
            for (var x = 0; x < area.Width; x++)
            {
                var (gx, gy) = (area.X + x - ax, area.Y + y - ay);
                if (Ink(gx, gy)) text[y * area.Width + x] = 1;
                else if (Ink(gx - 1, gy - 1)) shadow[y * area.Width + x] = 1;
            }
        }
        else
        {
            // One blur for both layers: text in the first channel, shadow in the second.
            var both = stretch.Blur(area, (x, y) =>
            {
                var (gx, gy) = (x - ax, y - ay);
                return Ink(gx, gy) ? (1f, 0f, 0f) : Ink(gx - 1, gy - 1) ? (0f, 1f, 0f) : (0f, 0f, 0f);
            });
            text = new float[area.Width * area.Height];
            shadow = new float[text.Length];
            for (var k = 0; k < text.Length; k++) (text[k], shadow[k]) = (both[3 * k], both[3 * k + 1]);
        }
        var patch = new Patch(area.X, area.Y, area.Width, area.Height, text, shadow);
        lock (_patches)
        {
            if (_patches.Count > 200_000) _patches.Clear();
            _patches[key] = patch;
        }
        return patch with { X = patch.X - originX, Y = patch.Y - originY };
    }

    /// <summary>Least squares o ≈ a·t + b·s + c over the pixels not excluded, and the share of o's variance it explains.</summary>
    private static (double A, double B, double C, double R2)? Solve(float[] o, float[] t, float[] s, bool[]? exclude)
    {
        double n = 0, so = 0, st = 0, ss = 0, stt = 0, sss = 0, sts = 0, sot = 0, sos = 0, soo = 0;
        for (var k = 0; k < o.Length; k++)
        {
            if (exclude is not null && exclude[k]) continue;
            double ov = o[k], tv = t[k], sv = s[k];
            n++; so += ov; st += tv; ss += sv;
            stt += tv * tv; sss += sv * sv; sts += tv * sv;
            sot += ov * tv; sos += ov * sv; soo += ov * ov;
        }
        if (n < 10) return null;
        // Centred sums.
        double ctt = stt - st * st / n, css = sss - ss * ss / n, cts = sts - st * ss / n;
        double cot = sot - so * st / n, cos = sos - so * ss / n, coo = soo - so * so / n;
        var det = ctt * css - cts * cts;
        if (Math.Abs(det) < 1e-9 || coo < 1e-6) return null;
        var a = (cot * css - cos * cts) / det;
        var b = (cos * ctt - cot * cts) / det;
        var c = (so - a * st - b * ss) / n;
        var explained = a * cot + b * cos;
        return (a, b, c, explained / coo);
    }
}
