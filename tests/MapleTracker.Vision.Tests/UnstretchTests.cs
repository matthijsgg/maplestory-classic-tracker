using System.Diagnostics;
using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Imaging;
using Xunit.Abstractions;

namespace MapleTracker.Vision.Tests;

public class UnstretchTests(ITestOutputHelper output)
{
    /// <summary>
    /// Something like the game: soft scenery, hard-edged boxes, and one-pixel strokes as text has.
    /// </summary>
    internal static Frame Picture(int width, int height, int seed = 1)
    {
        var rng = new Random(seed);
        var px = new byte[width * height * 4];
        void Set(int x, int y, int b, int g, int r)
        {
            if (x < 0 || y < 0 || x >= width || y >= height) return;
            var o = (y * width + x) * 4;
            (px[o], px[o + 1], px[o + 2], px[o + 3]) = ((byte)b, (byte)g, (byte)r, 255);
        }
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            Set(x, y, 128 + (int)(90 * Math.Sin(x / 37.0)), 128 + (int)(90 * Math.Cos(y / 23.0)), (x + y) % 256);
        for (var n = 0; n < width * height / 400; n++)
        {
            int x = rng.Next(width), y = rng.Next(height), w = rng.Next(1, 9), h = rng.Next(1, 9);
            var (b, g, r) = (rng.Next(256), rng.Next(256), rng.Next(256));
            for (var j = 0; j < h; j++)
            for (var i = 0; i < w; i++)
                Set(x + i, y + j, b, g, r);
        }
        for (var n = 0; n < width * height / 300; n++)
        {
            int x = rng.Next(width), y = rng.Next(height), v = rng.Next(2) * 255;
            for (var j = 0; j < 7; j++) Set(x, y + j, v, v, v);
            for (var i = 0; i < 4; i++) Set(x + i, y + 3, v, v, v);
        }
        return new Frame(width, height, px);
    }

    private static Frame Noise(int width, int height)
    {
        var px = new byte[width * height * 4];
        new Random(3).NextBytes(px);
        for (var i = 3; i < px.Length; i += 4) px[i] = 255;
        return new Frame(width, height, px);
    }

    /// <summary>Stretched with a bicubic filter instead, as <see cref="StretchModel"/> has it.</summary>
    internal static Frame StretchBicubic(Frame drawn, int windowWidth, int windowHeight)
    {
        static (int From, double[] W)[] Taps(int window, int source) => Enumerable.Range(0, window).Select(j =>
        {
            var u = (j + 0.5) * source / window - 0.5;
            var from = (int)Math.Floor(u) - 1;
            return (from, Enumerable.Range(from, 4).Select(n =>
            {
                var x = Math.Abs(u - n);
                return x < 1 ? 1.5 * x * x * x - 2.5 * x * x + 1 : x < 2 ? -0.5 * x * x * x + 2.5 * x * x - 4 * x + 2 : 0;
            }).ToArray());
        }).ToArray();
        var (cols, rows) = (Taps(windowWidth, drawn.Width), Taps(windowHeight, drawn.Height));
        var px = new byte[windowWidth * windowHeight * 4];
        for (var y = 0; y < windowHeight; y++)
        for (var x = 0; x < windowWidth; x++)
        for (var k = 0; k < 4; k++)
        {
            double v = 0;
            for (var j = 0; j < 4; j++)
            for (var i = 0; i < 4; i++)
                v += rows[y].W[j] * cols[x].W[i] *
                     drawn.Bgra[(Math.Clamp(rows[y].From + j, 0, drawn.Height - 1) * drawn.Width + Math.Clamp(cols[x].From + i, 0, drawn.Width - 1)) * 4 + k];
            px[(y * windowWidth + x) * 4 + k] = (byte)Math.Clamp(Math.Round(v), 0, 255);
        }
        return new Frame(windowWidth, windowHeight, px);
    }

    private static (int Max, double Mean, double Within1) Compare(Frame a, Frame b)
    {
        Assert.Equal((a.Width, a.Height), (b.Width, b.Height));
        int max = 0, within = 0;
        long sum = 0;
        for (var i = 0; i < a.Bgra.Length; i++)
        {
            var d = Math.Abs(a.Bgra[i] - b.Bgra[i]);
            max = Math.Max(max, d);
            sum += d;
            if (d <= 1) within++;
        }
        return (max, (double)sum / a.Bgra.Length, (double)within / a.Bgra.Length);
    }

