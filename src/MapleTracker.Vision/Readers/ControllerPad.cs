using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// The controller layout's button pad (docs/CONTROLLER-PAD.md): eight buttons in the shape of a controller's two
/// button clusters, where the keyboard layout has its quick slot panel. A button shows a pink square with a label
/// (an action, or nothing assigned), or, for an item or skill on the trigger layer that is up, the same slot as a
/// quick slot: icon, and the stack count drawn the same way. So the pad is read as a quick slot panel of eight slots
/// (<see cref="QuickSlotPanel.Pad"/>) whose items change with the layer; pink buttons are skipped.
/// </summary>
public static class ControllerPad
{
    /// <summary>The buttons' pink (#BB8899), and how far a stretched or blurred pixel of it may be.</summary>
    internal static readonly (byte R, byte G, byte B) Pink = (0xBB, 0x88, 0x99);

    internal const int PinkTolerance = 40;

    /// <summary>A button's pink square, inside its slot box (a quick slot's 32×30).</summary>
    internal const int FillLeft = 3, FillTop = 2, FillSize = 26;

    /// <summary>
    /// Each button's slot box, from the Equipment button's (the top of the left cluster): column and row in the pad,
    /// and offset. Measured at 1366×768: buttons are 34 or 35 px apart (each is looked for within <see cref="Slack"/>).
    /// </summary>
    internal static readonly (int Column, int Row, int Dx, int Dy)[] Buttons =
    [
        (0, 1, -34, 16),  // Ability
        (1, 0, 0, 0),     // Equipment
        (1, 2, 0, 32),    // Skill
        (2, 1, 34, 16),   // Item
        (3, 1, 68, 16),   // OK
        (4, 0, 103, 0),   // Attack
        (4, 2, 103, 32),  // Jump
        (5, 1, 137, 16),  // Cancel
    ];

    private const int Slack = 2;

    /// <summary>Pink buttons needed to take it for the pad: a layer rarely fills more than five of the eight.</summary>
    private const int MinPink = 3;

    /// <summary>The pad's eight button slots, or null when there is none in the lower part of the window.</summary>
    public static QuickSlotPanel? Find(Frame frame)
    {
        // Top-left corners of pink squares: each is one of the eight buttons; try it as each.
        QuickSlotPanel? best = null;
        var bestPink = MinPink - 1;
        for (var y = frame.Height / 2; y + FillSize <= frame.Height; y++)
        for (var x = 1; x + FillSize <= frame.Width; x++)
        {
            if (!IsPink(frame, x, y) || IsPink(frame, x - 1, y) || IsPink(frame, x, y - 1) || !IsPinkBlock(frame, x, y)) continue;
            foreach (var (_, _, dx, dy) in Buttons)
            {
                var originX = x - FillLeft - dx;
                var originY = y - FillTop - dy;
                if (Fit(frame, originX, originY) is { } fit && fit.Pink > bestPink)
                    (best, bestPink) = (fit.Panel, fit.Pink);
            }
        }
        return best;
    }

    /// <summary>The pad with its Equipment slot box at (x, y): every button pink or holding a slot. Null when not.</summary>
    private static (QuickSlotPanel Panel, int Pink)? Fit(Frame f, int x, int y)
    {
        var slots = new List<QuickSlot>();
        var pink = 0;
        foreach (var (column, row, dx, dy) in Buttons)
        {
            var found = false;
            // A pink button first (exactly placed), then a slot anywhere within the slack.
            for (var sy = -Slack; sy <= Slack && !found; sy++)
            for (var sx = -Slack; sx <= Slack && !found; sx++)
            {
                var (bx, by) = (x + dx + sx, y + dy + sy);
                if (bx < 0 || by < 0 || bx + QuickSlotReader.SlotWidth > f.Width || by + QuickSlotReader.SlotHeight > f.Height) continue;
                if (!IsPinkBlock(f, bx + FillLeft, by + FillTop)) continue;
                var (left, top) = FillEdges(f, bx + FillLeft + 6, by + FillTop + 6);
                slots.Add(new QuickSlot(column, row,
                    new PixelRect(left - FillLeft, top - FillTop, QuickSlotReader.SlotWidth, QuickSlotReader.SlotHeight)));
                pink++;
                found = true;
            }
            if (found) continue;
            var (ex, ey) = (x + dx, y + dy);
            if (ex < 0 || ey < 0 || ex + QuickSlotReader.SlotWidth > f.Width || ey + QuickSlotReader.SlotHeight > f.Height ||
                !HoldsSlot(f, ex, ey)) return null;
            slots.Add(new QuickSlot(column, row, new PixelRect(ex, ey, QuickSlotReader.SlotWidth, QuickSlotReader.SlotHeight)));
        }
        if (pink < MinPink) return null;

        // An item slot sits where its button would: place it like the pink buttons beside it.
        var placed = slots.Select(s => AlignSlot(s, slots, f)).OrderBy(s => s.Row).ThenBy(s => s.Column).ToList();
        var bounds = PixelRect.FromEdges(placed.Min(s => s.Box.X), placed.Min(s => s.Box.Y),
            placed.Max(s => s.Box.Right), placed.Max(s => s.Box.Bottom));
        return (new QuickSlotPanel(bounds, placed, Pad: true), pink);
    }

