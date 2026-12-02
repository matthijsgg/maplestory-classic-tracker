using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// Reads the screenshots in samples/ (git-ignored, so these tests pass trivially on a machine without them).
/// The two Classic playtest screenshots and the diag frames were used to build the digit templates; the two
/// old-GMS ones were not, so they show how well the reader generalises to a font rendering it hasn't seen.
/// The diag frames (1366×768) were saved by the tracker while its own panels were still captured, so they
/// also check that the readers aren't fooled by "EXP" and "Mesos" text elsewhere on screen.
/// Every test runs with each OCR language installed on this PC: users have different ones.
/// </summary>
public class SampleReadingTests
{
    private const string Diag = "samples/user/diag-frames/frame-20261201-";
    private const string Diag2 = "samples/user/diag-frames/frame-20261202-";

    /// <summary>A screenshot as the tracker sees it: a stretched game window is shrunk back to the size the game drew.</summary>
    private static async Task<Frame> LoadAsync(string path) =>
        Capture.GameView.ShrinkWindowFrame(await Frame.LoadAsync(path));

    public static TheoryData<string, long, double, int?, int?, int?, int?> StatusSamples => new()
    {
        { "samples/user/classic-playtest-pickups-2560x1600.png", 23785, 69.30, 332, 562, 540, 838 },
        { "samples/online/orbis-playtest-1366x768.jpg", 212746, 2.08, 4473, 5834, 1067, 1643 },
        // Unseen old-GMS JPEGs: EXP must be exact; HP/MP may contain a misread digit, so only checked loosely.
        { "samples/user/gms-prebb-exp-messages-800x600.jpg", 1734360, 46.75, null, 2201, 1066, 1408 },
        { "samples/user/gms-prebb-minimap-quickslots-800x600.jpg", 5247, 0.70, 674, 674, 2705, 2705 },
        { Diag + "123636-map.png", 10373, 35.79, 774, 880, 50, 407 },
        { Diag + "123657-unreadable.png", 10470, 36.13, 714, 880, 146, 407 },
        { Diag + "123718-inventory.png", 10512, 36.27, 722, 880, 92, 407 },
        { Diag + "123757-unreadable.png", 10764, 37.14, 625, 880, 130, 407 },
        { Diag + "123837-map.png", 10998, 37.95, 579, 880, 136, 407 },
        { Diag + "123928-potion.png", 11129, 38.40, 569, 880, 115, 407 },
        { Diag + "123948-inventory.png", 11187, 38.60, 575, 880, 113, 407 },
        { Diag + "124008-unreadable.png", 11275, 38.91, 495, 880, 68, 407 },
        // The game's 1920×1080 mode: its 1366×768 picture stretched (and blurred) to fill the window. Read raw,
        // these gave wrong digits (and the pickup log nothing); shrunk back first, as the tracker does, they read.
        { Diag2 + "140359-unreadable.png", 2505, 5.31, 799, 974, 131, 443 },
        { Diag2 + "140501-potion.png", 2955, 6.26, 634, 974, 45, 443 },
        { Diag2 + "140600-unreadable.png", 3406, 7.21, 599, 974, 73, 443 },
        { Diag2 + "140625-potion.png", 3586, 7.59, 649, 974, 122, 443 },
    };

    [Theory]
    [MemberData(nameof(StatusSamples))]
    public async Task Reads_status_bar(string sample, long exp, double pct, int? hp, int? hpMax, int? mp, int? mpMax)
    {
        var path = Sample(sample);
        if (path is null) return; // sample not present on this machine

        var frame = await LoadAsync(path);
        foreach (var ocr in OcrEngines())
        {
            var layout = await StatusBarReader.FindAsync(ocr, frame, await ocr.ReadAsync(frame));
            Assert.True(layout is not null, $"status bar not found with {ocr.Language} OCR");

            var r = new StatusBarReader(GlyphClassifier.LoadDefault()).Read(frame, layout);
            Assert.Equal(exp, r.Exp);
            Assert.Equal((decimal)pct, r.ExpPercent);
            if (hp is not null) Assert.Equal(hp, r.Hp);
            if (hpMax is not null) Assert.Equal(hpMax, r.HpMax);
            if (mp is not null) Assert.Equal(mp, r.Mp);
            if (mpMax is not null) Assert.Equal(mpMax, r.MpMax);

            // Reading only a copy of the status bar strip (what the tracker does while playing) gives the same result.
            var strip = frame.Crop(layout.Bounds);
            var fromStrip = new StatusBarReader(GlyphClassifier.LoadDefault()).Read(strip, layout.RelativeTo(layout.Bounds));
            Assert.Equal(r, fromStrip);
        }
    }

    public static TheoryData<string, string?, string?> MinimapSamples => new()
    {
        { "samples/online/orbis-playtest-1366x768.jpg", "Orbis", "Orbis" },
        { Diag + "123636-map.png", "Victoria Road", "Henesys Hunting Ground II" },
        { Diag + "123837-map.png", "Victoria Road", "Henesys Hunting Ground III" },
        { Diag + "124008-unreadable.png", "Victoria Road", "Henesys Hunting Ground I" },
        // The inventory window covers the minimap: its title and tabs must not be taken for a map name.
        { Diag + "123718-inventory.png", null, null },
        { Diag + "123757-unreadable.png", null, null },
    };

