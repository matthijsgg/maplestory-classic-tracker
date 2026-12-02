using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Tests;

public class GameViewTests
{
    [Theory]
    [InlineData(1366, 768, 1366, 768)]   // native sizes are drawn as they are
    [InlineData(1280, 720, 1280, 720)]
    [InlineData(800, 600, 800, 600)]
    [InlineData(1920, 1080, 1366, 768)]  // the game's 1920×1080 mode stretches its 1366×768 picture
    [InlineData(1708, 960, 1366, 768)]   // 1366×768 under a 125% Windows display scale
    [InlineData(1280, 960, 1024, 768)]   // 1024×768 at 125%
    [InlineData(2560, 1600, 2560, 1600)] // unknown shape: left alone
    [InlineData(1000, 700, 1000, 700)]
    public void Drawn_size(int w, int h, int drawnW, int drawnH) =>
        Assert.Equal((drawnW, drawnH), GameView.DrawnSize(w, h));

    [Fact]
    public void Shrinking_a_part_gives_the_same_pixels_as_cutting_from_the_shrunk_whole()
    {
        // The tracker shrinks small copied areas on their own, and cuts areas from a shrunk full copy when it
        // has one; both must give identical pixels, or the change detection sees changes that aren't there.
        var rng = new Random(1);
        var window = new byte[1920 * 1080 * 4];
        rng.NextBytes(window);
        var full = new Frame(1920, 1080, window);
        double sx = 1920 / 1366.0, sy = 1080 / 768.0;
        var shrunk = ImageOps.Shrink(full, 0, 0, sx, sy, 1366, 768);

        foreach (var area in new[] { new PixelRect(722, 735, 146, 15), new PixelRect(0, 0, 37, 11), new PixelRect(1300, 700, 66, 68) })
        {
            var src = PixelRect.FromEdges((int)Math.Floor(area.X * sx), (int)Math.Floor(area.Y * sy),
                Math.Min(1920, (int)Math.Ceiling(area.Right * sx)), Math.Min(1080, (int)Math.Ceiling(area.Bottom * sy)));
            var part = ImageOps.Shrink(full.Crop(src), area.X * sx - src.X, area.Y * sy - src.Y, sx, sy, area.Width, area.Height);
            Assert.Equal(shrunk.Crop(area).Bgra, part.Bgra);
        }
    }

    [Fact]
    public void Shrinking_averages_the_covered_pixels()
    {
        // 3×1 → 2×1 (scale 1.5): left = (p0 + p1/2) / 1.5, right = (p1/2 + p2) / 1.5.
        var src = new Frame(3, 1, [0, 0, 0, 255, 90, 90, 90, 255, 240, 240, 240, 255]);
        var dst = ImageOps.Shrink(src, 0, 0, 1.5, 1, 2, 1);
        Assert.Equal(30, dst.Bgra[0]);
        Assert.Equal(190, dst.Bgra[4]);
    }
}
