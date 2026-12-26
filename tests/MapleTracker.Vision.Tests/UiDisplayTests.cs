using MapleTracker.Core.Parsing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;
using static MapleTracker.Vision.Tests.GameScreen;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// The display settings told apart (UI Size Default and Ideal, the display filter) and read. All windows are drawn
/// (<see cref="GameScreen"/>): no real "Ideal" window has been seen yet.
/// </summary>
public class UiDisplayTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    private static PixelRect Client(Frame f) => new(0, 0, f.Width, f.Height);

    private static UiLook Look(Frame f) => UiLook.At(f.Width, f.Height, StretchChooser.Candidates(f.Width, f.Height), f.Crop);

    /// <summary>One check a second; how often the way the window is captured changed.</summary>
    private static int Watch(StretchChooser chooser, Frame window, int from, int seconds) =>
        Enumerable.Range(from, seconds).Count(s => chooser.Update(Client(window), Start.AddSeconds(s), window.Crop));

    private static UiDisplay Expected(Shown shown) => shown switch
    {
        Shown.Stretched => UiDisplay.Stretched,
        Shown.Ideal1x => UiDisplay.Ideal1x,
        Shown.Ideal2x => UiDisplay.Ideal2x,
        Shown.Filtered => UiDisplay.Filtered,
        _ => UiDisplay.Unknown,
    };

    public static TheoryData<int, int> Sizes => new() { { 1920, 1080 }, { 1920, 1200 }, { 2560, 1440 }, { 2560, 1600 }, { 3840, 2160 } };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Every_setting_is_recognised(int w, int h)
    {
        foreach (var shown in Enum.GetValues<Shown>())
        foreach (var scene in new[] { new Scene(), new Scene(Level: "8", Bright: true), new Scene(Level: "102", Seed: 5) }.Take(w > 2560 ? 1 : 3)) // large windows take long to draw
        {
            var look = Look(Window(w, h, shown, scene));
            Assert.True(look.Display == Expected(shown), $"{shown}, level {scene.Level}: {look.Display}, {look}");
        }
    }

    [Theory]
    [InlineData(Shown.Ideal1x, 1920, 1080, 1920, 1080, false)]
    [InlineData(Shown.Ideal1x, 2560, 1440, 2560, 1440, false)]
    [InlineData(Shown.Ideal2x, 2560, 1440, 1280, 720, true)]
    [InlineData(Shown.Ideal2x, 2560, 1600, 1280, 800, true)]
    public void Ideal_is_captured_in_the_games_own_pixels(Shown shown, int w, int h, int drawnW, int drawnH, bool doubled)
    {
        var window = Window(w, h, shown);
        var chooser = new StretchChooser();
        // The first check comes to nothing yet, but nothing should be counted from here on.
        Assert.False(chooser.Update(Client(window), Start, window.Crop));
        Assert.True(chooser.Switching);
        Assert.Equal(1, Watch(chooser, window, 1, 60)); // once, and no flapping
        Assert.False(chooser.Switching);

        var view = chooser.View(Client(window));
        Assert.Equal(new GameView(Client(window), drawnW, drawnH, Doubled: doubled), view);
        Assert.Null(view.Blur);
        var picture = Picture(drawnW, drawnH, new Scene());
        var area = new PixelRect(drawnW - 301, drawnH - 203, 300, 200);
        Assert.Equal(picture.Crop(area).Bgra, view.Capture(area, window.Crop)!.Bgra);
        Assert.Equal(picture.Bgra, view.Capture(new PixelRect(0, 0, drawnW, drawnH), window.Crop)!.Bgra);
    }

    [Fact]
    public void The_filter_changes_nothing_about_the_copies()
    {
        var window = Window(1920, 1080, Shown.Filtered);
        var chooser = new StretchChooser();
        Assert.Equal(0, Watch(chooser, window, 0, 20));
        Assert.Equal(UiDisplay.Filtered, chooser.Display);
        Assert.True(chooser.FilterSeen);
        Assert.False(chooser.Switching);
        Assert.Equal(GameView.For(Client(window)), chooser.View(Client(window)));
        Assert.StartsWith("averaged, 1366x768 left ", chooser.Describe());
        Assert.Contains("white", chooser.Describe());
    }

    [Theory]
    [InlineData(1366, 768)]
    [InlineData(1024, 768)]
    [InlineData(1280, 720)]
    public void Windows_drawn_at_their_own_size_are_never_looked_at(int w, int h)
    {
        var chooser = new StretchChooser();
        var client = new PixelRect(0, 0, w, h);
        for (var s = 0; s < 20; s++) Assert.False(chooser.Update(client, Start.AddSeconds(s), _ => throw new InvalidOperationException()));
        Assert.Equal(new GameView(client, w, h), chooser.View(client));
        Assert.Equal(UiDisplay.Native, chooser.Display);
        Assert.False(chooser.Switching);
    }

    [Fact]
    public void Default_is_never_taken_for_switching()
    {
        foreach (var shown in new[] { Shown.Stretched, Shown.Bicubic, Shown.Filtered })
        {
            var window = Window(1920, 1080, shown);
            var chooser = new StretchChooser();
            for (var s = 0; s < 12; s++)
            {
                chooser.Update(Client(window), Start.AddSeconds(s), window.Crop);
                Assert.False(chooser.Switching);
            }
        }
    }

    [Fact]
    public void Reading_goes_on_when_the_status_bar_is_covered_after_one_look_at_another_size()
    {
        var (before, after) = (Window(1920, 1080, Shown.Stretched), Window(1920, 1080, Shown.Ideal1x));
        var chooser = new StretchChooser();
        Watch(chooser, before, 0, 10);
        var s = 10;
        while (!chooser.Switching && s < 20) chooser.Update(Client(after), Start.AddSeconds(++s), after.Crop);
        Assert.True(chooser.Switching);

        var covered = new Frame(1920, 1080, new byte[1920 * 1080 * 4]);
        for (var i = 1; i <= 60; i++)
        {
            chooser.Update(Client(covered), Start.AddSeconds(s + i), covered.Crop);
            if (i > 3) Assert.False(chooser.Switching, $"still not reading after {i} s");
        }
        Assert.Equal(UiDisplay.Stretched, chooser.Display); // as it was
        Watch(chooser, after, s + 61, 10);
        Assert.Equal(UiDisplay.Ideal1x, chooser.Display); // and settled once it shows again
    }

    [Fact]
    public void A_loading_screen_or_a_covered_status_bar_is_no_filter_and_no_ideal()
    {
        foreach (var shown in Enum.GetValues<Shown>())
        {
            var window = Window(1920, 1080, shown);
            foreach (byte grey in new byte[] { 0, 255 })
            {
                var loading = new Frame(1920, 1080, Enumerable.Repeat(grey, 1920 * 1080 * 4).ToArray());
                Assert.Null(Look(loading).Display);
            }
            // A white window over the whole bar, over its labels, over its level.
            foreach (var (from, to) in new[] { (420, 1500), (650, 1130), (560, 700) })
            {
                var covered = window.Crop(Client(window));
                QuickSlotReaderTests.Fill(covered, from, 1000, to - from, 80, 255, 255, 255);
                var seen = Look(covered).Display;
                Assert.True(seen is null or UiDisplay.Unknown || seen == Expected(shown), $"{shown}, white from {from} to {to}: {seen}");
                if (shown != Shown.Filtered) Assert.NotEqual(UiDisplay.Filtered, seen);
            }
        }
        // Ideal at 2×, nearly the Default size at 1440 lines, with a light window over the bar's lower right: once taken for the filter.
        var twice = Window(2560, 1440, Shown.Ideal2x, new Scene(Level: "110", Exp: "7.541[20.93%]", Seed: 19));
        QuickSlotReaderTests.Fill(twice, 1307, 1411, 817, 29, 250, 250, 250);
        Assert.Null(Look(twice).Display);
        // White scenery without any status bar (the cash shop, a cut scene).
        var bright = Window(1920, 1080, Shown.Stretched, new Scene(Bright: true));
        var noBar = new Frame(1920, 1080, bright.Bgra.ToArray());
        for (var y = 1000; y < 1080; y++) Buffer.BlockCopy(bright.Bgra, (y - 900) * 1920 * 4, noBar.Bgra, y * 1920 * 4, 1920 * 4);
        var sharp = Look(Sharpen(noBar, 1080 / 768.0)).Display;
        Assert.True(sharp is null or UiDisplay.Unknown, sharp.ToString());
    }

    [Fact]
    public void What_was_decided_survives_loading_screens_and_follows_the_setting()
    {
        var black = new Frame(2560, 1440, new byte[2560 * 1440 * 4]);
        var chooser = new StretchChooser();
        var at = 0;
        foreach (var shown in new[] { Shown.Ideal2x, Shown.Stretched, Shown.Ideal1x, Shown.Filtered, Shown.Ideal2x })
        {
            var window = Window(2560, 1440, shown);
            Assert.Equal(1, Watch(chooser, window, at, 20));
            Assert.Equal(Expected(shown), chooser.Display);
            Assert.Equal(0, Watch(chooser, black, at + 20, 20));
            Assert.Equal(Expected(shown), chooser.Display);
            Assert.False(chooser.FilterSeen); // not while the status bar isn't there
            at += 40;
        }
    }

    [Fact]
    public async Task The_readers_read_ideal_like_a_window_of_the_games_own_size()
    {
        var scene = new Scene(Level: "39", Count: "150", Log: ["You have gained mesos (+52)", "You received EXP (+18)"],
            Party: [new PartyPanelPainter.Member("Tomba"), new PartyPanelPainter.Member("Mushwarden99")]);
        var own = await Read(Picture(1366, 768, scene), null);
        Assert.Equal(39, own.Level);
        Assert.Equal(150, own.Slot);
        Assert.Equal(["You have gained mesos (+52)", "You received EXP (+18)"], own.Log);
        Assert.Equal(2, own.Names.Count);
        Assert.All(own.Names, n => Assert.StartsWith("pn1:d:", n));

        foreach (var (shown, w, h) in new[] { (Shown.Ideal1x, 1920, 1080), (Shown.Ideal1x, 2560, 1440), (Shown.Ideal2x, 2560, 1440), (Shown.Ideal2x, 2560, 1600) })
        {
            var window = Window(w, h, shown, scene);
            var chooser = new StretchChooser();
            Watch(chooser, window, 0, 5);
            var view = chooser.View(Client(window));
            var read = await Read(view.Capture(new PixelRect(0, 0, view.Width, view.Height), window.Crop)!, view);
            Assert.Equal((own.Level, own.Slot, own.Status), (read.Level, read.Slot, read.Status));
            Assert.Equal(own.Log, read.Log);
            Assert.Equal(own.Names, read.Names); // the same person in every mode
        }

        static async Task<(int? Level, int? Slot, string Status, List<string> Log, List<string?> Names)> Read(Frame f, GameView? view)
        {
            var layout = Layout(f.Width, f.Height);
            var status = new StatusBarReader(GlyphClassifier.LoadDefault()).Read(f, layout);
            var panel = QuickSlotReader.Find(f)!;
            var slot = QuickSlotReader.Read(f.Crop(panel.Bounds), panel).Single().Count;
            var log = await new PickupLogReader(null!, new PickupLogParser(new AppSettings().PickupPatterns)).ReadAsync(f, layout, Start);
            var area = new PixelRect(0, 0, 320, 230);
            var party = PartyPanelReader.Read(f.Crop(area))!;
            var names = new PartyNameReader().Read(f.Crop(area), 0, 0, party, view).Select(n => n.Fingerprint).ToList();
            return (status.Level?.Level, slot, $"{status.RawExp} {status.RawHp} {status.RawMp}", log.Select(l => l.Text).ToList(), names);
        }
    }

    [Theory]
    [InlineData(768, 1080)]
    [InlineData(1080, 768)]
    [InlineData(768, 1440)]
    [InlineData(1200, 720)]
    public async Task The_logs_lines_are_not_counted_again_when_the_picture_changes_size(int before, int after)
    {
        string[] log = ["You have gained mesos (+52)", "You received EXP (+18)", "You have gained mesos (+7)"];
        var time = new Clock();
        var parser = new PickupLogParser(new AppSettings().PickupPatterns);
        var (reader, tracker) = (new PickupLogReader(null!, parser), new PickupLogTracker(parser, time));
        async Task<int> Feed(int height, params string[] lines)
        {
            var frame = Picture(1366, height, new Scene(Log: lines, Count: null));
            time.Now += TimeSpan.FromMilliseconds(250);
            return tracker.Feed(await reader.ReadAsync(frame, Layout(1366, height), time.Now)).Count;
        }

        Assert.Equal(3, await Feed(before, log));
        Assert.Equal(0, await Feed(before, log));
        tracker.Moved(reader.Resized(before, after));
        for (var i = 0; i < 4; i++) Assert.Equal(0, await Feed(after, log));
        Assert.Equal(1, await Feed(after, [.. log, "You received EXP (+40)"])); // and a new one still counts
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = Start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void The_filter_is_mentioned_only_when_reading_really_fails()
    {
        // Everything reads: nothing to say, however long the filter is on.
        var notice = new FilterNotice();
        for (var s = 0; s < 600; s++) Assert.Null(notice.Update(Start.AddSeconds(s), true, 10 + s * 0.01m, logRead: s % 20 == 0));

        // The status bar can't be read.
        notice = new FilterNotice();
        for (var s = 0; s < 20; s++) Assert.Null(notice.Update(Start.AddSeconds(s), true, null, false));
        Assert.Equal(FilterNotice.Text, notice.Update(Start.AddSeconds(20), true, null, false));
        Assert.Null(notice.Update(Start.AddSeconds(21), false, null, false)); // a loading screen
        Assert.Null(notice.Update(Start.AddSeconds(22), true, null, false));

        // EXP rises, and no line of the log is read; standing about says nothing.
        notice = new FilterNotice();
        for (var s = 0; s < 300; s++) Assert.Null(notice.Update(Start.AddSeconds(s), true, 10, false));
        for (var s = 0; s < 4; s++) Assert.Null(notice.Update(Start.AddSeconds(300 + s), true, 11 + s, false));
        Assert.Equal(FilterNotice.Text, notice.Update(Start.AddSeconds(304), true, 15, false));
        Assert.Null(notice.Update(Start.AddSeconds(305), true, 15, logRead: true));

        // The game wasn't in front in between: that time doesn't count.
        notice = new FilterNotice();
        notice.Update(Start, true, null, false);
        Assert.Null(notice.Update(Start.AddMinutes(5), true, null, false));

        // Without the filter: never.
        notice = new FilterNotice();
        for (var s = 0; s < 300; s++) Assert.Null(notice.Update(Start.AddSeconds(s), false, null, false));
    }
}
