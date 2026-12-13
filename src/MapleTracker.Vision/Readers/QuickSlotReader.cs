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
/// <param name="Pad">The controller layout's button pad (<see cref="ControllerPad"/>): all eight buttons are slots, and
/// one showing a pink button holds nothing to read.</param>
public sealed record QuickSlotPanel(PixelRect Bounds, IReadOnlyList<QuickSlot> Slots, bool Pad = false);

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
    internal const int DigitTop = 20, DigitRows = 9;

    /// <summary>Where the icon area (<see cref="IconWidth"/>×<see cref="IconHeight"/>) starts in the slot.</summary>
    internal const int IconLeft = 3, IconTop = 1;

    internal static readonly (byte R, byte G, byte B) Border = (0x79, 0x83, 0x96);

    /// <summary>The digits' fill colour, by row from the top.</summary>
    internal static readonly (byte R, byte G, byte B)[] DigitFill =
    [
        (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF),
        (0xEE, 0xFF, 0xFF), (0xDD, 0xEE, 0xFF), (0xBB, 0xDD, 0xFF), (0xAA, 0xCC, 0xFF), (0x99, 0xCC, 0xFF),
    ];

    /// <summary>
    /// The digits' fill pixels, from Classic at 1366×768 (counts 150–152 and 242–247), and 8 and 9 as fitted on the
    /// stretched 1920×1080 frames (<see cref="StretchedCountReader"/>): every start of the fit ends on these. Each digit is drawn with a 1 px black outline,
    /// starting 1 px into the slot, the next one its width + 2 further.
    /// </summary>
    internal static readonly IReadOnlyDictionary<char, string[]> Patterns = new Dictionary<char, string[]>
    {
        ['0'] = [".####.", "#....#", "#....#", "#....#", "#....#", "#....#", "#....#", "#....#", ".####."],
        ['1'] = ["..#", "###", "..#", "..#", "..#", "..#", "..#", "..#", "..#"],
        ['2'] = [".####.", "#....#", ".....#", ".....#", "....#.", "..##..", ".#....", "#.....", "######"],
        ['3'] = [".####.", "#....#", ".....#", ".....#", "..###.", ".....#", ".....#", "#....#", ".####."],
        ['4'] = ["....#.", "...##.", "..#.#.", ".#..#.", "#...#.", "######", "....#.", "....#.", "....#."],
        ['5'] = ["######", "#.....", "#.....", "#####.", ".....#", ".....#", ".....#", "#....#", ".####."],
        ['6'] = ["..###.", ".#....", "#.....", "#####.", "#....#", "#....#", "#....#", "#....#", ".####."],
        ['7'] = ["######", ".....#", "....#.", "....#.", "...#..", "...#..", "..#...", "..#...", ".#...."],
        // 8 and 9: fitted on the stretched frames (not yet seen at 1366×768).
        ['8'] = [".####.", "#....#", "#....#", "#....#", ".####.", "#....#", "#....#", "#....#", ".####."],
        ['9'] = [".####.", "#....#", "#....#", "#....#", "#....#", ".#####", ".....#", ".....#", ".####."],
    };

    /// <summary>
    /// Each digit as drawn, fill and outline: 11 rows (one above the fill, one below) by its width + 2 columns, '#' fill,
    /// 'o' black outline, '.' see-through. The outline is drawn by hand per digit (some corners are black, some aren't),
    /// so it is taken from 1366×768 frames (0, 1, 2, 4, 5) or fitted on stretched frames (<see cref="StretchedCountReader"/>).
    /// A digit without one gets an outline around its fill's sides only.
    /// </summary>
    internal static readonly IReadOnlyDictionary<char, string[]> Glyphs = BuildGlyphs(new Dictionary<char, string[]>
    {
        ['0'] = ["..oooo..", ".o####o.", "o#oooo#o", "o#o..o#o", "o#o..o#o", "o#o..o#o", "o#o..o#o", "o#o..o#o", "o#oooo#o", ".o####o.", "..oooo.."],
        ['1'] = ["...oo", ".oo#o", "o###o", "ooo#o", "..o#o", "..o#o", "..o#o", "..o#o", "..o#o", "..o#o", "..ooo"],
        ['2'] = ["..oooo..", ".o####o.", "o#oooo#o", "oo...o#o", ".....o#o", "...oo#o.", "..o##o..", ".o#oo...", "o#oooooo", "o######o", "oooooooo"],
        ['4'] = [".....oo.", ".o..o#o.", "..oo##o.", "..o#o#o.", ".o#oo#o.", "o#ooo#oo", "o######o", "ooooo#oo", "....o#o.", "....o#o.", "....ooo."],
        ['5'] = ["oooooooo", "o######o", "o#oooooo", "o#oooo..", "o#####o.", ".ooooo#o", ".....o#o", "oo...o#o", "o#oooo#o", ".o####o.", "..oooo.."],
        // Outlines fitted on the stretched frames (the fill of 3, 6 and 7 is known at 1366×768; 8 and 9 fitted whole).
        // The same fitting gives 2 and 5 back exactly as seen at 1366×768.
        ['3'] = ["..oooo..", ".o####o.", "o#oooo#o", "ooo..o#o", "..oooo#o", "..o###o.", "..oooo#o", "oo...o#o", "o#oooo#o", ".o####o.", "..oooo.."],
        ['6'] = ["...oooo.", "..o###o.", ".o#oooo.", "o#oooo..", "o#####o.", "o#oooo#o", "o#o..o#o", "o#o..o#o", "o#oooo#o", ".o####o.", "..oooo.."],
        ['7'] = ["oooooooo", "o######o", "oooooo#o", "....o#o.", "....o#o.", "...o#o..", "...o#o..", "..o#o...", "..o#o...", ".o#o....", ".ooo...."],
        ['8'] = ["..oooo..", ".o####o.", "o#oooo#o", "o#o..o#o", "o#oooo#o", ".o####o.", "o#oooo#o", "o#o..o#o", "o#oooo#o", ".o####o.", "..oooo.."],
        ['9'] = ["..oooo..", ".o####o.", "o#oooo#o", "o#o..o#o", "o#o..o#o", "o#oooo#o", ".o#####o", "..oooo#o", ".ooooo#o", ".o####o.", ".ooooo.."],
    });

    /// <summary>The known glyphs, and for the other digits their fill with an outline on its four sides.</summary>
    internal static IReadOnlyDictionary<char, string[]> BuildGlyphs(Dictionary<char, string[]> known)
    {
        foreach (var (digit, fill) in Patterns)
        {
            if (known.ContainsKey(digit)) continue;
            var w = fill[0].Length;
            var rows = new string[DigitRows + 2];
            for (var ry = -1; ry <= DigitRows; ry++)
            {
                var sb = new System.Text.StringBuilder();
                for (var rx = -1; rx <= w; rx++)
                {
                    bool Fill(int x, int y) => y >= 0 && y < DigitRows && x >= 0 && x < w && fill[y][x] == '#';
                    sb.Append(Fill(rx, ry) ? '#' : Fill(rx - 1, ry) || Fill(rx + 1, ry) || Fill(rx, ry - 1) || Fill(rx, ry + 1) ? 'o' : '.');
                }
                rows[ry + 1] = sb.ToString();
            }
            known[digit] = rows;
        }
        return known;
    }

    /// <summary>Fill pattern → digit, for reading exact pixels (the native mode).</summary>
    private static readonly Dictionary<string, char> Digits =
        Patterns.ToDictionary(p => string.Join("/", p.Value), p => p.Key);

    /// <summary>The item slots in the lower part of the window, numbered by their place in the panel. Null if none.</summary>
    /// <param name="stretched">The game stretches its picture (its 1920×1080 mode): the border is blurred, so it is
    /// matched by colour distance (walls within <see cref="StretchedWallTolerance"/>, the top within
    /// <see cref="StretchedTopTolerance"/>) instead of exactly.</param>
    public static QuickSlotPanel? Find(Frame frame, bool stretched = false)
    {
        var found = new List<(int X, int Y)>();
        for (var y = frame.Height * 3 / 5; y + SlotHeight <= frame.Height; y++)
        for (var x = 0; x + SlotWidth <= frame.Width; x++)
            if (IsItemSlot(frame, x, y, stretched)) found.Add((x, y));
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
    /// <param name="stretch">When the game stretches its picture: how (<see cref="StretchModel"/>). Counts are then read
    /// by drawing and comparing (<see cref="StretchedCountReader"/>), with the slot's item icon behind them when
    /// <paramref name="name"/> names it.</param>
    /// <param name="name">Names a slot's item from its icon (stretched mode only): the match, or null.</param>
    /// <param name="cache">Counts already read, by what the slot looked like (stretched mode only).</param>
    public static IReadOnlyList<QuickSlotReading> Read(Frame crop, QuickSlotPanel panel, StretchModel? stretch = null,
        Func<QuickSlotReading, SlotIconMatch?>? name = null, StretchedCountCache? cache = null)
    {
        var result = new List<QuickSlotReading>();
        foreach (var slot in panel.Slots)
        {
            var x = slot.Box.X - panel.Bounds.X;
            var y = slot.Box.Y - panel.Bounds.Y;
            if (x < 0 || y < 0 || x + SlotWidth > crop.Width || y + SlotHeight > crop.Height) continue;
            if (panel.Pad && ControllerPad.ShowsButton(crop, x, y)) continue;
            if (stretch is not null)
            {
                result.Add(ReadStretched(crop, panel, slot, x, y, stretch, name, cache));
                continue;
            }
            var text = ReadCount(crop, x, y);
            int? count = text.Length > 0 && !text.Contains('?') ? int.Parse(text) : null;
            var (icon, mask) = Icon(crop, x, y, text.Length > 0);
            result.Add(new QuickSlotReading(slot, count, text, icon, mask));
        }
        return result;
    }

    /// <summary>
    /// A slot in the stretched picture: the icon area with the count's rows masked (a count can't be told apart from
    /// the icon before it is read), named, then the count read with that icon drawn behind it. A count that fits badly
    /// (something over the slot) or hardly beats the next reading reads as '?'.
    /// </summary>
    private static QuickSlotReading ReadStretched(Frame crop, QuickSlotPanel panel, QuickSlot slot, int x, int y,
        StretchModel stretch, Func<QuickSlotReading, SlotIconMatch?>? name, StretchedCountCache? cache)
    {
        var (icon, mask) = Icon(crop, x, y, hasCount: true);
        var unread = new QuickSlotReading(slot, null, "", icon, mask);
        var match = name?.Invoke(unread);
        (Frame Image, (int X, int Y) At)? behind = match is { Item: not null, Icon: { } image } ? (image, match.At) : null;
        StretchedCount ReadAt(int sx, int sy) => cache is null
            ? StretchedCountReader.Read(crop, sx, sy, panel.Bounds.X, panel.Bounds.Y, stretch, behind, pad: panel.Pad)
            : cache.Read(crop, sx, sy, panel.Bounds.X, panel.Bounds.Y, stretch, behind, match?.Item, panel.Pad);
        bool Sure(StretchedCount r) => panel.Pad
            ? r.Error <= StretchedCountReader.PadMaxError && r.Margin >= StretchedCountReader.PadMinMargin
            : r.Error <= StretchedCountReader.MaxError && r.Margin >= StretchedCountReader.MinMargin;

        var read = ReadAt(x, y);
        if (read.Text.Length == 0) return unread;
        if (panel.Pad && !Sure(read))
        {
            // A pad slot holding an item is placed from the pink buttons beside it and can be a pixel off: the
            // count is read where it fits best.
            for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0 || x + dx < 0 || y + dy < 0 || x + dx + SlotWidth > crop.Width || y + dy + SlotHeight > crop.Height) continue;
                var near = ReadAt(x + dx, y + dy);
                if (near.Text.Length > 0 && near.Error < read.Error) read = near;
            }
        }
        var sure = Sure(read);
        return sure
            ? new QuickSlotReading(slot, read.Count, read.Text, icon, mask)
            : new QuickSlotReading(slot, null, new string('?', read.Text.Length), icon, mask);
    }

    /// <summary>An item slot's border at (x, y): side walls, and most of the top run (an icon can cover some of it).</summary>
    /// <summary>
    /// How far (sum of |ΔR|+|ΔG|+|ΔB|) a blurred border pixel may be from the border colour. On the player's 1920×1080
    /// frames the walls came out 2–75 away and the top run 7–39; the corner pixel that must not be border, 147 or more.
    /// </summary>
    public const int StretchedWallTolerance = 90, StretchedTopTolerance = 45, StretchedCornerMinimum = 100;

    private static bool IsItemSlot(Frame f, int x, int y, bool stretched = false)
    {
        var wall = stretched ? StretchedWallTolerance : 0;
        bool Border(int px, int py, int tolerance) => Distance(f, px, py, QuickSlotReader.Border) <= tolerance;
        // Top run from x+3 to x+28; walls at x..x+1 and x+30..x+31 from 3 rows down.
        if (!Border(x, y + 5, wall) || !Border(x + 1, y + 5, wall) ||
            !Border(x + 30, y + 5, wall) || !Border(x + 31, y + 5, wall)) return false;
        // The run starts at x+3: its rounded corner.
        if (stretched ? Distance(f, x + 2, y, QuickSlotReader.Border) < StretchedCornerMinimum : Border(x + 2, y, 0)) return false;
        for (var dy = 5; dy <= 18; dy += 4)
            if (!Border(x, y + dy, wall) || !Border(x + 31, y + dy, wall)) return false;
        var run = 0;
        for (var i = 3; i < 29; i++)
            if (Border(x + i, y, stretched ? StretchedTopTolerance : 0)) run++;
        return run >= 8 && InPanel(f, x, y);
    }

    /// <summary>
    /// The panel's dark background shows beside the slot and above or below it: the quick slots are a grid with gaps
    /// between them, so every slot has a neighbour across a gap both ways. Lone slot-like boxes elsewhere (the cells
    /// of the Character Stat window, say) sit on a light window and don't count.
    /// </summary>
    private static bool InPanel(Frame f, int x, int y)
    {
        var midX = x + SlotWidth / 2;
        var midY = y + SlotHeight / 2;
        // Two pixels into each gap, past the border's blur in the stretched picture.
        var beside = Dark(f, x - 2, midY) && Dark(f, x - 3, midY) ||
                     Dark(f, x + SlotWidth + 1, midY) && Dark(f, x + SlotWidth + 2, midY);
        var aboveOrBelow = Dark(f, midX, y - 2) && Dark(f, midX, y - 3) ||
                           Dark(f, midX, y + SlotHeight + 1) && Dark(f, midX, y + SlotHeight + 2);
        return beside && aboveOrBelow;
    }

    /// <summary>|ΔR|+|ΔG|+|ΔB| from a colour; past the frame's edge, as far as can be.</summary>
    private static int Distance(Frame f, int x, int y, (byte R, byte G, byte B) c)
    {
        if (x < 0 || y < 0 || x >= f.Width || y >= f.Height) return int.MaxValue;
        var (b, g, r) = f.Pixel(x, y);
        return Math.Abs(r - c.R) + Math.Abs(g - c.G) + Math.Abs(b - c.B);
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
            if (!glyph.Any(c => c[0]) || !glyph.Any(c => c[DigitRows - 1])) break;
            if (DigitOf(glyph) is { } digit)
            {
                text.Append(digit);
                continue;
            }
            // The icon can touch the last digit: its white pixels next to its own black outline look like fill and
            // join the digit's run on the right (a "7" with the pet food carton). A digit at the run's left, with no
            // full digit after it, is that last digit, and the count ends with it.
            if (LastDigitTouchingIcon(glyph) is { } last)
            {
                text.Append(last);
                break;
            }
            if (glyph.Count > 7) break;
            text.Append('?');
        }
        return text.ToString();
    }

    private static char? DigitOf(List<bool[]> columns)
    {
        var key = string.Join("/", Enumerable.Range(0, DigitRows)
            .Select(k => new string(columns.Select(c => c[k] ? '#' : '.').ToArray())));
        return Digits.TryGetValue(key, out var d) ? d : null;
    }

    /// <summary>
    /// The digit that a run starts with when what follows it (at least a column) is not a digit: not filling both the
    /// top and the bottom row. The widest digit that fits is taken.
    /// </summary>
    private static char? LastDigitTouchingIcon(List<bool[]> glyph)
    {
        for (var width = Math.Min(6, glyph.Count - 1); width >= 3; width--)
        {
            var rest = glyph.GetRange(width, glyph.Count - width);
            if (rest.Any(c => c[0]) && rest.Any(c => c[DigitRows - 1])) continue;
            if (DigitOf(glyph.GetRange(0, width)) is { } d) return d;
        }
        return null;
    }

    /// <summary>
    /// The count's rows (one above and below the fill) as text, for fitting digits: '#' digit fill next to black,
    /// 'o' pure black, '.' anything else.
    /// </summary>
    public static IEnumerable<string> CountArt(Frame f, int slotX, int slotY)
    {
        for (var k = -1; k <= DigitRows; k++)
        {
            var y = slotY + DigitTop + k;
            var sb = new System.Text.StringBuilder();
            for (var x = slotX; x < slotX + SlotWidth; x++)
                sb.Append(k >= 0 && k < DigitRows && IsDigitFill(f, x, y, k) ? '#' : Is(f, x, y, (0, 0, 0)) ? 'o' : '.');
            yield return sb.ToString();
        }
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

    /// <summary>
    /// The key label's box (from x 3, rows 1–11 of the slot) is drawn over the icon: one letter ("T") makes it about
    /// 10 px wide, a key name ("Shift", "Del", "Pdn") up to 26. Below this row the label is never drawn.
    /// </summary>
    internal const int LabelBottom = 12;

    /// <summary>The narrowest label (one letter) ends here, relative to the slot.</summary>
    internal const int MinLabelRight = 13;

    /// <summary>
    /// Where the key label ends, relative to the slot (exclusive), plus a pixel for the blur in the stretched picture.
    /// The label is light grey letters (#C0C9D8) on white with a light grey edge: it is followed from its left edge
    /// while each column of its body (rows 4–9: lowercase letters start at row 4, so an icon can show above them, and
    /// below row 9 between letters) is
    /// light and grey. Empty slot next to it is light too, so the label can come out wider than it is, which only
    /// masks background the icon doesn't cover.
    /// </summary>
    public static int LabelRight(Frame f, int slotX, int slotY)
    {
        var x = IconLeft + 1;
        for (; x < SlotWidth - 2; x++)
        {
            var light = true;
            for (var y = 4; y <= 9 && light; y++) light = IsLabelPixel(f, slotX + x, slotY + y);
            if (!light) break;
        }
        return Math.Max(MinLabelRight, x + 1);
    }

    /// <summary>A pixel of the key label: light (every channel 0xB0 or more) and nearly grey.</summary>
    private static bool IsLabelPixel(Frame f, int x, int y)
    {
        if (x < 0 || y < 0 || x >= f.Width || y >= f.Height) return false;
        var (b, g, r) = f.Pixel(x, y);
        return Math.Min(r, Math.Min(g, b)) >= 0xB0 && Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= 0x30;
    }

    /// <summary>The slot's inside, with the key label (top left) and the count (bottom) masked out.</summary>
    internal static (Frame Icon, bool[] Mask) Icon(Frame f, int slotX, int slotY, bool hasCount)
    {
        var icon = f.Crop(new PixelRect(slotX + IconLeft, slotY + IconTop, IconWidth, IconHeight));
        var mask = new bool[IconWidth * IconHeight];
        var labelRight = LabelRight(f, slotX, slotY) - IconLeft; // in icon coordinates
        for (var y = 0; y < IconHeight; y++)
        for (var x = 0; x < IconWidth; x++)
        {
            var keyLetter = x < labelRight && y < LabelBottom - IconTop;
            var count = hasCount && y >= DigitTop - 2;
            mask[y * IconWidth + x] = !keyLetter && !count;
        }
        return (icon, mask);
    }
}