    /// <summary>
    /// A button holding an item or skill, where its pink square would be: it is no pink, and mostly light (the
    /// slot's white inside, its light border), not the pad's dark frame.
    /// </summary>
    private static bool HoldsSlot(Frame f, int x, int y)
    {
        int light = 0, pink = 0, all = 0;
        for (var yy = y + FillTop; yy < y + FillTop + FillSize; yy += 2)
        for (var xx = x + FillLeft; xx < x + FillLeft + FillSize; xx += 2)
        {
            all++;
            var (b, g, r) = f.Pixel(xx, yy);
            if (r + g + b >= 540) light++;
            if (IsPink(f, xx, yy)) pink++;
        }
        return light * 5 >= all && pink * 3 < all;
    }

    /// <summary>
    /// The slot box of a button holding a slot, lined up with the pink buttons in its row or column (a slot's
    /// pink square isn't there to place it by); pink buttons stay where found.
    /// </summary>
    private static QuickSlot AlignSlot(QuickSlot slot, List<QuickSlot> slots, Frame f)
    {
        if (IsPinkButton(f, slot)) return slot;
        var pinks = slots.Where(s => s != slot && IsPinkButton(f, s)).ToList();
        var x = pinks.FirstOrDefault(s => s.Column == slot.Column)?.Box.X;
        var y = pinks.FirstOrDefault(s => s.Row == slot.Row)?.Box.Y;
        return x is null && y is null ? slot : slot with { Box = slot.Box with { X = x ?? slot.Box.X, Y = y ?? slot.Box.Y } };
    }

    /// <summary>The left and top edges of the pink square holding (x, y): straight runs, past its rounded corners.</summary>
    private static (int Left, int Top) FillEdges(Frame f, int x, int y)
    {
        var left = x;
        while (IsPink(f, left - 1, y)) left--;
        var top = y;
        while (IsPink(f, x, top - 1)) top--;
        return (left, top);
    }

    private static bool IsPinkButton(Frame f, QuickSlot s) => IsPinkBlock(f, s.Box.X + FillLeft, s.Box.Y + FillTop);

    /// <summary>
    /// Whether a slot of the pad shows a pink button (an action or nothing; no count to read) rather than an item.
    /// <paramref name="x"/>, <paramref name="y"/>: the slot box's top left in <paramref name="f"/>.
    /// </summary>
    public static bool ShowsButton(Frame f, int x, int y) => IsPinkBlock(f, x + FillLeft, y + FillTop);

    /// <summary>The top-left part of a pink square (labels sit at the bottom right).</summary>
    private static bool IsPinkBlock(Frame f, int x, int y)
    {
        int pink = 0, all = 0;
        for (var yy = y + 1; yy < y + 12; yy += 2)
        for (var xx = x + 1; xx < x + 14; xx += 2)
        {
            all++;
            if (IsPink(f, xx, yy)) pink++;
        }
        return pink * 10 >= all * 9;
    }

    private static bool IsPink(Frame f, int x, int y)
    {
        if (x < 0 || y < 0 || x >= f.Width || y >= f.Height) return false;
        var (b, g, r) = f.Pixel(x, y);
        return Math.Abs(r - Pink.R) + Math.Abs(g - Pink.G) + Math.Abs(b - Pink.B) <= PinkTolerance;
    }
}
