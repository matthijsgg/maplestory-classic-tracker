using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;

/// <summary>
/// The calibrate tool's options for reading sentences whole: --no-stretch (the frames weren't stretched; the player's always
/// are), --no-sentences (letters only, as before), --sentence-fit sure,min,margin (<see cref="PickupLogReader.SureSentenceFit"/> …).
/// </summary>
internal static class Sentences
{
    public static void Configure(string[] args)
    {
        if (args.Contains("--no-neighbour")) PickupLogReader.WeakNeedsNeighbour = false;
        if (args.Contains("--no-sentences")) PickupLogReader.SureSentenceFit = PickupLogReader.MinSentenceFit = 2;
        if (Score.Option(args, "--sentence-fit") is { } fits)
        {
            var v = fits.Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            (PickupLogReader.SureSentenceFit, PickupLogReader.MinSentenceFit, PickupLogReader.MinSentenceMargin) = (v[0], v[1], v[2]);
        }
        if (Score.Option(args, "--name-fit") is { } nf)
        {
            var v = nf.Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            (PickupLogReader.MinNameFit, PickupLogReader.MinNameMargin) = (v[0], v[1]);
        }
        if (Score.Option(args, "--digit-margin") is { } dm)
            PickupLogReader.MinDigitMargin = double.Parse(dm, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IReadOnlyDictionary<string, IReadOnlyCollection<string>>? _names;
    private static bool _namesLoaded;

    /// <summary>The droppable item names of the cached item list (items-fetch) by tab, unless --no-names; null without them.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>>? Names(string[] args)
    {
        if (args.Contains("--no-names")) return null;
        if (!_namesLoaded) (_names, _namesLoaded) = (ItemNames.Load(), true);
        return _names;
    }

    public static StretchModel? Stretch(string[] args) =>
        args.Contains("--no-stretch") ? null : StretchModel.For(1920, 1080, 1366, 768);
}

/// <summary>Experiments for reading the pickup log's fixed sentences as whole words.</summary>
internal static class Words
{
    /// <summary>words-probe &lt;frame&gt; &lt;row&gt; &lt;text&gt;: where the live line's letters start against Windows' Arial 12px layout.</summary>
    public static async Task<int> ProbeAsync(string[] args)
    {
        var frame = GameView.ShrinkWindowFrame(await Frame.LoadAsync(args[1]));
        var row = int.Parse(args[2]);
        var text = args[3];
        var phase = ShadowTextLines.DefaultGridPhase(frame.Height);
        var top = phase + row * ShadowTextLines.LinePitch;
        var area = PixelRect.FromEdges(frame.Width / 2, top - 4, frame.Width, top + ShadowTextLines.LineHeight + 4);
        foreach (var yellow in new[] { false, true })
        foreach (var line in ShadowTextLines.Find(frame, area, phase, yellow))
        {
            var right = line.Box.Right;
            Console.WriteLine($"{(yellow ? "yellow" : "white")} line at {line.Box}: right end {right} (window {frame.Width}, margin {frame.Width - right})");
            Console.WriteLine("  live starts: " + string.Join(",", line.Glyphs.Select(g => g.Left + area.X - right)));
        }

        using var font = new Font("Arial", 12, FontStyle.Regular, GraphicsUnit.Pixel);
        var whole = Ink(text, font);
        var wr = whole.Max(p => p.X) + 1;
        Console.WriteLine("  gdi+ whole:  " + string.Join(",", Starts(whole).Select(x => x - wr)));
        var hinted = new PickupTypeface(BuildGlyphs(font)).InkEndingAt(text, 0);
        Console.WriteLine("  hinted:      " + string.Join(",", Starts(hinted)));
        return 0;
    }

    /// <summary>
    /// words [--no-stretch] [--all]: every row of the diag frames' truth read as a fixed sentence (<see cref="LogSentenceReader"/>),
    /// with how well it fits, to choose when a reading counts.
    /// </summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var root = Score.RepoRoot() ?? throw new InvalidOperationException("repository not found");
        var dir = Path.Combine(root, "samples", "user", "diag-frames");
        var truth = Lines.LoadTruth(dir);
        var face = PickupTypeface.Embedded() ?? throw new InvalidOperationException("no pickup-typeface.json");
        var stretch = args.Contains("--no-stretch") ? null : StretchModel.For(1920, 1080, 1366, 768);
        var reader = new LogSentenceReader(face, stretch);
        var results = new List<(double Fit, double Margin, bool Ok, string Truth, string Line)>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var rowsRead = 0;
        var offsets = new List<(int, int)>();
        var readTime = new System.Diagnostics.Stopwatch();
        var warm = new System.Diagnostics.Stopwatch();
        foreach (var (name, rows) in truth.OrderBy(t => t.Key))
        {
            var path = Path.Combine(dir, name);
            if (!File.Exists(path)) continue;
            var frame = GameView.ShrinkWindowFrame(await Frame.LoadAsync(path));
            var area = PickupLogReader.DefaultSearch(frame.Width, frame.Height);
            var crop = frame.Crop(area);
            var phase = ShadowTextLines.DefaultGridPhase(frame.Height);
            foreach (var (row, label) in rows)
            {
                if (label == "?") continue;
                var top = phase + int.Parse(row) * ShadowTextLines.LinePitch - area.Y;
                rowsRead++;
                readTime.Start();
                var r = reader.Read(crop, area.X, area.Y, top);
                readTime.Stop();
                if (args.Contains("--twice"))
                {
                    warm.Start();
                    r = reader.Read(crop, area.X, area.Y, top);
                    warm.Stop();
                }
                var said = r is null ? "-" : Describe(r);
                var want = label.StartsWith("Item ") ? string.Join(' ', label.Split(' ').Take(2)) : label;
                if (r is not null && said == want) offsets.Add((r.Top - top, r.Right - (crop.Width - LogSentenceReader.RightMargin)));
                results.Add((r?.Fit ?? 0, r?.Margin ?? 0, said == want, label, $"{name}#{row}  {r?.Text ?? "-"}{(r?.Yellow == true ? " [yellow]" : "")}  digits {(r is null || r.DigitMargin > 9 ? "-" : r.DigitMargin.ToString("0.000"))}"));
            }
        }
        Console.WriteLine($"{rowsRead} rows in {sw.ElapsedMilliseconds} ms, reading {readTime.Elapsed.TotalMilliseconds / rowsRead:0.00} ms per row, again {warm.Elapsed.TotalMilliseconds / rowsRead:0.00}");
        Console.WriteLine("offsets of right readings (top, right): " + string.Join("  ", offsets.GroupBy(o => o).OrderByDescending(g => g.Count()).Select(g => $"{g.Key}: {g.Count()}")));
        // Rows no truth labels, where the letter reader sees no line: mostly empty, to see what fit scenery gets.
        if (args.Contains("--empty"))
        {
            var fits = new List<(double Fit, string Line)>();
            foreach (var (name, rows) in truth.OrderBy(t => t.Key))
            {
                var path = Path.Combine(dir, name);
                if (!File.Exists(path)) continue;
                var frame = GameView.ShrinkWindowFrame(await Frame.LoadAsync(path));
                var area = PickupLogReader.DefaultSearch(frame.Width, frame.Height);
                var crop = frame.Crop(area);
                var phase = ShadowTextLines.DefaultGridPhase(frame.Height);
                var lineTops = ShadowTextLines.Find(crop, crop.Bounds, ShadowTextLines.Mod(phase - area.Y, ShadowTextLines.LinePitch))
                    .Concat(ShadowTextLines.Find(crop, crop.Bounds, ShadowTextLines.Mod(phase - area.Y, ShadowTextLines.LinePitch), yellow: true))
                    .Select(l => l.Box.Y).ToList();
                for (var row = 20; row <= 45; row++)
                {
                    if (rows.ContainsKey(row.ToString())) continue;
                    var top = phase + row * ShadowTextLines.LinePitch - area.Y;
                    if (top < 3 || top + 16 > crop.Height || lineTops.Any(t => Math.Abs(t - top) <= 3)) continue;
                    var r = reader.Read(crop, area.X, area.Y, top);
                    fits.Add((r?.Fit ?? 0, $"{name}#{row}  {r?.Text}"));
                }
            }
            Console.WriteLine($"{fits.Count} unlabeled rows without a line; best fits:");
            foreach (var x in fits.OrderByDescending(x => x.Fit).Take(15)) Console.WriteLine($"  {x.Fit:0.000}  {x.Line}");
        }
        foreach (var x in results.OrderByDescending(x => x.Fit))
            if (args.Contains("--all") || !x.Ok)
                Console.WriteLine($"{x.Fit,6:0.000} {x.Margin,6:0.000} {(x.Ok ? "ok   " : "WRONG")} {x.Truth,-28} {x.Line}");
        foreach (var min in new[] { 0.3, 0.4, 0.5, 0.6, 0.7, 0.8 })
        foreach (var margin in new[] { 0.0, 0.02, 0.05 })
        {
            var taken = results.Where(x => x.Fit >= min && x.Margin >= margin).ToList();
            Console.WriteLine($"fit >= {min:0.0}, margin >= {margin:0.00}: {taken.Count(x => x.Ok && x.Truth != "")} pickups right, " +
                              $"{taken.Count(x => !x.Ok)} wrong (of which {taken.Count(x => !x.Ok && x.Truth == "")} on empty rows), " +
                              $"of {results.Count(x => x.Truth != "")} pickup rows");
        }
        return 0;
    }

    /// <summary>
    /// words-show &lt;frame&gt; &lt;row&gt; &lt;out.png&gt; [text …]: the row as the copy shows it, and as the best sentence (and each
    /// given text) predicts it, enlarged.
    /// </summary>
    public static async Task<int> ShowAsync(string[] args)
    {
        // --area x,y,w,h: the image is a recording's crop of that area of a 1366×768 window.
        var row = int.Parse(args[2]);
        Frame crop;
        PixelRect area;
        int frameHeight;
        if (Score.Option(args, "--area") is { } a)
        {
            var v = a.Split(',').Select(int.Parse).ToArray();
            area = new PixelRect(v[0], v[1], v[2], v[3]);
            crop = await Frame.LoadAsync(args[1]);
            frameHeight = 768;
        }
        else
        {
            var frame = GameView.ShrinkWindowFrame(await Frame.LoadAsync(args[1]));
            area = PickupLogReader.DefaultSearch(frame.Width, frame.Height);
            crop = frame.Crop(area);
            frameHeight = frame.Height;
        }
        var top = ShadowTextLines.DefaultGridPhase(frameHeight) + row * ShadowTextLines.LinePitch - area.Y;
        if (args.Contains("--why"))
        {
            // What the tracker's reader makes of the whole crop, and each row's sentence.
            var logReader = new PickupLogReader(new MapleTracker.Vision.Ocr.TextFinder(), new MapleTracker.Core.Parsing.PickupLogParser())
                { Stretch = Sentences.Stretch(args), ItemNames = () => Sentences.Names(args) };
            var lines = await logReader.ReadAreaAsync(crop, area, 1366, frameHeight, DateTimeOffset.UnixEpoch);
            foreach (var l in lines) Console.WriteLine($"  line {l.Row}: {l.Text}{(l.Yellow ? " [yellow]" : "")}");
            foreach (var s in logReader.LastSentences) Console.WriteLine($"  sentence {s}");
        }
        var stretch = args.Contains("--no-stretch") ? null : StretchModel.For(1920, 1080, 1366, 768);
        var reader = new LogSentenceReader(PickupTypeface.Embedded()!, stretch);
        var best = reader.Read(crop, area.X, area.Y, top);
        Console.WriteLine(best is null ? "no reading" : $"best: {best.Text} fit {best.Fit:0.000} margin {best.Margin:0.000} yellow {best.Yellow} top {best.Top - top:+0;-0;0} right {best.Right - (crop.Width - LogSentenceReader.RightMargin):+0;-0;0}");
        var texts = (best is null ? [] : new[] { best.Text }).Concat(args.Skip(4).Where(a => !a.StartsWith("--"))).ToList();
        var panels = new List<(float[] Pixels, int W, int H, int Left)>();
        var (bestTop, bestRight) = best is null ? (top, crop.Width - LogSentenceReader.RightMargin) : (best.Top, best.Right);
        foreach (var text in texts)
        {
            if (reader.Explain(crop, area.X, area.Y, bestTop, bestRight, text) is not { } e) continue;
            Console.WriteLine($"  {text}: fit {e.Fit:0.000}");
            if (panels.Count == 0) panels.Add((e.Observed, e.Box.Width, e.Box.Height, e.Box.X));
            panels.Add((e.Predicted, e.Box.Width, e.Box.Height, e.Box.X));
        }
        if (panels.Count == 0) return 1;
        const int scale = 8;
        var right = panels.Max(p => p.Left + p.W);
        var minLeft = panels.Min(p => p.Left);
        var width = (right - minLeft) * scale;
        var height = panels.Sum(p => p.H + 1) * scale;
        using var bmp = new Bitmap(width, height);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.DarkRed);
        var y0 = 0;
        foreach (var (pixels, w, h, l) in panels)
        {
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var v = (int)Math.Clamp(pixels[y * w + x], 0, 255);
                for (var dy = 0; dy < scale; dy++)
                for (var dx = 0; dx < scale; dx++)
                    bmp.SetPixel((x + l - minLeft) * scale + dx, (y0 + y) * scale + dy, Color.FromArgb(v, v, v));
            }
            y0 += h + 1;
        }
        bmp.Save(args[3], ImageFormat.Png);
        return 0;
    }

    /// <summary>A reading as <see cref="MapleTracker.Core.Diagnostics.PickupScore.Describe"/> writes its event (an item without its name).</summary>
    internal static string Describe(LogSentenceReader.Reading r)
    {
        var n = new string(r.Text.Where(char.IsDigit).ToArray()).TrimStart('0');
        if (n == "") n = "0";
        return r.Text switch
        {
            _ when r.IsItemEnd => $"Item {n}",
            _ when r.Text.StartsWith("You have gained mesos") => $"Mesos {n}",
            _ when r.Text.StartsWith("You received EXP") => (r.Yellow ? "ExpPartner " : "Exp ") + n,
            _ when r.Text.StartsWith("Bonus EXP") => $"ExpBonus {n}",
            _ => "",
        };
    }

    public const string Characters =PickupSynth.Characters + " ().,'-?[]#*";

    /// <summary>
    /// typeface [--out file]: Arial 12px as Windows draws it without anti-aliasing (the game's pickup font), with hinted
    /// whole-pixel advances: the live lines' letters start on exactly those columns (words-probe), while GDI+'s own
    /// layout of a whole line spreads the rounding over it and drifts by up to 4 columns.
    /// </summary>
    public static int Typeface(string[] args)
    {
        using var font = new Font("Arial", 12, FontStyle.Regular, GraphicsUnit.Pixel);
        var glyphs = BuildGlyphs(font);
        Console.WriteLine(string.Join(" ", glyphs.Select(g => $"{g.Char}{g.Advance}")));
        if (Score.Option(args, "--out") is { } file)
        {
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(glyphs.OrderBy(g => g.Char)));
            Console.WriteLine($"wrote {glyphs.Count} glyphs to {file}");
        }
        return 0;
    }
    /// <summary>Every character of <see cref="Characters"/> as Windows draws it, with its hinted advance.</summary>
    internal static List<PickupTypeface.Glyph> BuildGlyphs(Font font)
    {
        var parenTop = Ink("(", font).Min(p => p.Y);
        var glyphs = new List<PickupTypeface.Glyph>();
        foreach (var c in Characters.Distinct())
        {
            // Hinted, whole-pixel advances: how far c moves a bar drawn after it.
            var advance = (double)(Ink("|" + c + "|", font).Max(p => p.X) - Ink("||", font).Max(p => p.X));
            var width = Math.Round(UnhintedWidth(c, font), 3);
            var ink = c == ' ' ? [] : Ink(c.ToString(), font);
            if (ink.Count == 0)
            {
                glyphs.Add(new PickupTypeface.Glyph(c, advance, 0, 0, [], width));
                continue;
            }
            int left = ink.Min(p => p.X), top = ink.Min(p => p.Y), right = ink.Max(p => p.X), bottom = ink.Max(p => p.Y);
            var set = ink.ToHashSet();
            var rows = Enumerable.Range(top, bottom - top + 1)
                .Select(y => new string(Enumerable.Range(left, right - left + 1).Select(x => set.Contains((x, y)) ? '#' : '.').ToArray()))
                .ToArray();
            glyphs.Add(new PickupTypeface.Glyph(c, advance, left - InkOrigin, top - parenTop, rows, width));
        }
        return glyphs;
    }

    /// <summary>The font's own advance of <paramref name="c"/>, unhinted: what the game measures a name by to cut it.</summary>
    private static double UnhintedWidth(char c, Font font)
    {
        using var bmp = new Bitmap(10, 10);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        // Two of them less one: no rounding at the ends.
        return g.MeasureString(new string(c, 2), font, 1000, format).Width - g.MeasureString(c.ToString(), font, 1000, format).Width;
    }
    /// <summary>Where <see cref="Ink"/> puts the pen.</summary>
    private const int InkOrigin = 2;

    /// <summary>Columns where a run of ink columns starts.</summary>
    private static IEnumerable<int> Starts(List<(int X, int Y)> ink)
    {
        var cols = ink.Select(p => p.X).ToHashSet();
        for (var x = cols.Min(); x <= cols.Max(); x++)
            if (cols.Contains(x) && !cols.Contains(x - 1)) yield return x;
    }

    internal static List<(int X, int Y)> Ink(string text, Font font)
    {
        using var bmp = new Bitmap(600, 30, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Black);
            g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
            g.DrawString(text, font, Brushes.White, 2, 5, StringFormat.GenericTypographic);
        }
        var ink = new List<(int X, int Y)>();
        for (var y = 0; y < 30; y++)
        for (var x = 0; x < 600; x++)
            if (bmp.GetPixel(x, y).R >= 128) ink.Add((x, y));
        return ink;
    }
}

