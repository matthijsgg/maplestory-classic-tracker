using MapleTracker.Core.Settings;

namespace MapleTracker.Core.Layout;

/// <summary>A panel's place, in screen pixels relative to the game window's client area.</summary>
public readonly record struct PanelBox(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <summary>One overlay panel as the arranger sees it. A hidden panel keeps its place but takes no room.</summary>
public sealed record PanelSlot(string Id, bool Visible, int Width, int Height, PanelLayout Layout);

/// <summary>Where a dragged panel lands: <see cref="Below"/> is the panel it now hangs under, if any.</summary>
public readonly record struct SnapResult(int X, int Y, string? Below);

/// <summary>
/// Places the overlay panels and snaps them while they are dragged.
/// <list type="bullet">
/// <item>A panel placed under another one hangs under it (<see cref="PanelLayout.Below"/>): it stays a gap
/// below it however tall that panel gets, and moves with it.</item>
/// <item>No panel overlaps a panel above it: when a panel grows (more drops, more kill lines), panels below it
/// that it would run into are pushed down, and come back when it shrinks.</item>
/// <item>While dragging, a panel snaps to the edges of nearby panels and of the game window, otherwise to a grid.</item>
/// </list>
/// </summary>
public static class PanelArranger
{
    /// <summary>Positions of all panels (visible or not), relative to the game window.</summary>
    /// <param name="flow">False while dragging: only panels hanging under the dragged one follow it.</param>
    public static Dictionary<string, PanelBox> Arrange(IReadOnlyList<PanelSlot> panels, int gap, bool flow = true)
    {
        var byId = panels.ToDictionary(p => p.Id);
        var placed = new Dictionary<string, PanelBox>();

        PanelBox Resolve(PanelSlot p, int depth)
        {
            if (placed.TryGetValue(p.Id, out var known)) return known;
            var height = p.Visible ? p.Height : 0;
            PanelBox box;
            // depth stops a loop of panels hanging under each other (hand-edited settings): the last one is placed freely.
            if (depth < panels.Count && p.Layout.Below is { } parentId && byId.TryGetValue(parentId, out var parent) && parent != p)
            {
                var above = Resolve(parent, depth + 1);
                box = new PanelBox(above.X + (int)p.Layout.OffsetX, above.Bottom + (above.Height > 0 ? gap : 0), p.Width, height);
            }
            else
            {
                box = new PanelBox((int)p.Layout.OffsetX, (int)p.Layout.OffsetY, p.Width, height);
            }
            placed[p.Id] = box;
            return box;
        }

        foreach (var p in panels) Resolve(p, 0);
        if (!flow) return placed;

        // Top to bottom: push each panel below any panel above it that it would overlap.
        var done = new List<PanelBox>();
        foreach (var p in panels.Where(p => p.Visible && p.Height > 0).OrderBy(p => placed[p.Id].Y).ThenBy(p => placed[p.Id].X))
        {
            var box = placed[p.Id];
            bool moved;
            do
            {
                moved = false;
                foreach (var other in done)
                {
                    if (!OverlapX(box, other) || box.Y >= other.Bottom + gap || box.Bottom <= other.Y) continue;
                    box = box with { Y = other.Bottom + gap };
                    moved = true;
                }
            }
            while (moved);
            placed[p.Id] = box;
            done.Add(box);
        }

        return placed;
    }

    /// <summary>
    /// Where a dragged panel at <paramref name="moving"/> should land. Edges of <paramref name="others"/> and of
    /// <paramref name="area"/> (the game window) within <paramref name="threshold"/> win; otherwise the grid.
    /// </summary>
    public static SnapResult Snap(PanelBox moving, IReadOnlyList<(string Id, PanelBox Box)> others, PanelBox area,
        int grid, int gap, int threshold)
    {
        var xs = new List<(int Value, string? Below)>
        {
            (area.X + gap, null),
            (area.Right - gap - moving.Width, null),
        };
        var ys = new List<(int Value, string? Below)>
        {
            (area.Y + gap, null),
            (area.Bottom - gap - moving.Height, null),
        };
        foreach (var (id, o) in others)
        {
            if (o.Width <= 0 || o.Height <= 0) continue;
            var reach = threshold + gap;
            if (Near(moving.Y, moving.Bottom, o.Y, o.Bottom, reach))
            {
                xs.Add((o.X, null));                          // left edges in line
                xs.Add((o.Right - moving.Width, null));       // right edges in line
                xs.Add((o.Right + gap, null));                // to the right of it
                xs.Add((o.X - gap - moving.Width, null));     // to the left of it
            }
            if (Near(moving.X, moving.Right, o.X, o.Right, reach))
            {
                ys.Add((o.Y, null));                          // tops in line
                ys.Add((o.Bottom - moving.Height, null));     // bottoms in line
                ys.Add((o.Bottom + gap, id));                 // under it: hangs under it from now on
                ys.Add((o.Y - gap - moving.Height, null));    // above it
            }
        }

        var (x, _) = Closest(moving.X, xs, threshold) ?? (Grid(moving.X - area.X, grid) + area.X, null);
        var (y, below) = Closest(moving.Y, ys, threshold) ?? (Grid(moving.Y - area.Y, grid) + area.Y, null);
        return new SnapResult(x, y, below);
    }

    /// <summary>The panel and every panel hanging under it, directly or through others.</summary>
    public static HashSet<string> WithHangers(string id, IEnumerable<(string Id, string? Below)> layouts)
    {
        var all = layouts.ToList();
        var group = new HashSet<string> { id };
        bool grew;
        do
        {
            grew = false;
            foreach (var (child, below) in all)
                if (below is not null && group.Contains(below) && group.Add(child)) grew = true;
        }
        while (grew);
        return group;
    }

    private static (int, string?)? Closest(int value, List<(int Value, string? Below)> candidates, int threshold)
    {
        (int, string?)? best = null;
        var bestDistance = threshold + 1;
        foreach (var c in candidates)
        {
            var d = Math.Abs(c.Value - value);
            if (d < bestDistance)
            {
                best = c;
                bestDistance = d;
            }
        }
        return best;
    }

    private static int Grid(int value, int grid) => grid <= 1 ? value : (int)Math.Round(value / (double)grid) * grid;

    private static bool OverlapX(PanelBox a, PanelBox b) => a.X < b.Right && b.X < a.Right;

    /// <summary>Two ranges overlap or lie within <paramref name="reach"/> of each other.</summary>
    private static bool Near(int a1, int a2, int b1, int b2, int reach) => a1 < b2 + reach && b1 < a2 + reach;
}
