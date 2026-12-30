using MapleTracker.Core.Diagnostics;
using MapleTracker.Vision.Diagnostics;
using Xunit.Abstractions;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// Replays the pickup-log recordings in samples/user/recordings/* (git-ignored; made with "Record pickup log" in
/// the tray menu): a fresh reader and tracker over the recorded crops, at the recorded times. Recordings with
/// a truth.json are scored against it and fail when the score drops below the baseline written there.
/// </summary>
public class PickupReplayTests(ITestOutputHelper output)
{
    public static TheoryData<string> Recordings
    {
        get
        {
            var data = new TheoryData<string>();
            var root = SampleRoot() is { } r ? Path.Combine(r, "samples", "user", "recordings") : null;
            if (root is not null && Directory.Exists(root))
                foreach (var dir in Directory.GetDirectories(root).Order())
                    if (File.Exists(Path.Combine(dir, PickupRecorder.ReadsFile)))
                        data.Add(Path.GetFileName(dir));
            if (data.Count == 0) data.Add(""); // none on this machine: one empty case that passes
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Recordings))]
    public async Task Replays_recording(string name)
    {
        if (name.Length == 0) return;
        var dir = Path.Combine(SampleRoot()!, "samples", "user", "recordings", name);
        var result = await PickupReplay.RunAsync(dir);
        var counted = result.Counted;
        output.WriteLine($"{result.Steps.Count} reads, {counted.Count} counted");

        var truthFile = PickupRecorder.LoadTruthFile(dir);
        if (truthFile is null)
        {
            // No truth yet: compare with what was counted live, for information.
            var live = result.Steps.SelectMany(s => s.Record.Counted).Select(PickupScore.ParseDescription)
                .OfType<MapleTracker.Core.Parsing.PickupEvent>().ToList();
            output.WriteLine($"no truth.json; against the live count: {PickupScore.Compare(live, counted)}");
            return;
        }

        var score = PickupScore.Compare(PickupRecorder.LoadTruth(dir)!, counted);
        output.WriteLine(score.ToString());
        if (truthFile.Baseline is { } baseline)
        {
            Assert.True(score.Right >= baseline.Right, $"fewer right than the baseline ({baseline.Right}): {score}");
            Assert.True(score.Extra <= baseline.Extra, $"more extra than the baseline ({baseline.Extra}): {score}");
        }
    }

    [Fact]
    public async Task Records_and_replays_a_frame()
    {
        var sample = SampleRoot() is { } root ? Path.Combine(root, "samples/user/diag-frames/frame-20261201-131117-potion.png") : null;
        if (sample is null || !File.Exists(sample)) return;
        var frame = await Imaging.Frame.LoadAsync(sample);
        var dir = Path.Combine(Path.GetTempPath(), "mt-recording-" + Guid.NewGuid().ToString("N"));
        try
        {
            var start = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
            var recorder = new PickupRecorder(dir, start);
            var reader = new Readers.PickupLogReader(new Ocr.TextFinder(), new MapleTracker.Core.Parsing.PickupLogParser());
            var area = reader.SearchArea(frame.Width, frame.Height, null, start);
            for (var i = 0; i < 2; i++)
                Assert.True(await recorder.AddAsync(start.AddSeconds(i * 0.5), area, frame.Width, frame.Height,
                    frame.Crop(area), [new(-1, "You received EXP (+26)")], i == 0 ? [new(MapleTracker.Core.Parsing.PickupKind.Exp, 26)] : []));
            Assert.Equal(2, recorder.Reads);
            Assert.False(recorder.IsOver(start.AddMinutes(2)));
            Assert.True(recorder.IsOver(start.AddMinutes(4)));

            var reads = PickupRecorder.LoadReads(dir);
            Assert.Equal(["Exp 26"], reads[0].Counted);
            Assert.Equal(area, reads[1].AreaRect);

            // The same screen twice: each message on it counts once.
            var result = await PickupReplay.RunAsync(dir);
            Assert.Equal(["Item 1 Maple Leaf", "Item 1 Green Mushroo", "Mesos 29", "Item 1 Maple Leaf", "Mesos 29", "Exp 26"],
                result.Counted.Select(PickupScore.Describe));

            // Truth names are written as the game shows them: it cuts long names ("Green Mushroo...").
            PickupRecorder.SaveTruthFile(dir, new PickupTruth(["Item 1 Maple Leaf", "Item 1 Green Mushroo", "Mesos 29", "Exp 10", "Item 1 Maple Leaf", "Mesos 29", "Exp 26"]));
            var score = PickupScore.Compare(PickupRecorder.LoadTruth(dir)!, result.Counted);
            Assert.Equal(6, score.Right);
            Assert.Equal(1, score.Missed); // the made-up "Exp 10"
            Assert.Equal(0, score.Extra);
            Assert.Equal(3, score.NamesExact);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Records_every_look_between_reads()
    {
        var crop = new Imaging.Frame(20, 10, new byte[20 * 10 * 4]);
        var area = new Imaging.PixelRect(1155, 448, 20, 10);
        var dir = Path.Combine(Path.GetTempPath(), "mt-recording-" + Guid.NewGuid().ToString("N"));
        try
        {
            var start = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
            var recorder = new PickupRecorder(dir, start);
            Assert.True(await recorder.AddLookAsync(start, area, 1366, 768, crop, blurred: true));
            Assert.True(await recorder.AddAsync(start.AddSeconds(0.1), area, 1366, 768, crop, [new(-1, "You received EXP (+26)")],
                [new(MapleTracker.Core.Parsing.PickupKind.Exp, 26)], blurred: true));
            Assert.True(await recorder.AddLookAsync(start.AddSeconds(0.2), area, 1366, 768, crop, blurred: true));
            Assert.Equal((1, 3), (recorder.Reads, recorder.Looks));

            // In order, the read one pointing at the read's own image, and every image there.
            var looks = PickupRecorder.LoadLooks(dir);
            Assert.Equal([0, 1, 2], looks.Select(l => l.Index));
            Assert.Equal([null, 0, null], looks.Select(l => l.Read));
            Assert.Equal(["looks/00000.png", "00000.png", "looks/00002.png"], looks.Select(l => l.Image));
            Assert.All(looks, l => Assert.True(File.Exists(Path.Combine(dir, l.Image)), l.Image));
            Assert.Equal(area, looks[2].AreaRect);
            Assert.Equal(TimeSpan.FromSeconds(0.2), looks[2].At - looks[0].At);

            // Past the time limit nothing more is kept.
            Assert.False(await recorder.AddLookAsync(start.AddMinutes(4), area, 1366, 768, crop));
            Assert.Equal(3, PickupRecorder.LoadLooks(dir).Count);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_recording_without_looks_has_none()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mt-recording-" + Guid.NewGuid().ToString("N"));
        Assert.Empty(PickupRecorder.LoadLooks(dir));
    }

    private static string? SampleRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) dir = dir.Parent;
        return dir?.FullName;
    }
}