    [Theory]
    [MemberData(nameof(MinimapSamples))]
    public async Task Reads_minimap_name(string sample, string? region, string? map)
    {
        var path = Sample(sample);
        if (path is null) return;

        var frame = await LoadAsync(path);
        foreach (var ocr in OcrEngines())
        {
            var title = await MinimapReader.FindTitleAsync(ocr, frame, await ocr.ReadAsync(frame));
            Assert.True(title is not null, $"minimap title not found with {ocr.Language} OCR");
            var names = await new MinimapReader(ocr).ReadAsync(frame, title);
            Assert.Equal(region is null ? null : (region, map!), names);
        }
    }

    public static TheoryData<string, long?> InventorySamples => new()
    {
        { Diag + "123718-inventory.png", 29987 },
        { Diag + "123757-unreadable.png", 30218 },
        { Diag + "123837-map.png", 30399 },
        // The stretched 1920×1080 mode, shrunk back: the label is blurred to light grey and the digits grey the field.
        { Diag2 + "164339-pickup.png", 92614 },
        { Diag2 + "164404-potion.png", 92651 },
        // No inventory open; the tracker's own panel shows "Mesos" next to a number there.
        { Diag + "123657-unreadable.png", null },
        { Diag + "123948-inventory.png", null },
    };

    [Theory]
    [MemberData(nameof(InventorySamples))]
    public async Task Reads_inventory_mesos(string sample, long? mesos)
    {
        var path = Sample(sample);
        if (path is null) return;

        var frame = await LoadAsync(path);
        foreach (var ocr in OcrEngines())
        {
            var label = await InventoryMesoReader.FindLabelAsync(ocr, frame, await ocr.ReadAsync(frame));
            var read = label is null ? null : await new InventoryMesoReader(ocr).ReadAsync(frame, label);
            Assert.Equal(mesos, read);
        }
    }

    public static TheoryData<string, string[]> PickupSamples => new()
    {
        // Pixel font with a drop shadow, over sky, clouds and a haystack.
        { Diag + "131117-potion.png", [
            "Item 1 Maple Leaf", "Item 1 Green Mushroo", "Mesos 29", "Item 1 Maple Leaf", "Mesos 29", "Exp 26"] },
        // The first line has a haystack in front of it.
        { Diag + "131048-pickup.png", ["Item 1 Maple Leaf", "Mesos 32", "Exp 10", "Mesos 13", "Mesos 13", "Exp 26"] },
        { Diag + "131137-inventory.png", [] }, // "You can't get anymore items." twice: not a pickup
        { Diag + "131010-map.png", [] },       // no log, only scenery
        // Faded lines over blue sky; the digit 4 and the X of EXP come out of the mask in two pieces.
        { Diag + "142143-pickup-unrecognized.png", ["Exp 15", "Exp 6", "Mesos 14", "Item 1 Tree Branch"] },
        { Diag + "142205-map.png", ["Mesos 14", "Exp 4"] },
        // Over grass and hay, which join the lines into one band unless the log's line grid is used.
        // The top line of 142021 has scenery inside it and is missed.
        { Diag + "142021-pickup.png", ["Mesos 6", "Exp 6"] },
        { Diag + "142225-inventory.png", ["Exp 8", "Exp 8"] },
        { Diag + "142251-pickup.png", ["Exp 26"] },
        { Diag + "142401-pickup-unrecognized.png", [] },
    };

    [Theory]
    [MemberData(nameof(PickupSamples))]
    public async Task Reads_pickup_log(string sample, string[] expected)
    {
        var path = Sample(sample);
        if (path is null) return;

        var frame = await LoadAsync(path);
        var parser = new MapleTracker.Core.Parsing.PickupLogParser();
        var lines = await new PickupLogReader(new TextFinder(), parser).ReadAsync(frame, null, DateTimeOffset.UtcNow);
        var events = lines.Select(l => parser.Parse(l.Text)).OfType<MapleTracker.Core.Parsing.PickupEvent>()
            .Select(e => $"{e.Kind} {e.Amount}{(e.ItemName is null ? "" : " " + e.ItemName)}");
        Assert.Equal(expected, events);
    }

    [Fact]
    public async Task Reads_old_gms_pickup_message()
    {
        var path = Sample("samples/user/gms-prebb-exp-messages-800x600.jpg");
        if (path is null) return;
        var frame = await LoadAsync(path);
        var parser = new MapleTracker.Core.Parsing.PickupLogParser();
        var lines = await new PickupLogReader(new TextFinder(), parser).ReadAsync(frame, null, DateTimeOffset.UtcNow);
        Assert.Contains(lines, l => parser.Parse(l.Text) is { Kind: MapleTracker.Core.Parsing.PickupKind.Exp, Amount: 2 });
    }

    private static IEnumerable<TextFinder> OcrEngines() => TextFinder.InstalledLanguages.Select(l => new TextFinder(l));

    private static string? Sample(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) dir = dir.Parent;
        var path = dir is null ? null : Path.Combine(dir.FullName, relative);
        return path is not null && File.Exists(path) ? path : null;
    }
}
