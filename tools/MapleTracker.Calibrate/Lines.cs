using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using MapleTracker.Core.Diagnostics;
using MapleTracker.Core.Parsing;
using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

/// <summary>
/// "lines": the pickup log of every screenshot in samples/user/diag-frames, read the way the tracker reads one frame
/// (a fresh <see cref="PickupLogReader"/>, Windows OCR as its fallback), scored against what the rows really say.
/// <para>
/// The truth is <c>pickup-truth.json</c> beside the frames (git-ignored with them): per frame, per row of the log, the
/// message as <see cref="PickupScore.Describe"/> writes it ("Exp 35", "ExpPartner 15", "ExpBonus 2", "Mesos 45",
/// "Item 1 Blue Snail Shell"), "" for a row that holds no pickup (scenery, chat, "You can't get anymore items.") and
/// "?" for one that can't be read by eye either. A row is the log's grid row counted from the default grid phase
/// (<see cref="ShadowTextLines.DefaultGridPhase"/>), so it doesn't depend on what the reader found.
/// </para>
/// <list type="bullet">
/// <item>--save &lt;file&gt;: write what was read, to compare a later version with (--against).</item>
/// <item>--expect-none: read as where no item is expected: only names fitting for sure are taken.</item>
/// <item>--notes: print how each item line's name was fitted.</item>
/// <item>--against &lt;file&gt;: list the rows that read differently than in the saved file, with their truth.</item>
/// <item>--sheets &lt;prefix&gt;: draw every row that looks like text, numbered, to label the truth by eye
/// (&lt;prefix&gt;-01.png …, and &lt;prefix&gt;.json with what each number is); with --unlabeled only rows the truth lacks.</item>
/// </list>
/// </summary>
internal static class Lines
{
    public const string TruthFile = "pickup-truth.json";

    public sealed record Read(string Text, string? Event, bool Unsure = false);

