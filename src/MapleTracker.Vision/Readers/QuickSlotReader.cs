using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Readers;

/// <summary>An item slot of the quick slot panel.</summary>
/// <param name="Column">Its column in the panel, from the left.</param>
/// <param name="Row">Its row in the panel, from the top.</param>
/// <param name="Box">The slot including its border (32×30), in the game window.</param>
public sealed record QuickSlot(int Column, int Row, PixelRect Box)
{
    public string Key => $"r{Row}c{Column}";
}

/// <summary>The quick slot panel, and which of its slots hold items now.</summary>
/// <param name="Bounds">The item slots found, together (what is copied to read them), in the game window.</param>
public sealed record QuickSlotPanel(PixelRect Bounds, IReadOnlyList<QuickSlot> Slots);

/// <param name="Count">The stack count; null when there is none or a digit is unknown.</param>
/// <param name="CountText">The digits as read, '?' for an unknown one; empty when no count is shown.</param>
/// <param name="Icon">The slot's inside (<see cref="QuickSlotReader.IconWidth"/>×<see cref="QuickSlotReader.IconHeight"/>).</param>
/// <param name="IconMask">Per icon pixel: part of the icon (not the key letter or the count).</param>
public sealed record QuickSlotReading(QuickSlot Slot, int? Count, string CountText, Frame Icon, bool[] IconMask)
{
    public bool HasUnknownDigit => CountText.Contains('?');
}

/// <summary>
/// Reads the quick slot panel (right of the chat box): which slots hold items, their stack counts and icons.
/// <para>
/// Item slots have a border in exactly <see cref="Border"/>: a top run 26 px wide, 2 px side walls, a rounded
/// bottom (skill slots have black outlines, action slots are pink). An icon can cover part of the top run.
/// Counts are drawn pixel-exact, left-aligned, 9 rows tall at the slot's top + 20: each row has its own fill
/// colour (<see cref="DigitFill"/>), outlined in pure black. They are matched against exact bitmaps.
/// </para>
/// </summary>
public static class QuickSlotReader
{
    public const int SlotWidth = 32, SlotHeight = 30, PitchX = 35, PitchY = 34;
    public const int IconWidth = 26, IconHeight = 28;
    private const int DigitTop = 20, DigitRows = 9;

    private static readonly (byte R, byte G, byte B) Border = (0x79, 0x83, 0x96);

    /// <summary>The digits' fill colour, by row from the top.</summary>
    private static readonly (byte R, byte G, byte B)[] DigitFill =
    [
        (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF),
        (0xEE, 0xFF, 0xFF), (0xDD, 0xEE, 0xFF), (0xBB, 0xDD, 0xFF), (0xAA, 0xCC, 0xFF), (0x99, 0xCC, 0xFF),
    ];

    /// <summary>
    /// The digits' fill pixels, from Classic at 1366×768 (counts 150–152 and 242–247). 8 and 9 have not been
    /// seen yet: they read as '?' (and diagnostics save a screenshot, to add them).
    /// </summary>
    private static readonly Dictionary<string, char> Digits = new[]
    {
        ('0', new[] { ".####.", "#....#", "#....#", "#....#", "#....#", "#....#", "#....#", "#....#", ".####." }),
        ('1', new[] { "..#", "###", "..#", "..#", "..#", "..#", "..#", "..#", "..#" }),
        ('2', new[] { ".####.", "#....#", ".....#", ".....#", "....#.", "..##..", ".#....", "#.....", "######" }),
        ('3', new[] { ".####.", "#....#", ".....#", ".....#", "..###.", ".....#", ".....#", "#....#", ".####." }),
        ('4', new[] { "....#.", "...##.", "..#.#.", ".#..#.", "#...#.", "######", "....#.", "....#.", "....#." }),
        ('5', new[] { "######", "#.....", "#.....", "#####.", ".....#", ".....#", ".....#", "#....#", ".####." }),
        ('6', new[] { "..###.", ".#....", "#.....", "#####.", "#....#", "#....#", "#....#", "#....#", ".####." }),
        ('7', new[] { "######", ".....#", "....#.", "....#.", "...#..", "...#..", "..#...", "..#...", ".#...." }),
    }.ToDictionary(d => string.Join("/", d.Item2), d => d.Item1);

