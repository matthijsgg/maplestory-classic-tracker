using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;
using Xunit.Abstractions;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// Quick slots in the game's 1920×1080 mode (the 1366×768 picture stretched, then shrunk back by the tracker), on the
/// player's frames of 2026-12-04 (keyboard layout: meat on T, Lemon on V). The counts were read by eye from enlarged
/// crops and checked against the open inventory at 14:44:27 (meat 73 + 6 × 100 = 673, Lemon 85 + 2 × 100 = 285); they
/// only ever go down, as they should. Local samples only: the tests do nothing without them.
/// </summary>
public class StretchedQuickSlotTests(ITestOutputHelper output)
{
    private const string Diag = "samples/user/diag-frames/frame-20261204-";

    public static TheoryData<string, int, int> Frames => new()
    {
        { "110948-periodic", 696, 297 }, { "111008-pickup", 696, 297 }, { "111028-pickup-unrecognized", 696, 297 },
        { "111052-potion", 695, 296 }, { "111117-exp-bonus-unread", 694, 296 }, { "111139-pickup-unrecognized", 693, 295 },
        { "111207-potion", 691, 295 }, { "111228-pickup", 691, 294 }, { "111249-exp-bonus-unread", 690, 293 },
        { "111340-pickup-unrecognized", 688, 292 }, { "111418-potion", 686, 291 }, { "111453-exp-bonus-unread", 685, 290 },
        { "111629-pickup", 679, 288 }, { "111719-map", 677, 287 }, { "144117-map", 677, 287 },
        { "144137-pickup-unrecognized", 676, 287 }, { "144158-pickup", 676, 286 }, { "144224-potion", 675, 286 },
        { "144407-potion", 673, 285 }, { "144427-inventory", 673, 285 }, { "144447-pickup-unrecognized", 671, 284 },
        { "144508-pickup", 666, 283 }, { "144528-unreadable", 666, 283 }, { "144616-potion", 665, 283 },
        { "144638-map", 663, 282 }, { "144658-pickup-unrecognized", 661, 282 }, { "145117-unreadable", 658, 281 },
        { "145313-potion", 658, 281 }, { "145537-pickup", 658, 281 }, { "145557-pickup-unrecognized", 657, 281 },
        { "150427-potion", 654, 279 }, { "150533-map", 654, 279 },
    };

    private static readonly StretchModel Model = new(1920.0 / 1366, 1080.0 / 768);

    [Theory]
    [MemberData(nameof(Frames))]
    public async Task Finds_names_and_reads_the_slots(string name, int meat, int lemon)
    {
        var path = Sample(Diag + name + ".png");
        var icons = await Icons();
        if (path is null || icons.Count == 0) return;
        var frame = await Frame.LoadAsync(path);

        // As the engine does: find the slots in the whole frame, then read a copy of the panel only.
        var panel = QuickSlotReader.Find(frame, stretched: true);
        Assert.NotNull(panel);
        Assert.Equal(["r0c2", "r0c3", "r1c2", "r1c3"], panel.Slots.Select(s => s.Key));
        Assert.Equal(new PixelRect(1045, 630, 32, 30), panel.Slots[1].Box);
        var names = new Dictionary<string, SlotIconMatch>();
        var reads = QuickSlotReader.Read(frame.Crop(panel.Bounds), panel, Model,
            r => names[r.Slot.Key] = QuickSlotIconMatcher.Match(r, icons, stretched: true)).ToDictionary(r => r.Slot.Key);
        output.WriteLine(string.Join(" | ", reads.Values.Select(r => $"{r.Slot.Key} {names[r.Slot.Key].Closest} {names[r.Slot.Key].Score:0.0}/{names[r.Slot.Key].Second:0.0} '{r.CountText}'")));

        Assert.Equal(("Meat", meat), (names["r0c3"].Item, reads["r0c3"].Count));
        Assert.Equal(("Lemon", lemon), (names["r1c3"].Item, reads["r1c3"].Count));
        Assert.Null(names["r0c2"].Item); // empty slots: no item, no count
        Assert.Equal("", reads["r0c2"].CountText);
        Assert.Equal("", reads["r1c2"].CountText);
    }

    [Fact]
    public async Task Finds_no_slots_on_a_loading_screen()
    {
        var path = Sample(Diag + "150553-unreadable.png");
        if (path is null) return;
        Assert.Null(QuickSlotReader.Find(await Frame.LoadAsync(path), stretched: true));
    }

    [Theory]
    [InlineData("frame-20261201-142620-potion.png")]
    [InlineData("frame-20261201-154227-map.png")]
    public async Task The_stretched_search_finds_the_same_slots_at_1366x768(string name)
    {
        var path = Sample("samples/user/diag-frames/" + name);
        if (path is null) return;
        var frame = await Frame.LoadAsync(path);
        Assert.Equal(QuickSlotReader.Find(frame)?.Slots, QuickSlotReader.Find(frame, stretched: true)?.Slots);
    }

    [Fact]
    public async Task Native_placement_of_the_meat()
    {
        var path = Sample("samples/user/diag-frames/frame-20261201-142620-potion.png");
        var icons = await Icons();
        if (path is null || icons.Count == 0) return;
        var frame = await Frame.LoadAsync(path);
        var (area, mask) = QuickSlotReader.Icon(frame, 1045, 630, hasCount: true);
        var match = QuickSlotIconMatcher.Match(new QuickSlotReading(new QuickSlot(0, 0, new PixelRect(1045, 630, 32, 30)), null, "", area, mask), icons);
        output.WriteLine($"native: {match.Closest} {match.Score:0.0} at {match.At}");
    }

    internal static async Task<List<SlotIcon>> Icons()
    {
        var dir = Sample("samples/user/maplestory-io/MCW/1.2/item");
        if (dir is null) return [];
        var icons = new List<SlotIcon>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            var item = Core.GameData.GameDataJson.Item(await File.ReadAllTextAsync(file));
            if (item?.Icon is not { } png || await Frame.FromPngAsync(png) is not { } image) continue;
            icons.Add(new SlotIcon(item.Name, image));
        }
        return icons;
    }

    private static string? Sample(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) dir = dir.Parent;
        var path = dir is null ? null : Path.Combine(dir.FullName, relative);
        return path is not null && (File.Exists(path) || Directory.Exists(path)) ? path : null;
    }
}