    public static async Task<int> RunAsync(string[] args)
    {
        // Experiments: the ink mask's rule for faded text.
        if (Score.Option(args, "--full-text") is { } full) InkMask.FullTextLevel = int.Parse(full);
        if (Score.Option(args, "--min-fade") is { } minFade) InkMask.MinFade = double.Parse(minFade, System.Globalization.CultureInfo.InvariantCulture);
        var root = Score.RepoRoot() ?? throw new InvalidOperationException("repository not found");
        var dir = Path.Combine(root, "samples", "user", "diag-frames");
        var files = Directory.GetFiles(dir, "*.png").Order().ToList();
        var truth = LoadTruth(dir);
        var ocr = new TextFinder(Score.Option(args, "--lang"));
        var parser = new PickupLogParser();

        var reads = new SortedDictionary<string, Read>(StringComparer.Ordinal);
        var sheetRows = new List<(string Key, Frame Frame, PixelRect Box, string Text)>();
        foreach (var path in files)
        {
            var name = Path.GetFileName(path);
            var frame = GameView.ShrinkWindowFrame(await Frame.LoadAsync(path));
            foreach (var (row, read) in await ReadFrame(frame, ocr, parser))
                reads[Key(name, row)] = read;
            if (Score.Option(args, "--sheets") is not null)
            {
                foreach (var (row, box, text) in Candidates(frame))
                    sheetRows.Add((Key(name, row), frame, box, text));
                // Rows read that the letters didn't find (read whole, as a sentence): on their grid row.
                foreach (var (key, read) in reads.Where(r => r.Key.StartsWith(name + "#", StringComparison.Ordinal)))
                {
                    var y = ShadowTextLines.DefaultGridPhase(frame.Height) + int.Parse(key[(key.LastIndexOf('#') + 1)..]) * ShadowTextLines.LinePitch;
                    sheetRows.Add((key, frame, new PixelRect(frame.Width - 200, y, 193, ShadowTextLines.LineHeight), read.Text));
                }
            }
        }

        if (Score.Option(args, "--sheets") is { } prefix)
        {
            // Every candidate row once (white and yellow may both find it), in frame order.
            var unique = sheetRows.GroupBy(r => r.Key).Select(g => g.First())
                .Where(r => !args.Contains("--unlabeled") || TruthOf(truth, r.Key) is null).ToList();
            foreach (var page in DrawSheets(unique, reads, truth, prefix)) Console.WriteLine($"sheet {page}");
        }

        var score = ScoreReads(reads, truth, files.Select(Path.GetFileName).ToHashSet()!);
        Console.WriteLine($"{files.Count} frames, {reads.Count} rows read, {reads.Values.Count(r => r.Event is not null)} as a pickup");
        Console.WriteLine(score.Summary);
        foreach (var line in score.Details) Console.WriteLine("   " + line);

        if (Score.Option(args, "--against") is { } againstFile)
        {
            var before = JsonSerializer.Deserialize<Dictionary<string, Read>>(File.ReadAllText(againstFile))!;
            var changed = 0;
            foreach (var key in before.Keys.Union(reads.Keys).Order(StringComparer.Ordinal))
            {
                before.TryGetValue(key, out var a);
                reads.TryGetValue(key, out var b);
                if (a?.Text == b?.Text) continue;
                changed++;
                var t = TruthOf(truth, key);
                var mark = a?.Event == b?.Event ? " " : b?.Event == t && t is not null ? "+" : a?.Event == t && t is not null ? "-" : "~";
                Console.WriteLine($" {mark} {key}  truth: {t ?? "(none)"}\n      before: {a?.Text ?? "(not read)"}  => {a?.Event ?? "-"}\n      now:    {b?.Text ?? "(not read)"}  => {b?.Event ?? "-"}");
            }
            Console.WriteLine($"{changed} rows read differently (+ now right, - was right, ~ other change in what counts)");
        }
        if (Score.Option(args, "--save") is { } saveFile)
            File.WriteAllText(saveFile, JsonSerializer.Serialize(reads, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    /// <summary>"frame-….png#12": a row of a frame's log.</summary>
    private static string Key(string frame, int row) => $"{frame}#{row}";

    /// <summary>The grid row of a line whose top is at <paramref name="y"/> (in the frame), from the default grid phase.</summary>
    private static int Row(int y, int frameHeight) =>
        (int)Math.Round((y - ShadowTextLines.DefaultGridPhase(frameHeight)) / (double)ShadowTextLines.LinePitch);

    /// <summary>One frame's log as the tracker reads it, by row; a yellow EXP line is a party member's kill.</summary>
    private static async Task<List<(int Row, Read Read)>> ReadFrame(Frame frame, TextFinder ocr, PickupLogParser parser)
    {
        var args = Environment.GetCommandLineArgs();
        var names = Sentences.Names(args);
        // --expect-none: as on a map where no item is expected, so only sure names are taken (PickupLogReader.ExpectedItem).
        var reader = new PickupLogReader(ocr, parser)
        {
            Stretch = Sentences.Stretch(args), ItemNames = () => names, ExpectedItem = args.Contains("--expect-none") ? _ => false : null,
        };
        var lines = await reader.ReadAsync(frame, null, DateTimeOffset.UnixEpoch);
        // --notes: how each item line's name was read (the drawn names that fit best, and whether one was taken).
        if (args.Contains("--notes"))
            foreach (var note in reader.LastSentences.Where(s => s.Contains("name \"", StringComparison.Ordinal) || s.Contains("no name", StringComparison.Ordinal)))
                Console.WriteLine("   note " + note);
        var grid = reader.GridPhase ?? ShadowTextLines.DefaultGridPhase(frame.Height);
        var result = new List<(int, Read)>();
        foreach (var l in lines)
        {
            var e = parser.Parse(l.Text);
            if (e is { Kind: PickupKind.Exp } && l.Yellow) e = e with { Kind = PickupKind.ExpPartner };
            result.Add((Row(grid + l.Row * ShadowTextLines.LinePitch, frame.Height), new Read(l.Text, e is null ? null : PickupScore.Describe(e), l.Unsure)));
        }
        return result;
    }

    /// <summary>Rows that look like text in either colour, for the sheets.</summary>
    private static IEnumerable<(int Row, PixelRect Box, string Text)> Candidates(Frame frame)
    {
        var area = PickupLogReader.DefaultSearch(frame.Width, frame.Height);
        var font = GlyphClassifier.LoadPickupFont();
        foreach (var yellow in new[] { false, true })
        foreach (var line in ShadowTextLines.Find(frame, area, ShadowTextLines.DefaultGridPhase(frame.Height), yellow))
        {
            var text = line.Read(font);
            if (text.Count(char.IsLetterOrDigit) >= 4)
                yield return (Row(line.Box.Y, frame.Height), line.Box, (yellow ? "[Y] " : "") + text);
        }
    }

    /// <summary>truth-add &lt;file&gt;: add labels ("frame.png#row&lt;tab&gt;label" per line) to the truth; rows it has keep their label.</summary>
    public static int AddTruth(string[] args)
    {
        var dir = Path.Combine(Score.RepoRoot()!, "samples", "user", "diag-frames");
        var truth = LoadTruth(dir);
        var added = 0;
        foreach (var line in File.ReadAllLines(args[1]).Where(l => l.Contains('\t')))
        {
            var (key, label) = (line[..line.IndexOf('\t')], line[(line.IndexOf('\t') + 1)..]);
            var (frame, row) = (key[..key.LastIndexOf('#')], key[(key.LastIndexOf('#') + 1)..]);
            if (!truth.TryGetValue(frame, out var rows)) truth[frame] = rows = [];
            if (rows.TryAdd(row, label)) added++;
            else Console.WriteLine($"kept {key}: {rows[row]}");
        }
        var sorted = truth.OrderBy(t => t.Key, StringComparer.Ordinal)
            .ToDictionary(t => t.Key, t => t.Value.OrderBy(r => int.Parse(r.Key)).ToDictionary(r => r.Key, r => r.Value));
        File.WriteAllText(Path.Combine(dir, TruthFile), JsonSerializer.Serialize(sorted, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"added {added} labels");
        return 0;
    }

    internal static Dictionary<string, Dictionary<string, string>> LoadTruth(string dir)
    {
        var path = Path.Combine(dir, TruthFile);
        return File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(path))!
            : [];
    }

    private static string? TruthOf(Dictionary<string, Dictionary<string, string>> truth, string key)
    {
        var (frame, row) = (key[..key.LastIndexOf('#')], key[(key.LastIndexOf('#') + 1)..]);
        return truth.TryGetValue(frame, out var rows) && rows.TryGetValue(row, out var t) ? t : null;
    }

    private sealed record Result(string Summary, List<string> Details);

    /// <summary>
    /// Right: the row's message read as it is (an item's name may differ in letters the name matcher fixes later:
    /// <see cref="FuzzyText.SameName"/>). Wrong: read as another message. Missed: not read. Extra: a pickup read where
    /// there is none. Rows the truth doesn't have yet are listed, to label.
    /// </summary>
    private static Result ScoreReads(SortedDictionary<string, Read> reads, Dictionary<string, Dictionary<string, string>> truth,
        HashSet<string> frames)
    {
        int right = 0, wrong = 0, missed = 0, extra = 0, items = 0, exact = 0, unsureRight = 0, unsureWrong = 0;
        var details = new List<string>();
        foreach (var (frame, rows) in truth.Where(t => frames.Contains(t.Key)))
        foreach (var (row, label) in rows)
        {
            if (label is "" or "?") continue;
            var key = Key(frame, int.Parse(row));
            reads.TryGetValue(key, out var r);
            if (r?.Event is null)
            {
                missed++;
                details.Add($"missed {key}: {label}  (read: {r?.Text ?? "nothing"})");
            }
            else if (Same(label, r.Event, out var nameExact))
            {
                right++;
                if (r.Unsure) unsureRight++;
                if (label.StartsWith("Item ", StringComparison.Ordinal))
                {
                    items++;
                    if (nameExact) exact++;
                }
            }
            else
            {
                wrong++;
                if (r.Unsure) unsureWrong++;
                details.Add($"WRONG  {key}: {label}, read as {r.Event}  ({r.Text})" + (r.Unsure ? " unsure" : ""));
            }
        }
        var unlabeled = 0;
        foreach (var (key, r) in reads)
        {
            if (r.Event is null) continue;
            var t = TruthOf(truth, key);
            if (t is null)
            {
                unlabeled++;
                details.Add($"unlabeled {key}: {r.Event}  ({r.Text})");
            }
            else if (t == "")
            {
                extra++;
                details.Add($"EXTRA  {key}: {r.Event}  ({r.Text})");
            }
        }
        var total = right + wrong + missed;
        var summary = $"truth: {right} of {total} right ({(total == 0 ? 0 : (double)right / total):P1}), {wrong} wrong, {missed} missed, " +
                      $"{extra} extra; unsure: {unsureRight} right, {unsureWrong} wrong; item names exact {exact}/{items}" + (unlabeled > 0 ? $"; {unlabeled} read rows not labelled" : "");
        return new Result(summary, details);
    }

    private static bool Same(string label, string read, out bool nameExact)
    {
        nameExact = label == read;
        if (nameExact) return true;
        var (a, b) = (PickupScore.ParseDescription(label), PickupScore.ParseDescription(read));
        if (a is null || b is null || a.Kind != b.Kind || a.Amount != b.Amount) return false;
        if (a.Kind != PickupKind.Item) return true;
        // The truth has a long name as the log shows it, cut short ("Horny Mushroo"): the full name read is that item.
        if (PickupTypeface.Embedded()?.ShownName(b.ItemName!) is { } shown && shown.EndsWith("...") &&
            string.Equals(shown[..^3].TrimEnd(), a.ItemName!.TrimEnd('.', ' '), StringComparison.OrdinalIgnoreCase))
        {
            nameExact = true;
            return true;
        }
        return FuzzyText.SameName(a.ItemName!, b.ItemName!, allowCutStart: true);
    }

    private const int Scale = 3, CropWidth = 340, PerPage = 14, Gutter = 120, TextWidth = 520;

    private static List<string> DrawSheets(List<(string Key, Frame Frame, PixelRect Box, string Text)> rows,
        SortedDictionary<string, Read> reads, Dictionary<string, Dictionary<string, string>> truth, string prefix)
    {
        var pages = new List<string>();
        var index = new Dictionary<int, string>();
        using var font = new Font("Consolas", 12, GraphicsUnit.Pixel);
        const int band = ShadowTextLines.LinePitch + 6;
        var entry = band * Scale + 8;
        for (var p = 0; p * PerPage < rows.Count; p++)
        {
            var chunk = rows.Skip(p * PerPage).Take(PerPage).ToList();
            using var bmp = new Bitmap(Gutter + CropWidth * Scale + TextWidth, entry * chunk.Count);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(40, 40, 40));
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                for (var i = 0; i < chunk.Count; i++)
                {
                    var (key, frame, box, text) = chunk[i];
                    var n = p * PerPage + i + 1;
                    index[n] = key;
                    var y0 = i * entry;
                    var crop = frame.Crop(PixelRect.FromEdges(Math.Max(0, frame.Width - CropWidth), Math.Max(0, box.Y - 3),
                        frame.Width, Math.Min(frame.Height, box.Y - 3 + band)));
                    using (var piece = RecordingSheet.ToBitmap(crop))
                        g.DrawImage(piece, Gutter, y0, crop.Width * Scale, crop.Height * Scale);
                    var frameName = key[..key.IndexOf('#')].Replace("frame-2026", "").Replace(".png", "");
                    g.DrawString($"#{n}\n{frameName}\nrow {key[(key.IndexOf('#') + 1)..]}", font, Brushes.White, 4, y0 + 2);
                    reads.TryGetValue(key, out var r);
                    var t = TruthOf(truth, key);
                    g.DrawString($"{text}\n=> {r?.Event ?? "-"}{(t is null ? "" : $"   truth: {t}")}", font, Brushes.Gainsboro,
                        Gutter + CropWidth * Scale + 8, y0 + 4);
                    g.DrawLine(Pens.DimGray, 0, y0 + entry - 3, bmp.Width, y0 + entry - 3);
                }
            }
            var path = $"{prefix}-{p + 1:00}.png";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            bmp.Save(path, ImageFormat.Png);
            pages.Add(path);
        }
        File.WriteAllText(prefix + ".json", JsonSerializer.Serialize(index, new JsonSerializerOptions { WriteIndented = true }));
        return pages;
    }
}
