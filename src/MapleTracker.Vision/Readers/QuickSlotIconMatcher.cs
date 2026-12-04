using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Readers;

/// <summary>An item's icon from the game data (BGRA, straight alpha), to name quick slots by.</summary>
public sealed record SlotIcon(string Item, Frame Image);

/// <param name="Item">The item the slot holds; null when no icon fits clearly.</param>
/// <param name="Score">The best icon's mean colour difference (0–255); lower is closer.</param>
/// <param name="Second">The next best item's score.</param>
public sealed record SlotIconMatch(string? Item, string? Closest, double Score, double Second);

/// <summary>
/// Names a quick slot's item by comparing the slot's picture (<see cref="QuickSlotReading.Icon"/>, in game pixels,
/// so also right in the stretched 1920×1080 mode) with the potions' and food's icons from the game data
/// (docs/MAPLESTORY-IO-PLAN.md, step 6b).
/// <list type="bullet">
/// <item>An icon is a little smaller or larger than the slot (Red Potion 27×30), and the game places it by its own
/// origin, so every placement that keeps its centre within <see cref="MaxShift"/> px of the slot's centre is
/// tried.</item>
/// <item>The score is the mean colour difference over the pixels that are opaque in the icon (alpha ≥ 128) and not
/// covered by the key letter or the count (<see cref="QuickSlotReading.IconMask"/>).</item>
/// <item>The best icon counts only under <see cref="MaxScore"/> and when it beats the next item by
/// <see cref="MinLead"/>, as <see cref="Core.Parsing.ItemNameMatcher"/> does with names.</item>
/// </list>
/// </summary>
public static class QuickSlotIconMatcher
{
    public const int MaxShift = 4;

    /// <summary>A placement must compare at least this many pixels.</summary>
    public const int MinPixels = 60;

    /// <summary>
    /// Thresholds from the sample frames (meat in slot T, Lemon in slot V, at 1366×768): the right icon scores 0, the
    /// next best item 49 or more, an empty slot's closest 57.
    /// </summary>
    public const double MaxScore = 14, MinLead = 8;

    public static SlotIconMatch Match(QuickSlotReading slot, IReadOnlyList<SlotIcon> icons)
    {
        // An item can have two icons (two "Lemon"s): the second best is the best other item.
        var scores = icons
            .Select(i => (i.Item, Score: Score(slot.Icon, slot.IconMask, i.Image)))
            .GroupBy(x => x.Item, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Item: g.Key, Score: g.Min(x => x.Score)))
            .OrderBy(x => x.Score)
            .ToList();
        if (scores.Count == 0) return new SlotIconMatch(null, null, double.MaxValue, double.MaxValue);
        var best = scores[0];
        var second = scores.Count > 1 ? scores[1].Score : double.MaxValue;
        var clear = best.Score <= MaxScore && second - best.Score >= MinLead;
        return new SlotIconMatch(clear ? best.Item : null, best.Item, best.Score, second);
    }

    /// <summary>The lowest mean colour difference over every placement of <paramref name="icon"/> in the slot.</summary>
    public static double Score(Frame slot, bool[] mask, Frame icon)
    {
        var best = double.MaxValue;
        var cx = (slot.Width - icon.Width) / 2;
        var cy = (slot.Height - icon.Height) / 2;
        for (var oy = cy - MaxShift; oy <= cy + MaxShift; oy++)
        for (var ox = cx - MaxShift; ox <= cx + MaxShift; ox++)
        {
            long sum = 0;
            var n = 0;
            for (var y = 0; y < icon.Height; y++)
            {
                var sy = oy + y;
                if (sy < 0 || sy >= slot.Height) continue;
                for (var x = 0; x < icon.Width; x++)
                {
                    var sx = ox + x;
                    if (sx < 0 || sx >= slot.Width || !mask[sy * slot.Width + sx]) continue;
                    var i = (y * icon.Width + x) * 4;
                    if (icon.Bgra[i + 3] < 128) continue;
                    var j = (sy * slot.Width + sx) * 4;
                    sum += Math.Abs(icon.Bgra[i] - slot.Bgra[j]) + Math.Abs(icon.Bgra[i + 1] - slot.Bgra[j + 1]) +
                           Math.Abs(icon.Bgra[i + 2] - slot.Bgra[j + 2]);
                    n++;
                }
            }
            if (n >= MinPixels) best = Math.Min(best, sum / (3.0 * n));
        }
        return best;
    }
}