    /// <summary>The item slots in the lower part of the window, numbered by their place in the panel. Null if none.</summary>
    public static QuickSlotPanel? Find(Frame frame)
    {
        var found = new List<(int X, int Y)>();
        for (var y = frame.Height * 3 / 5; y + SlotHeight <= frame.Height; y++)
        for (var x = 0; x + SlotWidth <= frame.Width; x++)
            if (IsItemSlot(frame, x, y)) found.Add((x, y));
        if (found.Count == 0) return null;

        // Number the slots from the panel's top left: slots are PitchX/PitchY apart with dark gaps between
        // them, so walk from the first slot to the panel's edges.
        var (x0, y0) = found[0];
        var left = x0;
        while (left - PitchX >= 0 && IsGapLeftOf(frame, left, y0)) left -= PitchX;
        var top = y0;
        while (top - PitchY >= 0 && IsGapAbove(frame, x0, top)) top -= PitchY;

        var slots = found
            .Where(s => (s.X - left) % PitchX == 0 && (s.Y - top) % PitchY == 0)
            .Select(s => new QuickSlot((s.X - left) / PitchX, (s.Y - top) / PitchY, new PixelRect(s.X, s.Y, SlotWidth, SlotHeight)))
            .OrderBy(s => s.Row).ThenBy(s => s.Column).ToList();
        if (slots.Count == 0) return null;
        var bounds = PixelRect.FromEdges(slots.Min(s => s.Box.X), slots.Min(s => s.Box.Y),
            slots.Max(s => s.Box.Right), slots.Max(s => s.Box.Bottom));
        return new QuickSlotPanel(bounds, slots);
    }

    /// <summary>Reads every slot of <paramref name="panel"/> from <paramref name="crop"/>, a copy of its <see cref="QuickSlotPanel.Bounds"/>.</summary>
    public static IReadOnlyList<QuickSlotReading> Read(Frame crop, QuickSlotPanel panel)
    {
        var result = new List<QuickSlotReading>();
        foreach (var slot in panel.Slots)
        {
            var x = slot.Box.X - panel.Bounds.X;
            var y = slot.Box.Y - panel.Bounds.Y;
            if (x < 0 || y < 0 || x + SlotWidth > crop.Width || y + SlotHeight > crop.Height) continue;
            var text = ReadCount(crop, x, y);
            int? count = text.Length > 0 && !text.Contains('?') ? int.Parse(text) : null;
            var (icon, mask) = Icon(crop, x, y, text.Length > 0);
            result.Add(new QuickSlotReading(slot, count, text, icon, mask));
        }
        return result;
    }

    /// <summary>An item slot's border at (x, y): side walls, and most of the top run (an icon can cover some of it).</summary>
    private static bool IsItemSlot(Frame f, int x, int y)
    {
        // Top run from x+3 to x+28; walls at x..x+1 and x+30..x+31 from 3 rows down.
        if (!Is(f, x, y + 5, Border) || !Is(f, x + 1, y + 5, Border) ||
            !Is(f, x + 30, y + 5, Border) || !Is(f, x + 31, y + 5, Border)) return false;
        if (Is(f, x + 2, y, Border)) return false; // the run starts at x+3: its rounded corner
        for (var dy = 5; dy <= 18; dy += 4)
            if (!Is(f, x, y + dy, Border) || !Is(f, x + 31, y + dy, Border)) return false;
        var run = 0;
        for (var i = 3; i < 29; i++)
            if (Is(f, x + i, y, Border)) run++;
        return run >= 8;
    }

