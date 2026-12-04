using System.Text.Json;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;
using Xunit.Abstractions;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// Naming quick slots by icon (docs/MAPLESTORY-IO-PLAN.md, step 6b). Uses the sample frames (slot T: meat, slot V:
/// Lemon) and the potions' and food's icons as the game data cache keeps them, copied to
/// samples/user/maplestory-io/MCW/1.2/item/{id}.json. Icons never go in the repository: both are local only, and the
/// tests that need them do nothing without them.
/// </summary>
public class QuickSlotIconMatcherTests(ITestOutputHelper output)
{
    private const string Diag = "samples/user/diag-frames/frame-";

    public static TheoryData<string> Frames => new()
    {
        Diag + "20261201-123636-map.png",
        Diag + "20261201-131117-potion.png",
        Diag + "20261201-154705-pickup-unrecognized.png",
        // Not yet the 1920×1080 frames (20261202-140501, -140625): QuickSlotReader.Find needs the slot border's exact
        // colour, which the stretched picture blurs, so it finds no slots there.
    };

    [Theory]
    [MemberData(nameof(Frames))]
    public async Task Names_the_meat_and_lemon_slots(string sample)
    {
        var path = Sample(sample);
        var icons = await Icons();
        if (path is null || icons.Count == 0) return;
        var frame = await Frame.LoadAsync(path);

        var panel = QuickSlotReader.Find(frame);
        Assert.NotNull(panel);
        var reads = QuickSlotReader.Read(frame.Crop(panel.Bounds), panel).ToDictionary(r => r.Slot.Key);
        foreach (var (key, item) in new[] { ("r0c3", "Meat"), ("r1c3", "Lemon") })
        {
            var match = QuickSlotIconMatcher.Match(reads[key], icons);
            output.WriteLine($"{key}: {match}");
            Assert.Equal(item, match.Item);
        }
        foreach (var empty in new[] { "r0c2", "r1c2" })
        {
            var match = QuickSlotIconMatcher.Match(reads[empty], icons);
            output.WriteLine($"{empty}: {match}");
            Assert.Null(match.Item);
        }
    }

    [Fact]
    public void An_icon_placed_off_centre_still_scores_zero()
    {
        var icon = Solid(20, 22, 200, 40, 40, alphaEdge: true);
        var slot = Solid(QuickSlotReader.IconWidth, QuickSlotReader.IconHeight, 30, 30, 30);
        // Paint the icon into the slot 2 px right of centre.
        for (var y = 0; y < icon.Height; y++)
        for (var x = 0; x < icon.Width; x++)
        {
            var i = (y * icon.Width + x) * 4;
            if (icon.Bgra[i + 3] < 128) continue;
            var j = ((y + 3) * slot.Width + x + 5) * 4;
            Array.Copy(icon.Bgra, i, slot.Bgra, j, 3);
        }
        var mask = Enumerable.Repeat(true, slot.Width * slot.Height).ToArray();
        Assert.Equal(0, QuickSlotIconMatcher.Score(slot, mask, icon));
        var other = Solid(20, 22, 40, 200, 40);
        Assert.True(QuickSlotIconMatcher.Score(slot, mask, other) > QuickSlotIconMatcher.MaxScore);
    }

    private static Frame Solid(int w, int h, byte r, byte g, byte b, bool alphaEdge = false)
    {
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var i = (y * w + x) * 4;
            (px[i], px[i + 1], px[i + 2]) = (b, g, r);
            px[i + 3] = (byte)(alphaEdge && (x == 0 || y == 0 || x == w - 1 || y == h - 1) ? 0 : 255);
        }
        return new Frame(w, h, px);
    }

    /// <summary>Every icon in the local copy of the game data's item details; empty without one.</summary>
    private static async Task<List<SlotIcon>> Icons()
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
