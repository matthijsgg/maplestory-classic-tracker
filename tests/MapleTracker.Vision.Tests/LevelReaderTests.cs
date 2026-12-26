using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

public class LevelReaderTests
{
    private const string Diag = "samples/user/diag-frames/frame-";

    /// <summary>The area the status bar layout gives the level at 1366×768: left of the HP field, around its row.</summary>
    private static readonly PixelRect Area = PixelRect.FromEdges(229, 729, 497, 765);

    public static TheoryData<string, int> Samples => new()
    {
        { Diag + "20261201-123636-map.png", 22 },
        { Diag + "20261201-142021-pickup.png", 22 },
        { Diag + "20261201-163823-pickup.png", 22 },
        { Diag + "20261202-135907-map.png", 25 },
        { Diag + "20261202-140732-map.png", 25 },
        { Diag + "20261202-140359-unreadable.png", 25 }, // 1920×1080 mode, shrunk as the tracker does
        { Diag + "20261202-140501-potion.png", 25 },
        { "samples/online/orbis-playtest-1366x768.jpg", 100 }, // a JPEG: blurred edges
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task Reads_the_level_from_the_orange_boxes(string sample, int level)
    {
        if (Sample(sample) is not { } path) return;
        var frame = GameView.ShrinkWindowFrame(await Frame.LoadAsync(path));
        var reading = LevelReader.Read(frame, Area);
        Assert.NotNull(reading);
        var boxes = LevelReader.FindBoxes(frame, Area);
        Assert.True(level == reading.Level,
            $"read '{reading.Raw}' in boxes at {string.Join(", ", boxes)}: " + string.Join("  ", boxes.Select(b => LevelReader.Pattern(frame, b.X, b.Y))));
        Assert.Equal(level.ToString().Length, reading.Boxes);

        // Also from a copy of only the status bar strip, as the engine reads it.
        var copy = frame.Crop(Area);
        Assert.Equal(level, LevelReader.Read(copy, copy.Bounds)?.Level);
    }

    [Fact]
    public async Task Every_saved_frame_reads_as_one_of_the_levels_played_or_not_at_all()
    {
        if (Sample("samples/user/diag-frames") is not { } dir) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*.png"))
        {
            var frame = GameView.ShrinkWindowFrame(await Frame.LoadAsync(file));
            if (frame.Width != 1366) continue;
            var level = LevelReader.Read(frame, Area)?.Level;
            // A window over the status bar may hide the boxes, but a level that is read is right.
            Assert.True(level is null or 22 or 25 or (>= 27 and <= 32) or 38, $"{Path.GetFileName(file)} read as {level}");
        }
    }

    [Theory]
    [InlineData(7)]
    [InlineData(48)]
    [InlineData(139)]
    [InlineData(200)]
    [InlineData(65)]
    public void Reads_every_digit_as_drawn(int level) =>
        Assert.Equal(level, LevelReader.Read(Draw(level.ToString()), new PixelRect(0, 0, 80, 30))?.Level);

    [Fact]
    public void A_digit_that_fits_no_template_makes_the_level_unknown()
    {
        var frame = Draw("2X");
        var reading = LevelReader.Read(frame, frame.Bounds);
        Assert.NotNull(reading);
        Assert.Null(reading.Level);
        Assert.Equal(1, reading.UnknownDigits);
        Assert.StartsWith("2? #.#.#.#|.#.#.#.|", reading.Raw);
        Assert.Null(LevelReader.Read(new Frame(80, 30, new byte[80 * 30 * 4]), new PixelRect(0, 0, 80, 30))); // no boxes
    }

    /// <summary>Level boxes as the game draws them, from the reader's own templates ('X': a blot that is no digit).</summary>
    internal static Frame Draw(string digits)
    {
        string[][] font =
        [
            [".#####.", "##...##", "##...##", "##...##", "##...##", "##...##", ".#####."],
            ["...##..", "..###..", "...##..", "...##..", "...##..", "...##..", "...##.."],
            [".#####.", "##...##", ".....##", "..####.", ".##....", "##.....", "#######"],
            [".#####.", "##...##", ".....##", "..####.", ".....##", "##...##", ".#####."],
            ["....##.", "...###.", "..####.", ".##.##.", "#######", "....##.", "....##."],
            ["#######", "##.....", "##.....", ".#####.", ".....##", "##...##", ".#####."],
            [".#####.", "##.....", "##.....", "######.", "##...##", "##...##", ".#####."],
            ["#######", ".....##", "....##.", "...##..", "..##...", "..##...", "..##..."],
            [".#####.", "##...##", "##...##", ".#####.", "##...##", "##...##", ".#####."],
            [".#####.", "##...##", "##...##", ".######", ".....##", "##...##", ".#####."],
        ];
        string[] blot = ["#.#.#.#", ".#.#.#.", "#.#.#.#", ".#.#.#.", "#.#.#.#", ".#.#.#.", "#.#.#.#"];
        const int w = 80, h = 30;
        var px = new byte[w * h * 4];
        void Set(int x, int y, byte r, byte g, byte b)
        {
            var i = (y * w + x) * 4;
            (px[i], px[i + 1], px[i + 2], px[i + 3]) = (b, g, r, 255);
        }
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            Set(x, y, 0x22, 0x24, 0x2A);
        for (var n = 0; n < digits.Length; n++)
        {
            var left = 10 + n * 12;
            const int top = 8;
            for (var y = 0; y < 13; y++)
            for (var x = 0; x < 11; x++)
                if (!((y is 0 or 12) && (x is 0 or 10))) // rounded corners
                    Set(left + x, top + y, 255, 136, 17);
            var glyph = digits[n] == 'X' ? blot : font[digits[n] - '0'];
            for (var y = 0; y < 7; y++)
            for (var x = 0; x < 7; x++)
                if (glyph[y][x] == '#')
                    Set(left + 2 + x, top + 3 + y, 255, 255, 255);
        }
        return new Frame(w, h, px);
    }

    private static string? Sample(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) dir = dir.Parent;
        var path = dir is null ? null : Path.Combine(dir.FullName, relative);
        return path is not null && (File.Exists(path) || Directory.Exists(path)) ? path : null;
    }
}
