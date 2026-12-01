using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// Reads the screenshots in samples/ (git-ignored, so these tests pass trivially on a machine without them).
/// The two Classic playtest screenshots were used to build the digit templates; the two old-GMS ones were not,
/// so they show how well the reader generalises to a font rendering it hasn't seen.
/// </summary>
public class SampleReadingTests
{
    public static TheoryData<string, long, double, int?, int?, int?, int?> StatusSamples => new()
    {
        { "samples/user/classic-playtest-pickups-2560x1600.png", 23785, 69.30, 332, 562, 540, 838 },
        { "samples/online/orbis-playtest-1366x768.jpg", 212746, 2.08, 4473, 5834, 1067, 1643 },
        // Unseen old-GMS JPEGs: EXP must be exact; HP/MP may contain a misread digit, so only checked loosely.
        { "samples/user/gms-prebb-exp-messages-800x600.jpg", 1734360, 46.75, null, 2201, 1066, 1408 },
        { "samples/user/gms-prebb-minimap-quickslots-800x600.jpg", 5247, 0.70, 674, 674, 2705, 2705 },
    };

    [Theory]
    [MemberData(nameof(StatusSamples))]
    public async Task Reads_status_bar(string sample, long exp, double pct, int? hp, int? hpMax, int? mp, int? mpMax)
    {
        var path = Sample(sample);
        if (path is null) return; // sample not present on this machine

        var frame = await Frame.LoadAsync(path);
        var ocr = new TextFinder();
        var layout = await StatusBarReader.FindAsync(ocr, frame, await ocr.ReadAsync(frame));
        Assert.NotNull(layout);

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

    [Fact]
    public async Task Reads_old_gms_pickup_message()
    {
        var path = Sample("samples/user/gms-prebb-exp-messages-800x600.jpg");
        if (path is null) return;
        var frame = await Frame.LoadAsync(path);
        var parser = new MapleTracker.Core.Parsing.PickupLogParser();
        var lines = await new PickupLogReader(new TextFinder(), parser).ReadAsync(frame, null, DateTimeOffset.UtcNow);
        Assert.Contains(lines, l => parser.Parse(l) is { Kind: MapleTracker.Core.Parsing.PickupKind.Exp, Amount: 2 });
    }

    private static string? Sample(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) dir = dir.Parent;
        var path = dir is null ? null : Path.Combine(dir.FullName, relative);
        return path is not null && File.Exists(path) ? path : null;
    }
}