    private static bool IsGapLeftOf(Frame f, int slotX, int slotY)
    {
        var mid = slotY + SlotHeight / 2;
        return Dark(f, slotX - 1, mid) && Dark(f, slotX - 2, mid) && Dark(f, slotX - 3, mid);
    }

    private static bool IsGapAbove(Frame f, int slotX, int slotY)
    {
        var mid = slotX + SlotWidth / 2;
        return Dark(f, mid, slotY - 1) && Dark(f, mid, slotY - 2) && Dark(f, mid, slotY - 3) && Dark(f, mid, slotY - 4);
    }

    /// <summary>The panel's background between slots (#171717).</summary>
    private static bool Dark(Frame f, int x, int y)
    {
        if (x < 0 || y < 0 || x >= f.Width || y >= f.Height) return false;
        var (b, g, r) = f.Pixel(x, y);
        return r < 0x30 && g < 0x30 && b < 0x30;
    }

    private static bool Is(Frame f, int x, int y, (byte R, byte G, byte B) c)
    {
        if (x < 0 || y < 0 || x >= f.Width || y >= f.Height) return false;
        var (b, g, r) = f.Pixel(x, y);
        return r == c.R && g == c.G && b == c.B;
    }

    /// <summary>The count's digits, left to right; '?' for a digit without a template. Empty when none.</summary>
    internal static string ReadCount(Frame f, int slotX, int slotY)
    {
        var top = slotY + DigitTop;
        if (top + DigitRows >= f.Height) return "";
        var columns = new List<bool[]>();
        for (var x = slotX; x < slotX + SlotWidth && x < f.Width - 1; x++)
        {
            var col = new bool[DigitRows];
            for (var k = 0; k < DigitRows; k++) col[k] = IsDigitFill(f, x, top + k, k);
            columns.Add(col);
        }

        // Glyphs: runs of columns with fill. Digits fill all 9 rows; anything else (a white pixel of an icon
        // next to its outline) is not a digit, and ends the count.
        var text = new System.Text.StringBuilder();
        var start = -1;
        for (var i = 0; i <= columns.Count; i++)
        {
            var on = i < columns.Count && columns[i].Any(v => v);
            if (on && start < 0) start = i;
            if (on || start < 0) continue;
            var glyph = columns.GetRange(start, i - start);
            if (text.Length == 0 && start > 4) break; // counts start at the slot's left edge
            start = -1;
            if (!glyph.Any(c => c[0]) || !glyph.Any(c => c[DigitRows - 1]) || glyph.Count > 7) break;
            var key = string.Join("/", Enumerable.Range(0, DigitRows)
                .Select(k => new string(glyph.Select(c => c[k] ? '#' : '.').ToArray())));
            text.Append(Digits.TryGetValue(key, out var d) ? d : '?');
        }
        return text.ToString();
    }

    /// <summary>The digits' fill colour for that row, next to the black outline.</summary>
    private static bool IsDigitFill(Frame f, int x, int y, int row)
    {
        if (!Is(f, x, y, DigitFill[row])) return false;
        for (var dy = -1; dy <= 1; dy++)
        for (var dx = -1; dx <= 1; dx++)
            if ((dx != 0 || dy != 0) && Is(f, x + dx, y + dy, (0, 0, 0))) return true;
        return false;
    }

    /// <summary>The slot's inside, with the key letter (top left) and the count (bottom) masked out.</summary>
    private static (Frame Icon, bool[] Mask) Icon(Frame f, int slotX, int slotY, bool hasCount)
    {
        var icon = f.Crop(new PixelRect(slotX + 3, slotY + 1, IconWidth, IconHeight));
        var mask = new bool[IconWidth * IconHeight];
        for (var y = 0; y < IconHeight; y++)
        for (var x = 0; x < IconWidth; x++)
        {
            var keyLetter = x < 10 && y < 11;
            var count = hasCount && y >= DigitTop - 2;
            mask[y * IconWidth + x] = !keyLetter && !count;
        }
        return (icon, mask);
    }
}
