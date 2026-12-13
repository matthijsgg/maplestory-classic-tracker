using System.Text.Json;
using MapleTracker.Core.Diagnostics;
using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Diagnostics;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

/// <summary>
/// "score": one set of numbers to judge a change to the glyph reader by. Run it before and after the change.
/// <list type="number">
/// <item>Font files: each live glyph read without the templates of its own screenshot. Needs only the repository,
/// but these glyphs were picked because they cut out cleanly, so they show look-alikes, not scenery trouble.</item>
/// <item>Manifest lines (<c>pickup-font.manifest.json</c>, screenshots in samples/): every character of the known
/// lines, read the way the tracker reads them, without that screenshot's own templates; at 1366Ã—768 and stretched
/// as the 1920Ã—1080 mode does (<see cref="GlyphScore.Stretched"/>).</item>
/// <item>Recordings with a truth.json (samples/user/recordings): messages counted right, missed and extra, as the
/// replay test counts them. Uses Windows OCR (the reader's fallback); --no-recordings skips this part.</item>
/// </list>
/// </summary>
internal static class Score
{
    public static async Task<int> RunAsync(string[] args)
    {
        var margin = Option(args, "--margin") is { } m ? double.Parse(m, System.Globalization.CultureInfo.InvariantCulture)
            : GlyphClassifier.PickupMinMargin;
        var root = RepoRoot();
        Console.WriteLine($"pickup font margin {margin:0.000}; repository {root ?? "(not found)"}");

        var pickup = GlyphClassifier.LoadPickupFont().Templates;
        var status = GlyphClassifier.LoadDefault().Templates;
        Console.WriteLine($"font, pickup (live glyphs): {GlyphScore.CrossCheck(pickup, t => GlyphClassifier.PickupFont(t, margin))}");
        Console.WriteLine($"font, status bar:           {GlyphScore.CrossCheck(status, t => new GlyphClassifier(t))}");
        if (root is null) return 0;

        var manifestPath = Path.Combine(root, "tools", "MapleTracker.Calibrate", "pickup-font.manifest.json");
        var manifest = JsonSerializer.Deserialize<List<PickupSample>>(File.ReadAllText(manifestPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var plain = new List<GlyphScore>();
        var stretched = new List<GlyphScore>();
        foreach (var entry in manifest)
        {
            var path = Path.Combine(root, entry.Image);
            if (!File.Exists(path)) continue;
            var name = Path.GetFileName(path);
            var font = GlyphClassifier.PickupFont(pickup.Where(t => GlyphScore.FrameOf(t) != name).ToList(), margin);
            var frame = GameView.ShrinkWindowFrame(await Frame.LoadAsync(path));
            var area = PickupLogReader.DefaultSearch(frame.Width, frame.Height);
            var a = GlyphScore.ReadLines(frame, area, entry.Lines, font);
            var b = frame is { Width: 1366, Height: 768 } ? GlyphScore.ReadLines(GlyphScore.Stretched(frame), area, entry.Lines, font) : null;
            plain.Add(a);
            if (b is not null) stretched.Add(b);
            Console.WriteLine($"   {name}: {a}" + (b is null ? "" : $"\n   {new string(' ', name.Length)}  stretched: {b}"));
        }
        if (plain.Count == 0) Console.WriteLine("manifest lines: no screenshots in samples/ on this machine");
        else
        {
            Console.WriteLine($"manifest lines, 1366Ã—768:   {Sum(plain)}");
            Console.WriteLine($"manifest lines, stretched:  {Sum(stretched)}");
        }

        if (Option(args, "--diff") is { } other)
            await DiffFrames(root, margin, double.Parse(other, System.Globalization.CultureInfo.InvariantCulture));

        var recordings = Path.Combine(root, "samples", "user", "recordings");
        if (args.Contains("--no-recordings") || !Directory.Exists(recordings)) return 0;
        var ocr = new TextFinder(Option(args, "--lang"));
        var replayFont = GlyphClassifier.LoadPickupFont(margin);
        int truth = 0, right = 0, missed = 0, extra = 0;
        foreach (var dir in Directory.GetDirectories(recordings).Order())
        {
            if (!File.Exists(Path.Combine(dir, PickupRecorder.ReadsFile))) continue;
            var result = await PickupReplay.RunAsync(dir, ocr: ocr, font: replayFont, stretch: Sentences.Stretch(args));
            if (PickupRecorder.LoadTruth(dir) is { } truthEvents)
            {
                var score = PickupScore.Compare(truthEvents, result.Counted);
                Console.WriteLine($"   {Path.GetFileName(dir)}: {score}");
                (truth, right, missed, extra) = (truth + score.Truth, right + score.Right, missed + score.Missed, extra + score.Extra);
                continue;
            }
            // No truth.json yet: against what the tracker counted live when it was recorded (as the replay test does).
            // Not the truth (the live reader may have been wrong), but a change in it shows what a change does.
            var live = result.Steps.SelectMany(s => s.Record.Counted).Select(PickupScore.ParseDescription)
                .OfType<MapleTracker.Core.Parsing.PickupEvent>().ToList();
            Console.WriteLine($"   {Path.GetFileName(dir)} (no truth.json; against the live count): {PickupScore.Compare(live, result.Counted)}");
        }
        if (truth > 0)
            Console.WriteLine($"recordings: {right} of {truth} right ({(double)right / truth:P1}), {missed} missed, {extra} extra");
        return 0;
    }

    /// <summary>
    /// Reads the pickup log of every screenshot in samples/user/diag-frames with both margins and lists the lines
    /// that read differently, to check by eye which reading is right. No truth needed.
    /// </summary>
    private static async Task DiffFrames(string root, double margin, double other)
    {
        var dir = Path.Combine(root, "samples", "user", "diag-frames");
        if (!Directory.Exists(dir)) return;
        var a = GlyphClassifier.LoadPickupFont(margin);
        var b = GlyphClassifier.LoadPickupFont(other);
        int frames = 0, lines = 0, differ = 0, unknownA = 0, unknownB = 0;
        foreach (var path in Directory.GetFiles(dir, "*.png").Order())
        {
            var frame = GameView.ShrinkWindowFrame(await Frame.LoadAsync(path));
            var area = PickupLogReader.DefaultSearch(frame.Width, frame.Height);
            frames++;
            foreach (var yellow in new[] { false, true })
            foreach (var line in ShadowTextLines.Find(frame, area, ShadowTextLines.DefaultGridPhase(frame.Height), yellow))
            {
                string ra = line.Read(a), rb = line.Read(b);
                if (ra.Count(char.IsLetterOrDigit) < 6 && rb.Count(char.IsLetterOrDigit) < 6) continue; // scenery
                lines++;
                unknownA += ra.Count(c => c == '?');
                unknownB += rb.Count(c => c == '?');
                if (ra == rb) continue;
                differ++;
                Console.WriteLine($"   {Path.GetFileName(path)} y={line.Box.Y}{(yellow ? " yellow" : "")}\n" +
                                  $"      {margin:0.000}: {ra}\n      {other:0.000}: {rb}");
            }
        }
        Console.WriteLine($"diag-frames: {frames} frames, {lines} lines, {differ} read differently; " +
                          $"'?' {unknownA} at {margin:0.000}, {unknownB} at {other:0.000}");
    }

    private static GlyphScore Sum(IEnumerable<GlyphScore> scores) => scores.Aggregate(GlyphScore.None, (a, b) => a + b);

    internal static string? Option(string[] args, string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();

    /// <summary>The folder with MapleTracker.slnx, above the current folder or this program.</summary>
    internal static string? RepoRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) return dir.FullName;
        return null;
    }
}
