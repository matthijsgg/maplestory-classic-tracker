namespace MapleTracker.Core.Layout;

/// <summary>
/// How the overlay's Drops grid is laid out. (The stats window shows every item at full size, as many to a row as fit
/// its width, and scrolls.)
/// </summary>
/// <param name="Columns">Cells per row.</param>
/// <param name="Rows">Rows of cells, never an empty one.</param>
/// <param name="CellSize">Cell size in px at the default font size (12); it follows the font size setting.</param>
/// <param name="Shown">How many items get a cell, most picked up first.</param>
/// <param name="More">Items without a cell, counted in a last "+N" cell; 0 for none.</param>
public sealed record DropGridLayout(int Columns, int Rows, double CellSize, int Shown, int More)
{
    /// <summary>A full-size cell: an item icon (about 27 × 30 px) with room around it.</summary>
    public const double FullCell = 32;

    /// <summary>The smallest cell at which an item still reads.</summary>
    public const double SmallCell = 24;

    /// <summary>The overlay's grid stops growing at this many cells: 4 × 5.</summary>
    public const int MaxOverlayCells = 20;

    /// <summary>
    /// The overlay (panels are click-through, so no scrollbar or pages): up to 12 items in 3 columns at full size, up
    /// to 20 in 4 columns at the small size, and beyond that the 19 most picked up and a "+N" cell.
    /// </summary>
    public static DropGridLayout Overlay(int items)
    {
        if (items <= 0) return new DropGridLayout(3, 0, FullCell, 0, 0);
        if (items <= 12) return new DropGridLayout(3, Ceiling(items, 3), FullCell, items, 0);
        if (items <= MaxOverlayCells) return new DropGridLayout(4, Ceiling(items, 4), SmallCell, items, 0);
        return new DropGridLayout(4, 5, SmallCell, MaxOverlayCells - 1, items - (MaxOverlayCells - 1));
    }

    private static int Ceiling(int n, int per) => (n + per - 1) / per;
}