    [Theory]
    [InlineData(1366, 768, 1920, 1080)]
    [InlineData(1228, 768, 1920, 1200)]
    [InlineData(1024, 768, 1280, 960)]
    [InlineData(800, 600, 1200, 900)]
    [InlineData(1366, 768, 5120, 2880)]
    public void The_drawn_picture_comes_back(int w, int h, int windowW, int windowH)
    {
        foreach (var drawn in new[] { Picture(w, h), Noise(w, h) })
        {
            var (max, mean, within) = Compare(drawn, Unstretch.Recover(Unstretch.Stretch(drawn, windowW, windowH), w, h));
            output.WriteLine($"{w}x{h} -> {windowW}x{windowH}: max {max}, mean {mean:0.000}, within 1: {within:P3}");
            // The window holds whole levels, and solving can add up a few of those roundings: at worst one value in 10,000 is 2 off.
            Assert.True(max <= 2 && within > 0.9995, $"max {max}, within 1: {within:P4}");
        }
    }

    [Theory]
    [InlineData(1366, 768, 1920, 1080)]
    [InlineData(1228, 768, 1920, 1200)]
    [InlineData(1024, 768, 1280, 960)]
    [InlineData(800, 600, 1200, 900)]
    public void A_part_equals_the_same_part_of_the_whole(int w, int h, int windowW, int windowH)
    {
        // Any window: random pixels are no stretched picture at all, the hardest case for the cut-off neighbours.
        foreach (var window in new[] { Unstretch.Stretch(Picture(w, h), windowW, windowH), Noise(windowW, windowH) })
        {
            var view = new GameView(new PixelRect(0, 0, windowW, windowH), w, h, Solved: true);
            var whole = view.Capture(new PixelRect(0, 0, w, h), window.Crop)!;
            foreach (var area in new[]
                     {
                         new PixelRect(w / 2, h - 33, 146, 15), new PixelRect(0, 0, 37, 11), new PixelRect(w - 66, h - 68, 66, 68),
                         new PixelRect(w / 3, h / 3, 1, 1), new PixelRect(w - 300, h - 400, 300, 340),
                     })
            {
                var part = view.Capture(area, window.Crop)!;
                Assert.True(Compare(whole.Crop(area), part).Max <= 1);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(77)]
    [InlineData(255)]
    public void A_flat_picture_stays_flat_and_proves_nothing(byte level)
    {
        var px = Enumerable.Repeat(level, 1920 * 1080 * 4).ToArray();
        var window = new Frame(1920, 1080, px);
        Assert.All(Unstretch.Recover(window, 1366, 768).Bgra.Where((_, i) => i % 4 != 3), v => Assert.Equal(level, v));
        Assert.Null(Fit(window, 1366, 768).Fits);
    }

    private static StretchFit Fit(Frame window, int w, int h) =>
        StretchChooser.Measure(window.Width, window.Height, [(w, h)], window.Crop).Single().Fit;

    [Theory]
    [InlineData(1366, 768, 1920, 1080)]
    [InlineData(1228, 768, 1920, 1200)]
    [InlineData(1024, 768, 1280, 960)]
    public void The_residual_tells_a_bilinear_stretch_from_others(int w, int h, int windowW, int windowH)
    {
        var drawn = Picture(w, h);
        var bilinear = Fit(Unstretch.Stretch(drawn, windowW, windowH), w, h);
        var bicubic = Fit(StretchBicubic(drawn, windowW, windowH), w, h);
        var unstretched = Fit(Picture(windowW, windowH), w, h);
        output.WriteLine($"{w}x{h} -> {windowW}x{windowH}: bilinear {bilinear}, bicubic {bicubic}, not stretched {unstretched}");
        Assert.True(bilinear.Worst < 0.4);
        Assert.True(bilinear.Fits);
        Assert.False(bicubic.Fits);
        Assert.False(unstretched.Fits);
    }

    [Fact]
    public void Status_text_reads_the_same_as_unstretched_with_the_normal_readers()
    {
        var strip = StatusText.Draw(out var layout, out var expected);
        // In the picture where the bar is, so that its pixels fall on the window's grid as they really do.
        var drawn = Picture(1366, 768);
        for (var y = 0; y < strip.Height; y++)
            Buffer.BlockCopy(strip.Bgra, y * strip.Width * 4, drawn.Bgra, ((735 + y) * 1366 + 454) * 4, strip.Width * 4);
        var view = new GameView(new PixelRect(0, 0, 1920, 1080), 1366, 768, Solved: true);
        var copy = view.Capture(new PixelRect(454, 735, strip.Width, strip.Height), Unstretch.Stretch(drawn, 1920, 1080).Crop)!;
        Assert.Null(view.Blur);

        var reader = new Readers.StatusBarReader(Glyphs.GlyphClassifier.LoadDefault());
        var original = reader.Read(strip, layout);
        Assert.Equal(expected, original.RawExp);
        Assert.Equal(original, reader.Read(copy, layout));
    }

    [Fact]
    public void The_pickup_area_takes_a_few_milliseconds()
    {
        var window = Unstretch.Stretch(Picture(1366, 768), 1920, 1080);
        var area = new Readers.PickupLogReader(null!, new Core.Parsing.PickupLogParser()).SearchArea(1366, 768, null, DateTimeOffset.UnixEpoch);
        double Time(int runs, Action what)
        {
            var best = double.MaxValue;
            for (var k = 0; k < runs; k++)
            {
                var sw = Stopwatch.StartNew();
                what();
                best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
            }
            return best;
        }
        var copy = window.Crop(Unstretch.Source(area, 1920, 1080, 1366, 768));
        var part = Time(60, () => Unstretch.Recover(copy, area, 1920, 1080, 1366, 768));
        var whole = Time(20, () => Unstretch.Recover(window, 1366, 768));
        var measure = Time(20, () => Fit(window, 1366, 768));
        var shrink = Time(20, () => ImageOps.Shrink(copy, 0, 0, 1920 / 1366.0, 1080 / 768.0, area.Width, area.Height));
        output.WriteLine($"pickup area {area.Width}x{area.Height}: {part:0.00} ms (averaging {shrink:0.00}); whole {whole:0.0} ms; measuring {measure:0.0} ms");
        Assert.True(part < 50, $"{part:0.0} ms"); // 4 to 5 in a release build when this was written; generous for a slow, busy machine
    }
}

/// <summary>A status bar as the game draws it unstretched: white pixel digits 7 high, lime brackets, on dark grey.</summary>
internal static class StatusText
{
    internal static readonly Dictionary<char, string[]> Font = new()
    {
        ['0'] = [".###.", "#...#", "#...#", "#...#", "#...#", "#...#", ".###."],
        ['1'] = [".#", "##", ".#", ".#", ".#", ".#", ".#"],
        ['2'] = [".###.", "#...#", "....#", "...#.", "..#..", ".#...", "#####"],
        ['3'] = [".###.", "#...#", "....#", "..##.", "....#", "#...#", ".###."],
        ['4'] = ["...#.", "..##.", ".#.#.", "#..#.", "#####", "...#.", "...#."],
        ['5'] = ["#####", "#....", "####.", "....#", "....#", "#...#", ".###."],
        ['6'] = [".###.", "#...#", "#....", "####.", "#...#", "#...#", ".###."],
        ['7'] = ["#####", "....#", "...#.", "...#.", "..#..", "..#..", "..#.."],
        ['8'] = [".###.", "#...#", "#...#", ".###.", "#...#", "#...#", ".###."],
        ['9'] = [".###.", "#...#", "#...#", ".####", "....#", "#...#", ".###."],
        ['.'] = [".", ".", ".", ".", ".", ".", "#"],
        ['/'] = ["..#", "..#", ".#.", ".#.", ".#.", "#..", "#.."],
        ['%'] = [".#....#", "#.#..#.", "#.#.#..", ".#.#.#.", "..#.#.#", ".#..#.#", "#....#."],
        ['['] = ["##", "#.", "#.", "#.", "#.", "#.", "#.", "#.", "##"],
        [']'] = ["##", ".#", ".#", ".#", ".#", ".#", ".#", ".#", "##"],
    };

    public static Frame Draw(out Readers.StatusBarLayout layout, out string expected)
    {
        const int width = 414, height = 15;
        var px = new byte[width * height * 4];
        for (var i = 0; i < px.Length; i += 4) (px[i], px[i + 1], px[i + 2], px[i + 3]) = (66, 58, 52, 255);
        void Text(string text, int x)
        {
            foreach (var c in text)
            {
                var rows = Font[c];
                var (b, g, r) = c is '[' or ']' ? (0, 238, 170) : (255, 255, 255);
                for (var y = 0; y < rows.Length; y++)
                for (var i = 0; i < rows[y].Length; i++)
                {
                    if (rows[y][i] != '#') continue;
                    var o = (((c is '[' or ']' ? 3 : 4) + y) * width + x + i) * 4;
                    (px[o], px[o + 1], px[o + 2]) = ((byte)b, (byte)g, (byte)r);
                }
                x += rows[0].Length + 1;
            }
        }
        expected = "5.682[12.03%]";
        Text("[871/974]", 60);
        Text("[98/443]", 180);
        Text(expected, 300);
        layout = new Readers.StatusBarLayout(new PixelRect(46, 0, 120, 15), new PixelRect(170, 0, 90, 15),
            new PixelRect(290, 0, 124, 15), new PixelRect(0, 0, 269, 15));
        return new Frame(width, height, px);
    }
}
