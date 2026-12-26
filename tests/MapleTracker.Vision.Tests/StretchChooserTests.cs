using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Tests;

/// <summary>When the tracker solves a stretched window back, and when it stays with averaging it down.</summary>
public class StretchChooserTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private static readonly Lazy<Frame> Bilinear = new(() => Unstretch.Stretch(UnstretchTests.Picture(1366, 768), 1920, 1080));
    private static readonly Lazy<Frame> Bicubic = new(() => UnstretchTests.StretchBicubic(UnstretchTests.Picture(1366, 768), 1920, 1080));
    private static readonly Lazy<Frame> Black = new(() => new Frame(1920, 1080, new byte[1920 * 1080 * 4]));

    private static PixelRect Client(Frame f) => new(0, 0, f.Width, f.Height);

    /// <summary>One check a second; true when the choice changed at some point.</summary>
    private static bool Watch(StretchChooser chooser, Frame window, int from, int seconds) =>
        Enumerable.Range(from, seconds).Count(s => chooser.Update(Client(window), Start.AddSeconds(s), window.Crop)) > 0;

    [Fact]
    public void A_bilinear_stretch_is_solved_after_three_checks_that_agree()
    {
        var chooser = new StretchChooser();
        Assert.False(Watch(chooser, Bilinear.Value, 0, 2));
        Assert.Equal(GameView.For(Client(Bilinear.Value)), chooser.View(Client(Bilinear.Value))); // still today's path
        Assert.Contains("deciding", chooser.Describe());
        Assert.True(chooser.Update(Client(Bilinear.Value), Start.AddSeconds(2), Bilinear.Value.Crop));

        var view = chooser.View(Client(Bilinear.Value));
        Assert.Equal((1366, 768, true), (view.Width, view.Height, view.Solved));
        Assert.Null(view.Blur); // the readers' normal mode
        Assert.StartsWith("solved, 1366x768 left 0.", chooser.Describe());
    }

    [Fact]
    public void A_bicubic_stretch_stays_on_the_old_path()
    {
        var chooser = new StretchChooser();
        Assert.False(Watch(chooser, Bicubic.Value, 0, 20));
        var view = chooser.View(Client(Bicubic.Value));
        Assert.Equal((1366, 768, false), (view.Width, view.Height, view.Solved));
        Assert.NotNull(view.Blur);
        Assert.StartsWith("averaged, 1366x768 left ", chooser.Describe());

        // And that path is what it was: the same pixels as averaging the window down.
        var area = new PixelRect(700, 700, 200, 60);
        Assert.Equal(GameView.ShrinkWindowFrame(Bicubic.Value).Crop(area).Bgra, view.Capture(area, Bicubic.Value.Crop)!.Bgra);
    }

    [Fact]
    public void Another_window_over_part_of_the_status_bar_does_not_decide()
    {
        var covered = Bilinear.Value.Crop(Client(Bilinear.Value));
        for (var y = 1040; y < 1080; y++)
            Array.Fill(covered.Bgra, (byte)255, (y * 1920 + 500) * 4, 200 * 4);
        Assert.True(Watch(new StretchChooser(), covered, 0, 5));
    }

    [Fact]
    public void A_loading_screen_and_a_single_odd_check_change_nothing()
    {
        var chooser = new StretchChooser();
        Watch(chooser, Black.Value, 0, 10);
        Assert.False(chooser.View(Client(Black.Value)).Solved);
        Assert.True(Watch(chooser, Bilinear.Value, 10, 5));
        Assert.False(Watch(chooser, Black.Value, 15, 20));
        Assert.False(Watch(chooser, Bicubic.Value, 35, 2)); // at most two checks
        Assert.False(Watch(chooser, Bilinear.Value, 37, 20));
        Assert.True(chooser.View(Client(Bilinear.Value)).Solved);
        Assert.True(Watch(chooser, Bicubic.Value, 57, 20)); // the filter was switched on
        Assert.False(chooser.View(Client(Bicubic.Value)).Solved);
    }

    [Fact]
    public void A_resized_window_starts_over()
    {
        var chooser = new StretchChooser();
        Watch(chooser, Bilinear.Value, 0, 5);
        Assert.True(chooser.View(Client(Bilinear.Value)).Solved);
        Assert.False(chooser.View(new PixelRect(0, 0, 2560, 1440)).Solved);
        var small = UnstretchTests.Picture(1366, 768);
        Assert.False(Watch(chooser, small, 5, 5));
        Assert.Equal(new GameView(Client(small), 1366, 768), chooser.View(Client(small)));
        Assert.Null(chooser.Describe());
    }

    [Fact]
    public void An_unknown_shape_is_used_only_when_the_picture_proves_it()
    {
        var stretched = Unstretch.Stretch(UnstretchTests.Picture(1228, 768), 1920, 1200);
        var chooser = new StretchChooser();
        Assert.Equal((1920, 1200), (chooser.View(Client(stretched)).Width, chooser.View(Client(stretched)).Height));
        Assert.True(Watch(chooser, stretched, 0, 5));
        var view = chooser.View(Client(stretched));
        Assert.Equal((1228, 768, true), (view.Width, view.Height, view.Solved));

        // 2560×1600 drawn at its own size: left alone, as it was.
        var own = UnstretchTests.Picture(2560, 1600);
        Assert.False(Watch(chooser, own, 5, 5));
        Assert.Equal(new GameView(Client(own), 2560, 1600), chooser.View(Client(own)));
        Assert.StartsWith("as is, 1228x768 left ", chooser.Describe());
    }

    public static TheoryData<int, int, string> Sizes => new()
    {
        { 1366, 768, "" }, { 1280, 720, "" }, { 1024, 768, "" }, { 800, 600, "" }, { 1000, 700, "" },
        { 1920, 1080, "1366x768" }, { 1708, 960, "1366x768" }, { 1280, 960, "1024x768" }, { 1854, 1043, "1366x768" },
        { 1920, 1200, "1228x768" }, { 2560, 1600, "1228x768" }, { 2560, 1440, "1366x768" }, { 5120, 2880, "1366x768" },
        { 1367, 769, "" }, // hardly stretched: anything would seem to fit
    };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Pictures_tried(int w, int h, string expected) =>
        Assert.Equal(expected, string.Join(" ", StretchChooser.Candidates(w, h).Select(c => $"{c.Width}x{c.Height}")));

    [Theory]
    [InlineData(8, 31, 8)] // a window's borders and title bar
    [InlineData(1, 31, 1)]
    public void The_game_area_is_found_in_a_screenshot_with_a_title_bar(int left, int top, int bottom)
    {
        var window = Bilinear.Value;
        int w = window.Width + 2 * left, h = window.Height + top + bottom;
        var px = Enumerable.Repeat((byte)240, w * h * 4).ToArray();
        for (var y = 0; y < window.Height; y++)
            Buffer.BlockCopy(window.Bgra, y * window.Width * 4, px, ((y + top) * w + left) * 4, window.Width * 4);
        Assert.Equal((left, top), StretchChooser.FindClient(new Frame(w, h, px), 1920, 1080, 1366, 768));
        Assert.Null(StretchChooser.FindClient(new Frame(w, h, Enumerable.Repeat((byte)9, w * h * 4).ToArray()), 1920, 1080, 1366, 768));
    }
}
