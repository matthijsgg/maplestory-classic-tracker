using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

public class ControllerPadTests
{
    private const string Diag = "samples/user/diag-frames/frame-20261204-";

    [Fact]
    public void Reads_a_count_on_the_pad_and_skips_pink_buttons()
    {
        // The pad with its Equipment button's slot box at (300, 200): seven pink buttons and, on Item, a potion slot
        // holding 150, drawn as a quick slot is.
        var f = new Frame(600, 400, new byte[600 * 400 * 4]);
        Fill(f, 0, 0, 600, 400, 0x3B, 0x3A, 0x36);
        foreach (var (column, row, dx, dy) in ControllerPad.Buttons)
        {
            if (column == 2) DrawSlot(f, 300 + dx, 200 + dy, "150");
            else Fill(f, 300 + dx + 3, 200 + dy + 2, 26, 26, 0xBB, 0x88, 0x99);
        }

        var pad = ControllerPad.Find(f);
        Assert.NotNull(pad);
        Assert.True(pad.Pad);
        Assert.Equal(8, pad.Slots.Count);
        Assert.Equal(new PixelRect(334, 216, 32, 30), pad.Slots.Single(s => s.Key == "r1c2").Box);
        Assert.Equal(new PixelRect(300, 200, 32, 30), pad.Slots.Single(s => s.Key == "r0c1").Box);

        var reads = QuickSlotReader.Read(f.Crop(pad.Bounds), pad);
        var only = Assert.Single(reads);
        Assert.Equal("r1c2", only.Slot.Key);
        Assert.Equal(150, only.Count);
    }

    [Fact]
    public void Finds_no_pad_without_its_pink_buttons()
    {
        var f = new Frame(600, 400, new byte[600 * 400 * 4]);
        Fill(f, 0, 0, 600, 400, 0x3B, 0x3A, 0x36);
        Fill(f, 303, 202, 26, 26, 0xBB, 0x88, 0x99); // one pink square is no pad
        Fill(f, 403, 202, 26, 26, 0xBB, 0x88, 0x99);
        Assert.Null(ControllerPad.Find(f));
    }

    /// <summary>The player's frames of 2026-12-04 (stretched from 1920×1080): no trigger held, and RT held.</summary>
    [Theory]
    [InlineData("222039-potion.png", new string[0])]
    [InlineData("230614-map.png", new string[0])]
    [InlineData("223742-periodic.png", new[] { "r0c1", "r0c4", "r1c3", "r1c5" })] // chair, feather, two skills
    public async Task Finds_the_pad_on_the_players_frames(string sample, string[] items)
    {
        var path = Sample(Diag + sample);
        if (path is null) return;
        var frame = await Frame.LoadAsync(path);
        Assert.Null(QuickSlotReader.Find(frame, stretched: true));

        var pad = ControllerPad.Find(frame);
        Assert.NotNull(pad);
        Assert.Equal(8, pad.Slots.Count);
        Assert.Equal(912, pad.Slots.Single(s => s.Key == "r2c1").Box.X); // Skill, under Equipment
        Assert.Equal(items, pad.Slots.Where(s => !ControllerPad.ShowsButton(frame, s.Box.X, s.Box.Y)).Select(s => s.Key));
    }

    private static void DrawSlot(Frame f, int x, int y, string count)
    {
        Fill(f, x + 2, y + 1, 28, 28, 0xF8, 0xF9, 0xFA);
        Fill(f, x + 3, y, 26, 1, 0x79, 0x83, 0x96);
        Fill(f, x, y + 3, 2, 22, 0x79, 0x83, 0x96);
        Fill(f, x + 30, y + 3, 2, 22, 0x79, 0x83, 0x96);
        Fill(f, x + 3, y + 29, 26, 1, 0x79, 0x83, 0x96);
        var left = x + 1;
        foreach (var d in count)
        {
            var rows = QuickSlotReader.Patterns[d];
            var w = rows[0].Length;
            Fill(f, left - 1, y + 19, w + 2, 11, 0, 0, 0);
            for (var k = 0; k < rows.Length; k++)
            for (var i = 0; i < w; i++)
                if (rows[k][i] == '#')
                {
                    var c = QuickSlotReader.DigitFill[k];
                    Fill(f, left + i, y + 20 + k, 1, 1, c.R, c.G, c.B);
                }
            left += w + 2;
        }
    }

    private static void Fill(Frame f, int x, int y, int w, int h, byte r, byte g, byte b)
    {
        for (var yy = y; yy < y + h; yy++)
        for (var xx = x; xx < x + w; xx++)
        {
            var i = (yy * f.Width + xx) * 4;
            f.Bgra[i] = b;
            f.Bgra[i + 1] = g;
            f.Bgra[i + 2] = r;
            f.Bgra[i + 3] = 255;
        }
    }

    private static string? Sample(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) dir = dir.Parent;
        var path = dir is null ? null : Path.Combine(dir.FullName, relative);
        return path is not null && File.Exists(path) ? path : null;
    }
}
