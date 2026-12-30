using System.Text.Json;
using MapleTracker.Core.Diagnostics;
using MapleTracker.Core.Parsing;
using MapleTracker.Core.Tracking;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Diagnostics;

/// <summary>One read of the pickup log in a recording: reads.jsonl has one per line, its crop is <c>NNNNN.png</c>.</summary>
/// <param name="Area">Where the crop was taken, in the game window: [x, y, width, height].</param>
/// <param name="Counted">What the tracker counted after this read (<see cref="PickupScore.Describe"/>).</param>
/// <param name="Blurred">Whether the crop was averaged down from a stretched window; null in recordings from before this was kept.</param>
public sealed record PickupRecord(
    int Index,
    DateTimeOffset At,
    int[] Area,
    int FrameWidth,
    int FrameHeight,
    List<PickupRecordLine> Lines,
    List<string> Counted,
    bool? Blurred = null)
{
    public PixelRect AreaRect => new(Area[0], Area[1], Area[2], Area[3]);
    public string ImageName => $"{Index:00000}.png";
}

public sealed record PickupRecordLine(int Row, string Text, bool Yellow = false);

/// <summary>
/// One look at the pickup log in a recording: looks.jsonl has one per line, every time the tracker copied the area to see
/// whether it changed (about 10 a second), whether or not it then read it. For measuring how the log moves between reads.
/// </summary>
/// <param name="Image">The copy, relative to the recording folder: <c>looks/NNNNN.png</c>, or the read's own image.</param>
/// <param name="Read">The read this look led to (<see cref="PickupRecord.Index"/>); null when it wasn't read.</param>
public sealed record PickupLook(
    int Index,
    DateTimeOffset At,
    int[] Area,
    int FrameWidth,
    int FrameHeight,
    string Image,
    int? Read = null,
    bool? Blurred = null)
{
    public PixelRect AreaRect => new(Area[0], Area[1], Area[2], Area[3]);
}

/// <summary>
/// Records every read of the pickup log (the crop that was read, and what was read and counted) into a
/// folder, so the reading can be replayed and measured later (<see cref="PickupReplay"/>), and every look at it in
/// between (<see cref="PickupLook"/>). Local files only.
/// Stops by itself after <paramref name="maxDuration"/> or <paramref name="maxBytes"/>.
/// </summary>
public sealed class PickupRecorder(string directory, DateTimeOffset startedAt, TimeSpan? maxDuration = null, long maxBytes = 500_000_000)
{
    public const string ReadsFile = "reads.jsonl";
    public const string LooksFile = "looks.jsonl";
    public const string LooksFolder = "looks";
    public const string TruthFile = "truth.json";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly TimeSpan _maxDuration = maxDuration ?? TimeSpan.FromMinutes(3);
    private long _bytes;

    public string Directory { get; } = directory;
    public int Reads { get; private set; }
    public int Looks { get; private set; }
    public bool Finished { get; private set; }

