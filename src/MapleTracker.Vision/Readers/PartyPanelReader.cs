using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>One member's row of the party panel: where its HP bar is, and whether the bar is lit (red).</summary>
/// <param name="Fill">The share of the bar that is red: about the member's HP; 0 for a grey bar.</param>
public sealed record PartyPanelRow(PixelRect Bar, bool Lit, double Fill);

public sealed record PartyPanelReading(IReadOnlyList<PartyPanelRow> Rows)
{
    public int Members => Rows.Count;

    /// <summary>Rows with a lit HP bar, your own included: members on your map and channel.</summary>
    public int Lit => Rows.Count(r => r.Lit);

    /// <summary>"2 rows, 1 lit" (diagnostics).</summary>
    public override string ToString() => $"{Members} rows, {Lit} lit";
}

/// <summary>
/// Reads the party panel under or beside the minimap (docs/PARTY-EXP-PLAN.md, 3.2 signal 0): one row per member with a
/// star for the leader, the name and an HP bar. Your own bar is red; a member who can't share your EXP (another map
/// or channel, or offline) has an empty grey bar. Found by its HP bars only, no text: each is a black-outlined box
/// (≈ 65 × 11 at 1366×768) with a white line inside top and bottom, the bars one above the other at a fixed step.
/// <para>Seen 2026-12-01/02 (1366×768, and 1920×1080 shrunk back): bars at x 95, 65 wide, rows 17 px apart, both
/// with the minimap expanded and collapsed. A member on your map is expected to show a red bar like yours: not yet
/// seen (docs/PARTY-EXP-PLAN.md, Step 0).</para>
/// </summary>
public static class PartyPanelReader
{
    private const int MinWidth = 50, MaxWidth = 100;
    private const int Height = 10; // outline to outline
    private const int MinStep = 14, MaxStep = 24;

    /// <summary>
    /// Where to look: the minimap window and beside it, from the top of the window down far enough for a tall minimap
    /// and a few rows. The panel sits under the minimap (2026-12-02) or to its right at the top edge (2026-12-06,
    /// bars at x ≈ 316 at 1366×768), so both are covered. Without the minimap's title nothing is looked for (empty).
    /// </summary>
    public static PixelRect SearchArea(TextLine? minimapTitle, int frameWidth, int frameHeight)
    {
        if (minimapTitle is null) return default;
        var t = minimapTitle.Box;
        return PixelRect.FromEdges(t.X - 20, 0, t.X + 480, t.Y + 420).ClampTo(frameWidth, frameHeight);
    }

    /// <summary>
    /// The panel in a copy of the search area, or null when there is none: no party, or something covers it (the
    /// caller doesn't look while the inventory is open or on a loading screen).
    /// </summary>
    public static PartyPanelReading? Read(Frame frame)
    {
        var bars = new List<PartyPanelRow>();
        for (var y = 0; y + Height < frame.Height; y++)
        {
            var x = 0;
            while (x < frame.Width)
            {
                if (!TopOutline(frame, x, y))
                {
                    x++;
                    continue;
                }
                var start = x;
                while (x < frame.Width && TopOutline(frame, x, y)) x++;
                if (x - start is >= MinWidth and <= MaxWidth && Bar(frame, start, y, x - start) is { } bar &&
                    !bars.Any(b => Overlaps(b.Bar, bar.Bar)))
                    bars.Add(bar);
            }
        }
        return Panel(bars);
    }

    /// <summary>The longest run of bars in one column at a steady step (the topmost of equals): the panel.</summary>
    private static PartyPanelReading? Panel(List<PartyPanelRow> bars)
    {
        List<PartyPanelRow>? best = null;
        foreach (var first in bars.OrderBy(b => b.Bar.Y))
        {
            var rows = new List<PartyPanelRow> { first };
            foreach (var next in bars.Where(b => b.Bar.Y > first.Bar.Y).OrderBy(b => b.Bar.Y))
            {
                if (Math.Abs(next.Bar.X - first.Bar.X) > 2 || Math.Abs(next.Bar.Width - first.Bar.Width) > 3) continue;
                var step = next.Bar.Y - rows[^1].Bar.Y;
                if (step > MaxStep) break;
                if (step >= MinStep && (rows.Count < 2 || Math.Abs(step - (rows[1].Bar.Y - rows[0].Bar.Y)) <= 1)) rows.Add(next);
            }
            if (best is null || rows.Count > best.Count) best = rows;
        }
        return best is null ? null : new PartyPanelReading(best);
    }

    /// <summary>
    /// A bar whose top outline starts at (x, y): the bottom outline <see cref="Height"/> rows down, white lines just
    /// inside both. Lit when its inside has red.
    /// </summary>
    private static PartyPanelRow? Bar(Frame f, int x, int y, int width)
    {
        var bottom = y + Height;
        var dark = 0;
        for (var i = x; i < x + width; i++)
            if (Dark(f, i, bottom) || Outline(f, i, bottom, inside: -1)) dark++;
        if (dark < width * 0.8) return null;
        if (MeanLuminance(f, x + 2, x + width - 2, y + 1) < 160 || MeanLuminance(f, x + 2, x + width - 2, bottom - 1) < 160)
            return null;

        int red = 0, inside = 0;
        for (var yy = y + 2; yy <= bottom - 2; yy++)
        for (var xx = x + 2; xx < x + width - 2; xx++)
        {
            inside++;
            var (b, g, r) = f.Pixel(xx, yy);
            if (r >= 140 && r - g >= 80 && r - b >= 80) red++;
        }
        var fill = inside == 0 ? 0 : red / (double)inside;
        return new PartyPanelRow(new PixelRect(x, y, width, Height + 1), red >= 3, fill);
    }

    /// <summary>The top outline of a bar: black, or see-through grey over bright scenery (<see cref="Outline"/>).</summary>
    private static bool TopOutline(Frame f, int x, int y) => Dark(f, x, y) || Outline(f, x, y, inside: 1);

    /// <summary>
    /// A bar's outline over bright scenery: it is see-through, so over the yellow cave of the Ant Tunnel it is up to
    /// (76, 74, 62) rather than black (2026-12-06), and broken bars were missed. Still grey, and far darker than the
    /// white line just inside it (<paramref name="inside"/>: the row step towards the bar's inside).
    /// </summary>
    private static bool Outline(Frame f, int x, int y, int inside)
    {
        var (b, g, r) = f.Pixel(x, y);
        if (Math.Max(r, Math.Max(g, b)) > 100) return false;
        var (b2, g2, r2) = f.Pixel(x, y + inside);
        return 0.299 * r2 + 0.587 * g2 + 0.114 * b2 - (0.299 * r + 0.587 * g + 0.114 * b) >= 80;
    }

    /// <summary>Black or nearly: the outline (red, which is dark by luminance, isn't).</summary>
    private static bool Dark(Frame f, int x, int y)
    {
        var (b, g, r) = f.Pixel(x, y);
        return Math.Max(r, Math.Max(g, b)) <= 70;
    }

    private static double MeanLuminance(Frame f, int from, int to, int y)
    {
        if (to <= from) return 0;
        double sum = 0;
        for (var x = from; x < to; x++)
        {
            var (b, g, r) = f.Pixel(x, y);
            sum += 0.299 * r + 0.587 * g + 0.114 * b;
        }
        return sum / (to - from);
    }

    private static bool Overlaps(PixelRect a, PixelRect b) =>
        a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;
}
