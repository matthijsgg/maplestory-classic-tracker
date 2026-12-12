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
/// lines, read the way the tracker reads them, without that screenshot's own templates; at 1366×768 and stretched
/// as the 1920×1080 mode does (<see cref="GlyphScore.Stretched"/>).</item>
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
            Console.WriteLine($"manifest lines, 1366×768:   {Sum(plain)}");
            Console.WriteLine($"manifest lines, stretched:  {Sum(stretched)}");
        }

        var recordings = Path.Combine(root, "samples", "user", "recordings");
        if (args.Contains("--no-recordings") || !Directory.Exists(recordings)) return 0;
        var ocr = new TextFinder(Option(args, "--lang"));
        var replayFont = GlyphClassifier.LoadPickupFont(margin);
        int truth = 0, right = 0, missed = 0, extra = 0;
        foreach (var dir in Directory.GetDirectories(recordings).Order())
        {
            if (PickupRecorder.LoadTruth(dir) is not { } truthEvents) continue;
            var result = await PickupReplay.RunAsync(dir, ocr: ocr, font: replayFont);
            var score = PickupScore.Compare(truthEvents, result.Counted);
            Console.WriteLine($"   {Path.GetFileName(dir)}: {score}");
            (truth, right, missed, extra) = (truth + score.Truth, right + score.Right, missed + score.Missed, extra + score.Extra);
        }
        if (truth > 0)
            Console.WriteLine($"recordings: {right} of {truth} right ({(double)right / truth:P1}), {missed} missed, {extra} extra");
        return 0;
    }

    private static GlyphScore Sum(IEnumerable<GlyphScore> scores) => scores.Aggregate(GlyphScore.None, (a, b) => a + b);

    private static string? Option(string[] args, string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();

    /// <summary>The folder with MapleTracker.slnx, above the current folder or this program.</summary>
    private static string? RepoRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) return dir.FullName;
        return null;
    }
}
