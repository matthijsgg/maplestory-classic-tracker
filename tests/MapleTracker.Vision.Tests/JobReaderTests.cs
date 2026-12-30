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

    private static readonly DateTimeOffset T = new(2026, 12, 30, 20, 0, 0, TimeSpan.Zero);

    private static string NameOf(Frame frame, StatusBarLayout layout) => CharacterNameReader.Read(frame, layout)!.Fingerprint;

    private static (JobWatch Watch, List<JobReading> Reads) Watch()
    {
        var watch = new JobWatch(Ocr);
        var reads = new List<JobReading>();
        watch.Read += reads.Add;
        return (watch, reads);
    }

    [Fact]
    public async Task Two_agreeing_reads_make_it_confident_then_only_the_picture_is_compared()
    {
        var (watch, reads) = Watch();
        var (frame, layout) = StatusBar("Fighter");
        var name = NameOf(frame, layout);

        await watch.LookAsync(frame, layout, name, T);
        await watch.LookAsync(frame, layout, name, T.AddSeconds(1)); // too soon
        await watch.LookAsync(frame, layout, name, T.AddSeconds(3));
        Assert.Equal(2, watch.OcrReads);
        Assert.Equal("fighter", watch.JobOf(name));
        Assert.All(reads, r => Assert.Equal(("fighter", name), (r.Key, r.Name)));

        // Twenty-five minutes: a look every 30 seconds, no OCR while the line's picture is unchanged.
        var looks = watch.Looks;
        for (var s = 10; s <= 25 * 60; s += 5) await watch.LookAsync(frame, layout, name, T.AddSeconds(s));
        Assert.Equal(2, watch.OcrReads);
        Assert.InRange(watch.Looks - looks, 48, 51);
        Assert.Contains("unchanged", watch.State);

        // The safety read, at most every 30 minutes.
        await watch.LookAsync(frame, layout, name, T.AddMinutes(31));
        Assert.Equal(3, watch.OcrReads);
        Assert.Equal("fighter", watch.JobOf(name));
    }

    [Fact]
    public async Task A_changed_picture_of_the_line_is_read_again()
    {
        var (watch, reads) = Watch();
        var (frame, layout) = StatusBar("Swordsman", level: "29");
        var name = NameOf(frame, layout);
        await watch.LookAsync(frame, layout, name, T);
        await watch.LookAsync(frame, layout, name, T.AddSeconds(3));
        Assert.Equal("swordsman", watch.JobOf(name));

        // The advancement, some time after reaching level 30: the line looks different, so it is read, twice, and is the new job.
        var (advanced, _) = StatusBar("Fighter", level: "31");
        await watch.LookAsync(advanced, layout, name, T.AddMinutes(10));
        Assert.Equal(3, watch.OcrReads);
        Assert.Null(watch.JobOf(name)); // read once: not confident yet
        await watch.LookAsync(advanced, layout, name, T.AddMinutes(10).AddSeconds(3));
        Assert.Equal(4, watch.OcrReads);
        Assert.Equal("fighter", watch.JobOf(name));
        Assert.Equal(["swordsman", "swordsman", "fighter", "fighter"], reads.Select(r => r.Key));
    }

    [Fact]
    public async Task A_character_switch_reads_the_new_ones_job_and_the_old_one_keeps_its_own()
    {
        var (watch, reads) = Watch();
        var (a, layout) = StatusBar("Fighter", name: "Synthname");
        var (b, _) = StatusBar("Cleric", name: "Otherwisename");
        string nameA = NameOf(a, layout), nameB = NameOf(b, layout);
        Assert.False(StatusName.Same(nameA, nameB));
        var book = new MapleTracker.Core.Characters.CharacterBook(StatusName.Same, Path.GetTempPath());
        book.Seen(nameA, null, T);
        watch.Read += r => book.JobRead(r.Name!, r.Key);

        await watch.LookAsync(a, layout, nameA, T);
        await watch.LookAsync(a, layout, nameA, T.AddSeconds(3));
        Assert.Equal("fighter", book.CurrentJob);

        // Mid-session the player logs in another character: the next frame is looked at at once (no 30-second wait).
        book.Seen(nameB, null, T.AddMinutes(5));
        await watch.LookAsync(b, layout, nameB, T.AddMinutes(5));
        await watch.LookAsync(b, layout, nameB, T.AddMinutes(5).AddSeconds(3));
        Assert.Equal(4, watch.OcrReads);
        Assert.Equal("cleric", book.CurrentJob);
        Assert.Equal("fighter", book.ByFingerprint(nameA)!.Job);
        Assert.Equal(("fighter", "cleric"), (watch.JobOf(nameA), watch.JobOf(nameB)));

        // And back: A's line is the one confident for A, so no OCR.
        await watch.LookAsync(a, layout, nameA, T.AddMinutes(9));
        Assert.Equal(4, watch.OcrReads);
        Assert.All(reads, r => Assert.Equal(r.Key == "fighter" ? nameA : nameB, r.Name));
    }

    [Fact]
    public async Task A_read_whose_frame_shows_another_name_never_lands_on_the_current_one()
    {
        var (watch, reads) = Watch();
        var (a, layout) = StatusBar("Fighter", name: "Synthname");
        var (b, _) = StatusBar("Cleric", name: "Otherwisename");
        string nameA = NameOf(a, layout), nameB = NameOf(b, layout);
        var book = new MapleTracker.Core.Characters.CharacterBook(StatusName.Same, Path.GetTempPath());
        book.Seen(nameB, null, T);
        book.Seen(nameA, null, T); // A is current as far as the app knows
        watch.Read += r => book.JobRead(r.Name!, r.Key);

        // The character watch still says A, but the frames already show B.
        await watch.LookAsync(b, layout, nameA, T);
        await watch.LookAsync(b, layout, nameA, T.AddSeconds(3));
        Assert.All(reads, r => Assert.Equal(nameB, r.Name));
        Assert.Null(book.CurrentJob); // A's job is untouched
        Assert.Equal("cleric", book.ByFingerprint(nameB)!.Job);

        // Two reads under two different names never make a job.
        var (watch2, _) = Watch();
        await watch2.LookAsync(a, layout, nameA, T);
        await watch2.LookAsync(b, layout, nameB, T.AddSeconds(3));
        Assert.Null(watch2.JobOf(nameA));
        Assert.Null(watch2.JobOf(nameB));
    }

    [Fact]
    public async Task Without_a_name_in_the_frame_nothing_is_read()
    {
        var (watch, reads) = Watch();
        var (frame, layout) = StatusBar("Fighter", name: "");
        for (var s = 0; s < 60; s += 3) await watch.LookAsync(frame, layout, "some-name", T.AddSeconds(s));
        Assert.Equal(0, watch.OcrReads);
        Assert.Empty(reads);
    }

    [Fact]
    public async Task An_unknown_line_is_read_rarely()
    {
        var (watch, _) = Watch();
        var (frame, layout) = StatusBar("Gardener");
        var name = NameOf(frame, layout);
        for (var s = 0; s < 240; s += 3) await watch.LookAsync(frame, layout, name, T.AddSeconds(s));
        Assert.Equal(4, watch.OcrReads); // a few tries at the start, then one every five minutes
        await watch.LookAsync(frame, layout, name, T.AddMinutes(6));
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