    /// <summary>Saves one read. Returns false once the recording is finished (time or size limit, or a write error).</summary>
    public async Task<bool> AddAsync(DateTimeOffset at, PixelRect area, int frameWidth, int frameHeight, Frame crop,
        IReadOnlyList<PickupLogLine> lines, IReadOnlyList<PickupEvent> counted, bool? blurred = null)
    {
        if (Finished) return false;
        if (at - startedAt > _maxDuration || _bytes > maxBytes) return Stop();
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var record = new PickupRecord(Reads, at, [area.X, area.Y, area.Width, area.Height], frameWidth, frameHeight,
                lines.Select(l => new PickupRecordLine(l.Row, l.Text, l.Yellow)).ToList(),
                counted.Select(PickupScore.Describe).ToList(), blurred);
            var image = Path.Combine(Directory, record.ImageName);
            await crop.SavePngAsync(image);
            var json = JsonSerializer.Serialize(record, Json) + Environment.NewLine;
            await File.AppendAllTextAsync(Path.Combine(Directory, ReadsFile), json);
            _bytes += new FileInfo(image).Length + json.Length;
            Reads++;
            await AddLookEntryAsync(new PickupLook(Looks, at, record.Area, frameWidth, frameHeight, record.ImageName, record.Index, blurred));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Stop();
        }
    }

    /// <summary>
    /// Saves one look that wasn't read (a read is saved as a look by <see cref="AddAsync"/>). Returns false once the
    /// recording is finished.
    /// </summary>
    public async Task<bool> AddLookAsync(DateTimeOffset at, PixelRect area, int frameWidth, int frameHeight, Frame crop, bool? blurred = null)
    {
        if (Finished) return false;
        if (at - startedAt > _maxDuration || _bytes > maxBytes) return Stop();
        try
        {
            var name = $"{LooksFolder}/{Looks:00000}.png";
            var image = Path.Combine(Directory, LooksFolder, $"{Looks:00000}.png");
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(image)!);
            await crop.SavePngAsync(image);
            _bytes += new FileInfo(image).Length;
            await AddLookEntryAsync(new PickupLook(Looks, at, [area.X, area.Y, area.Width, area.Height], frameWidth, frameHeight, name, null, blurred));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Stop();
        }
    }

    private async Task AddLookEntryAsync(PickupLook look)
    {
        var json = JsonSerializer.Serialize(look, Json) + Environment.NewLine;
        await File.AppendAllTextAsync(Path.Combine(Directory, LooksFile), json);
        _bytes += json.Length;
        Looks++;
    }

    /// <summary>Past its time limit (also when no reads come in, e.g. while the game is in the background).</summary>
    public bool IsOver(DateTimeOffset now) => Finished || now - startedAt > _maxDuration;

    private int _reported;

    /// <summary>True the first time only: whoever notices the end first reports it.</summary>
    public bool MarkReported() => Interlocked.Exchange(ref _reported, 1) == 0;

    public bool Stop()
    {
        Finished = true;
        return false;
    }

    public static IReadOnlyList<PickupRecord> LoadReads(string directory) =>
        File.ReadLines(Path.Combine(directory, ReadsFile)).Where(l => l.Trim().Length > 0)
            .Select(l => JsonSerializer.Deserialize<PickupRecord>(l, Json)!).ToList();

    /// <summary>looks.jsonl; empty for recordings made before looks were kept.</summary>
    public static IReadOnlyList<PickupLook> LoadLooks(string directory)
    {
        var path = Path.Combine(directory, LooksFile);
        return File.Exists(path)
            ? File.ReadLines(path).Where(l => l.Trim().Length > 0).Select(l => JsonSerializer.Deserialize<PickupLook>(l, Json)!).ToList()
            : [];
    }

    /// <summary>truth.json: the messages that really appeared, in order, as <see cref="PickupScore.Describe"/> writes them.</summary>
    public static IReadOnlyList<PickupEvent>? LoadTruth(string directory)
    {
        var path = Path.Combine(directory, TruthFile);
        if (!File.Exists(path)) return null;
        var truth = JsonSerializer.Deserialize<PickupTruth>(File.ReadAllText(path), Json)!;
        return truth.Messages.Select(m => PickupScore.ParseDescription(m)
                                          ?? throw new FormatException($"{path}: not a message: '{m}'")).ToList();
    }

    public static PickupTruth? LoadTruthFile(string directory)
    {
        var path = Path.Combine(directory, TruthFile);
        return File.Exists(path) ? JsonSerializer.Deserialize<PickupTruth>(File.ReadAllText(path), Json) : null;
    }

    public static void SaveTruthFile(string directory, PickupTruth truth) =>
        File.WriteAllText(Path.Combine(directory, TruthFile),
            JsonSerializer.Serialize(truth, new JsonSerializerOptions(Json) { WriteIndented = true }));
}

