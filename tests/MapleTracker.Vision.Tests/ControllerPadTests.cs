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

/// <summary>
/// Counts on the pad in the game's 1920×1080 mode: its slots look unlike quick slots (a lighter border, a blue band and a
/// shadow at the bottom), so they were never read (diag log of 2026-12-05: "r0c1 - (read '???')" all session).
/// </summary>
public class StretchedControllerPadTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly StretchModel Model = new(1920.0 / 1366, 1080.0 / 768);

    [Theory]
    [InlineData("204", 0, 0)]
    [InlineData("192", 1, 0)]  // the slot placed a pixel off, as the pad's item slots can be
    [InlineData("1503", 0, -1)]
    public void Reads_a_count_on_a_stretched_pad_slot(string count, int offX, int offY)
    {
        // A pad slot whose border starts at (600, 640), drawn at 1366×768 and blurred as stretching does.
        const int sx = 600, sy = 640;
        var digits = new Dictionary<(int, int), (float B, float G, float R)>();
        var x0 = 1;
        foreach (var d in count)
        {
            var rows = QuickSlotReader.Glyphs[d];
            for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++)
            {
                var at = (x0 - 1 + c, QuickSlotReader.DigitTop - 1 + r);
                if (rows[r][c] == '#')
                {
                    var (cr, cg, cb) = QuickSlotReader.DigitFill[Math.Clamp(r - 1, 0, QuickSlotReader.DigitRows - 1)];
                    digits[at] = (cb, cg, cr);
                }
                else if (rows[r][c] == 'o') digits.TryAdd(at, (0, 0, 0));
            }
            x0 += rows[0].Length;
        }
        (float, float, float) Drawn(int x, int y)
        {
            var (rx, ry) = (x - sx, y - sy);
            if (digits.TryGetValue((rx, ry), out var c)) return c;
            var row = Math.Max(0, ry - StretchedCountReader.EmptyTop);
            var col = rx - StretchedCountReader.EmptyLeft;
            if (ry < -2 || row >= StretchedCountReader.PadEmptyRows.Length || col < 0 || col >= StretchedCountReader.PadEmptyRows[row].Length)
                return StretchedCountReader.PadEmptyPalette[0];
            return StretchedCountReader.PadEmptyPalette[StretchedCountReader.PadEmptyRows[row][col] - 'a'];
        }
        var area = new PixelRect(560, 600, 120, 100);
        var blurred = Model.Blur(area, Drawn);
        var f = new Frame(1366, 768, new byte[1366 * 768 * 4]);
        for (var j = 0; j < area.Height; j++)
        for (var i = 0; i < area.Width; i++)
        {
            var k = (j * area.Width + i) * 3;
            var p = ((area.Y + j) * f.Width + area.X + i) * 4;
            for (var ch = 0; ch < 3; ch++) f.Bgra[p + ch] = (byte)Math.Clamp(Math.Round(blurred[k + ch]), 0, 255);
            f.Bgra[p + 3] = 255;
        }

        var slot = new QuickSlot(1, 0, new PixelRect(sx + offX, sy + offY, QuickSlotReader.SlotWidth, QuickSlotReader.SlotHeight));
        var pad = new QuickSlotPanel(PixelRect.FromEdges(sx - 40, sy - 20, sx + 80, sy + 40), [slot], Pad: true);
        var read = Assert.Single(QuickSlotReader.Read(f.Crop(pad.Bounds), pad, Model));
        Assert.Equal(int.Parse(count), read.Count);
    }

    /// <summary>
    /// The player's frames of 2026-12-05/06 (Perion's rocks, Orange Potions on the Equipment button with no trigger
    /// held), counts read by eye. Local samples only (diag frames and the game data's icons).
    /// </summary>
    [Theory]
    [InlineData("20261206-001858-level-unknown-digit", 192)]
    [InlineData("20261206-002341-level-unknown-digit", 205)]
    [InlineData("20261206-002640-quickslot-unknown-digit", 204)]
    public async Task Reads_the_potions_on_the_players_frames(string name, int count)
    {
        var path = Sample("samples/user/diag-frames/frame-" + name + ".png");
        var icons = await StretchedQuickSlotTests.Icons();
        if (path is null || icons.Count == 0) return;
        var frame = await Frame.LoadAsync(path);
        var pad = ControllerPad.Find(frame);
        Assert.NotNull(pad);
        SlotIconMatch? match = null;
        var reads = QuickSlotReader.Read(frame.Crop(pad.Bounds), pad, Model,
            r => match = QuickSlotIconMatcher.Match(r, icons, stretched: true));
        var read = Assert.Single(reads);
        output.WriteLine($"{read.Slot.Key} {match?.Closest} '{read.CountText}'");
        Assert.Equal("r0c1", read.Slot.Key);
        Assert.Equal("Orange Potion", match?.Item);
        Assert.Equal(count, read.Count);
    }

    private static string? Sample(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) dir = dir.Parent;
        var path = dir is null ? null : Path.Combine(dir.FullName, relative);
        return path is not null && File.Exists(path) ? path : null;
    }
}
