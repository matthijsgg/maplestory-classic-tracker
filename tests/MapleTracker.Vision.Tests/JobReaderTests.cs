using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// The job in the status bar: the line above the character's name, right of the level boxes, read by Windows OCR and matched to the
/// job names (CONTRACT §7). All drawn: made-up names in the pickup log's font, on the drawn status bar.
/// </summary>
public class JobReaderTests
{
    private const string Name = "Synthname";
    private static readonly PickupTypeface Face = PickupTypeface.Embedded()!;
    private static readonly TextFinder Ocr = new();

    /// <summary>The drawn game window (1366×768) with <paramref name="job"/> (none: null) above <paramref name="name"/>, and the layout.</summary>
    private static (Frame Frame, StatusBarLayout Layout) StatusBar(string? job, string name = Name, string level = "39", bool stretched = false)
    {
        var f = GameScreen.Window(1366, 768, GameScreen.Shown.Ideal1x, new GameScreen.Scene(Level: level));
        int left = 1366 / 2 - 512, bottom = 768;
        if (job is not null) Text(f, job, left + 186, bottom - 36);
        Text(f, name, left + 186, bottom - 21);
        if (stretched) f = GameView.ShrinkWindowFrame(Unstretch.Stretch(f, 1920, 1080));
        var layout = new StatusBarLayout(null, null, new PixelRect(left + 550, bottom - 20, 120, 16), new PixelRect(left + 550, bottom - 20, 120, 16),
            Level: PixelRect.FromEdges(left + 110, bottom - 38, left + 330, bottom - 1));
        return (f, layout);
    }

    [Theory]
    [InlineData("Fighter", "fighter")]
    [InlineData("Swordsman", "swordsman")]
    [InlineData("Spearman", "spearman")]
    [InlineData("Page", "page")]
    [InlineData("Magician", "magician")]
    [InlineData("Cleric", "cleric")]
    [InlineData("Hunter", "hunter")]
    [InlineData("Crossbowman", "crossbowman")]
    [InlineData("Assassin", "assassin")]
    [InlineData("Hermit", "hermit")]
    [InlineData("White Knight", "white-knight")]
    [InlineData("Chief Bandit", "chief-bandit")]
    public async Task Reads_the_job_above_the_name(string job, string key)
    {
        var (frame, layout) = StatusBar(job);
        var reading = await JobReader.ReadAsync(Ocr, frame, layout);
        Assert.True(reading.Key == key, $"{reading} from \"{reading.Text}\"");
    }

    [Fact]
    public async Task Reads_it_in_the_stretched_1920x1080_window()
    {
        var (frame, layout) = StatusBar("Fighter", stretched: true);
        var reading = await JobReader.ReadAsync(Ocr, frame, layout);
        Assert.True(reading.Key == "fighter", $"{reading} from \"{reading.Text}\"");
    }

    [Fact]
    public async Task Text_that_is_no_job_is_no_job()
    {
        var (frame, layout) = StatusBar("Gardener");
        var reading = await JobReader.ReadAsync(Ocr, frame, layout);
        Assert.Null(reading.Key);
        Assert.Equal("not a job's name", reading.Why);
    }

    [Fact]
    public async Task Without_a_job_line_there_is_no_job()
    {
        var (frame, layout) = StatusBar(null);
        var reading = await JobReader.ReadAsync(Ocr, frame, layout);
        Assert.Null(reading.Key);
        Assert.Contains("lines", reading.Why);
        Assert.Equal("", reading.Text);
        Assert.Null(JobReader.Find(frame, layout with { Level = null }));
    }

    [Fact]
    public async Task The_name_is_never_what_is_read()
    {
        // A character named like a job: the job's line is read, the name's isn't.
        var (frame, layout) = StatusBar("Fighter", name: "Hunter");
        var reading = await JobReader.ReadAsync(Ocr, frame, layout);
        Assert.Equal("fighter", reading.Key);
        Assert.DoesNotContain("Hunter", reading.Text);

        var line = JobReader.Find(frame, layout)!;
        var name = CharacterNameReader.Read(frame, layout)!;
        Assert.True(line.Area.Bottom <= name.Area.Y + 1, $"{line.Area} is above {name.Area}");
    }

    [Fact]
    public void The_name_reader_still_finds_the_name_under_the_job()
    {
        // "F" over "H": two stems one above the other are no light line ending the box.
        var (frame, layout) = StatusBar("Fighter", name: "Hsynthname");
        Assert.NotNull(CharacterNameReader.Read(frame, layout));
        Assert.NotNull(JobReader.Find(frame, layout));
    }

    [Fact]
    public async Task A_line_read_twice_is_known_by_its_picture_after()
    {
        var watch = new JobWatch(Ocr);
        var reads = new List<JobReading>();
        watch.Read += (_, r) => reads.Add(r);
        var (frame, layout) = StatusBar("Fighter");
        var character = CharacterNameReader.Read(frame, layout)!.Fingerprint;
        var t = new DateTimeOffset(2026, 12, 30, 20, 0, 0, TimeSpan.Zero);

        await watch.LookAsync(frame, layout, character, 39, t);
        await watch.LookAsync(frame, layout, character, 39, t.AddSeconds(1)); // too soon: not looked at
        await watch.LookAsync(frame, layout, character, 39, t.AddSeconds(3));
        Assert.Equal(2, watch.OcrReads);
        for (var s = 6; s <= 60; s += 3) await watch.LookAsync(frame, layout, character, 39, t.AddSeconds(s));
        Assert.Equal(2, watch.OcrReads); // known by its picture: no more OCR
        Assert.All(reads, r => Assert.Equal("fighter", r.Key));
        Assert.Equal("", reads[^1].Text);
        Assert.Contains("known by its picture", watch.State);

        // A level-up and a job advancement: the new line is read again soon.
        var (advanced, _) = StatusBar("Crusader", level: "70");
        await watch.LookAsync(advanced, layout, character, 70, t.AddSeconds(63));
        Assert.Equal(3, watch.OcrReads);
        Assert.Equal("crusader", reads[^1].Key);
        await watch.LookAsync(advanced, layout, character, 70, t.AddSeconds(66));
        await watch.LookAsync(advanced, layout, character, 70, t.AddSeconds(69));
        Assert.Equal(4, watch.OcrReads);

        // Without a character in the status bar, nothing is read.
        var none = new JobWatch(Ocr);
        await none.LookAsync(frame, layout, null, 39, t);
        Assert.Equal(0, none.OcrReads);
    }

    [Fact]
    public async Task An_unknown_line_is_read_rarely()
    {
        var watch = new JobWatch(Ocr);
        var (frame, layout) = StatusBar("Gardener");
        var character = CharacterNameReader.Read(frame, layout)!.Fingerprint;
        var t = new DateTimeOffset(2026, 12, 30, 20, 0, 0, TimeSpan.Zero);
        for (var s = 0; s < 110; s += 3) await watch.LookAsync(frame, layout, character, 39, t.AddSeconds(s));
        Assert.Equal(4, watch.OcrReads); // the reads at the start, then none until two minutes have passed
        await watch.LookAsync(frame, layout, character, 39, t.AddMinutes(3));
        Assert.Equal(5, watch.OcrReads);
    }

    private static void Text(Frame f, string text, int x, int y)
    {
        foreach (var (px, py) in Face.Ink(text))
        {
            var i = ((y + py) * f.Width + x + px) * 4;
            f.Bgra[i] = f.Bgra[i + 1] = f.Bgra[i + 2] = 255;
        }
    }
}
