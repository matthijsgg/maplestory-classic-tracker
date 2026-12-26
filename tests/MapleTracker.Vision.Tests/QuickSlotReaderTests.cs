using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

public class QuickSlotReaderTests
{
    private const string Diag = "samples/user/diag-frames/frame-20261201-";

    // Slot T (r0c3) holds meat, slot V (r1c3) lemons; R (r0c2) and C (r1c2) are empty item slots.
    public static TheoryData<string, int, int> Samples => new()
    {
        { Diag + "123636-map.png", 152, 247 },
        { Diag + "123657-unreadable.png", 152, 246 },
        { Diag + "123718-inventory.png", 152, 246 },
        { Diag + "123757-unreadable.png", 151, 245 },
        { Diag + "123837-map.png", 151, 244 },
        { Diag + "124008-unreadable.png", 151, 244 },
        { Diag + "131010-map.png", 150, 243 },
        { Diag + "131048-pickup.png", 150, 243 },
        { Diag + "131117-potion.png", 150, 242 },
        { Diag + "154705-pickup-unrecognized.png", 150, 242 },
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task Reads_item_slot_counts(string sample, int meat, int lemons)
    {
        var path = Sample(sample);
        if (path is null) return;
        var frame = await Frame.LoadAsync(path);

        var panel = QuickSlotReader.Find(frame);
        Assert.NotNull(panel);
        Assert.Equal(["r0c2", "r0c3", "r1c2", "r1c3"], panel.Slots.Select(s => s.Key));
        Assert.Equal(new PixelRect(1045, 630, 32, 30), panel.Slots[1].Box);

        // Read from a copy of the panel only, as the engine does.
        var reads = QuickSlotReader.Read(frame.Crop(panel.Bounds), panel).ToDictionary(r => r.Slot.Key);
        Assert.Equal(meat, reads["r0c3"].Count);
        Assert.Equal(lemons, reads["r1c3"].Count);
        Assert.Equal("", reads["r0c2"].CountText);
        Assert.Null(reads["r1c2"].Count);
    }

    [Fact]
    public async Task Finds_nothing_on_a_black_loading_screen()
    {
        var path = Sample(Diag + "142314-unreadable.png");
        if (path is null) return;
        Assert.Null(QuickSlotReader.Find(await Frame.LoadAsync(path)));
    }

    [Fact]
    public void Reads_a_drawn_slot_and_marks_unknown_digits()
    {
        // A panel background with one item slot at (100, 200) holding "150", and one at (135, 200) with an
        // 8-like digit that has no template.
        var f = new Frame(300, 300, new byte[300 * 300 * 4]);
        Fill(f, 0, 0, 300, 300, 0x17, 0x17, 0x17);
        DrawSlot(f, 100, 200, ["1", "5", "0"]);
        DrawSlot(f, 135, 200, ["8"]);

        var panel = QuickSlotReader.Find(f);
        Assert.NotNull(panel);
        var reads = QuickSlotReader.Read(f.Crop(panel.Bounds), panel);
        Assert.Equal(2, reads.Count);
        Assert.Equal(150, reads[0].Count);
        Assert.Null(reads[1].Count);
        Assert.Equal("?", reads[1].CountText);
        Assert.True(reads[1].HasUnknownDigit);
        Assert.Equal(reads[0].Slot.Column + 1, reads[1].Slot.Column);
    }

    [Fact]
    public void A_slot_like_box_on_a_light_window_is_no_quick_slot()
    {
        // The Character Stat window's cells have the slot border's colour on a light blue window (seen with a
        // controller, whose layout has no quick slot panel): no dark gaps around them, so no slot.
        var f = new Frame(300, 300, new byte[300 * 300 * 4]);
        Fill(f, 0, 0, 300, 300, 0x5A, 0x88, 0xB6);
        DrawSlot(f, 100, 200, ["1", "5", "0"]);
        Assert.Null(QuickSlotReader.Find(f));
        Assert.Null(QuickSlotReader.Find(f, stretched: true));

        // The same box with the panel's background on its left and above it is one.
        Fill(f, 90, 190, 10, 40, 0x17, 0x17, 0x17);
        Fill(f, 90, 190, 50, 10, 0x17, 0x17, 0x17);
        Assert.NotNull(QuickSlotReader.Find(f));
    }

    private static readonly Dictionary<string, string[]> Glyphs = new()
    {
        ["1"] = ["..#", "###", "..#", "..#", "..#", "..#", "..#", "..#", "..#"],
        ["5"] = ["######", "#.....", "#.....", "#####.", ".....#", ".....#", ".....#", "#....#", ".####."],
        ["0"] = [".####.", "#....#", "#....#", "#....#", "#....#", "#....#", "#....#", "#....#", ".####."],
        ["8"] = [".####.", "#....#", "#....#", ".####.", "#....#", "#....#", "#....#", "#....#", ".####."],
    };

    private static readonly (byte R, byte G, byte B)[] RowFill =
    [
        (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF),
        (0xEE, 0xFF, 0xFF), (0xDD, 0xEE, 0xFF), (0xBB, 0xDD, 0xFF), (0xAA, 0xCC, 0xFF), (0x99, 0xCC, 0xFF),
    ];

    internal static void DrawSlot(Frame f, int x, int y, string[] digits)
    {
        Fill(f, x + 2, y + 1, 28, 28, 0xF8, 0xF9, 0xFA);
        Fill(f, x + 3, y, 26, 1, 0x79, 0x83, 0x96);       // top run
        Fill(f, x, y + 3, 2, 22, 0x79, 0x83, 0x96);       // walls
        Fill(f, x + 30, y + 3, 2, 22, 0x79, 0x83, 0x96);
        Fill(f, x + 3, y + 29, 26, 1, 0x79, 0x83, 0x96);  // bottom
        var left = x + 1;
        foreach (var d in digits)
        {
            var rows = Glyphs[d];
            var w = rows[0].Length;
            Fill(f, left - 1, y + 19, w + 2, 11, 0, 0, 0); // outline
            for (var k = 0; k < 9; k++)
            for (var i = 0; i < w; i++)
                if (rows[k][i] == '#') Fill(f, left + i, y + 20 + k, 1, 1, RowFill[k].R, RowFill[k].G, RowFill[k].B);
            left += w + 2;
        }
    }

    internal static void Fill(Frame f, int x, int y, int w, int h, byte r, byte g, byte b)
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