/// <summary>
/// truth.json. <see cref="Baseline"/> is the score the replay reached when the truth was written: the replay
/// test fails when a change makes it worse.
/// </summary>
public sealed record PickupTruth(List<string> Messages, PickupBaseline? Baseline = null, string? Note = null);

public sealed record PickupBaseline(int Right, int Extra);

/// <summary>
/// Runs a fresh <see cref="PickupLogReader"/> and <see cref="PickupLogTracker"/> over a recording, read by
/// read, at the recorded times: what the tracker would count now from the same screen.
/// </summary>
public static class PickupReplay
{
    /// <param name="Grid">The grid phase the rows are on: row r has its top at window y = r × LinePitch + Grid.</param>
    public sealed record Step(PickupRecord Record, Frame? Crop, int Grid, IReadOnlyList<PickupLogLine> Lines,
        IReadOnlyList<PickupEvent> Counted)
    {
        /// <summary>Top of a row in <see cref="Crop"/>.</summary>
        public int RowTop(int row) => row * Glyphs.ShadowTextLines.LinePitch + Grid - Record.Area[1];
    }

    /// <param name="AtEnd">Messages still on screen when the recording ended, counted as if they faded out then.</param>
    public sealed record Result(IReadOnlyList<Step> Steps, IReadOnlyList<PickupEvent> AtEnd)
    {
        public IReadOnlyList<PickupEvent> Counted => Steps.SelectMany(s => s.Counted).Concat(AtEnd).ToList();
    }

    /// <param name="keepCrops">Keep each step's crop (for drawing them); otherwise <see cref="Step.Crop"/> is null.</param>
    /// <param name="font">The glyph reader to replay with; the app's pickup font when null.</param>
    /// <param name="stretch">How the recorded game stretched its picture ; null when it didn't. Not used for reads
    /// recorded as the game's own pixels (<see cref="PickupRecord.Blurred"/> false).</param>
    /// <param name="itemNames">The item names to read item lines' names as (<see cref="PickupLogReader.ItemNames"/>).</param>
    public static async Task<Result> RunAsync(string directory, PickupPatterns? patterns = null,
        Ocr.TextFinder? ocr = null, bool keepCrops = false, GlyphClassifier? font = null, StretchModel? stretch = null, IReadOnlyDictionary<string, IReadOnlyCollection<string>>? itemNames = null)
    {
        var parser = new PickupLogParser(patterns);
        var reader = new PickupLogReader(ocr ?? new Ocr.TextFinder(), parser, font) { Stretch = stretch, ItemNames = () => itemNames };
        var reads = PickupRecorder.LoadReads(directory);
        var time = new ManualTime(reads.Count > 0 ? reads[0].At : DateTimeOffset.UnixEpoch);
        var tracker = new PickupLogTracker(parser, time);
        var steps = new List<Step>();
        foreach (var r in reads)
        {
            var path = Path.Combine(directory, r.ImageName);
            if (!File.Exists(path)) continue;
            time.Now = r.At;
            reader.Stretch = r.Blurred == false ? null : stretch;
            var crop = await Frame.LoadAsync(path);
            var lines = await reader.ReadAreaAsync(crop, r.AreaRect, r.FrameWidth, r.FrameHeight, r.At);
            var grid = reader.GridPhase ?? Glyphs.ShadowTextLines.DefaultGridPhase(r.FrameHeight);
            steps.Add(new Step(r, keepCrops ? crop : null, grid, lines, tracker.Feed(lines)));
        }

        // Let what is left fade out: empty reads, long enough for the tracker to count the lines as gone.
        var atEnd = new List<PickupEvent>();
        for (var k = 1; k <= 4; k++)
        {
            time.Now += TimeSpan.FromSeconds(0.5);
            atEnd.AddRange(tracker.Feed([]));
        }
        return new Result(steps, atEnd);
    }

    private sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
