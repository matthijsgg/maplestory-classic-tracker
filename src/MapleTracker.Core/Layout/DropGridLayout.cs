namespace MapleTracker.Core.Layout;

/// <summary>
/// How the overlay's Drops grid is laid out: one cell per item (not per pickup), filling the panel's width. (The
/// stats window shows every item at full size, as many to a row as fit its width, and scrolls.)
/// </summary>
/// <param name="Columns">Cells per row.</param>
/// <param name="Rows">Rows of cells, never an empty one.</param>
/// <param name="CellSize">Room per cell (gap included) in px at the default font size (12); it follows the font size setting.</param>
/// <param name="Shown">How many items get a cell, most valuable first.</param>
/// <param name="More">Items without a cell, counted in a last "+N" cell; 0 for none.</param>
public sealed record DropGridLayout(int Columns, int Rows, double CellSize, int Shown, int More)
{
    /// <summary>The smallest room for a full-size cell: an item icon (about 27 × 30 px), a border and a gap.</summary>
    public const double FullCell = 34;

    /// <summary>The smallest room at which an item still reads.</summary>
    public const double SmallCell = 26;

    /// <summary>Rows at full size before the cells shrink, and rows of small cells before "+N".</summary>
    public const int FullRows = 4, SmallRows = 5;

    /// <summary>
    /// The width inside an overlay panel at the default font size: the panel's fixed width (15 × font size, PanelWindow.FullWidthEm) less its
    /// padding (2 × font size).
    /// </summary>
    public const double PanelWidth = 156;

    /// <summary>
    /// The overlay (panels are click-through, so no scrollbar or pages). The cells fill the panel's width: as many
    /// full-size cells to a row as fit, for up to <see cref="FullRows"/> rows; with more items, as many small cells as
    /// fit, for up to <see cref="SmallRows"/> rows; beyond that, the most valuable and a last "+N" cell.
    /// </summary>
    /// <param name="items">Distinct items picked up.</param>
    /// <param name="width">The room across, at the default font size.</param>
    public static DropGridLayout Overlay(int items, double width = PanelWidth)
    {
        var full = Math.Max(1, (int)(width / FullCell));
        var small = Math.Max(full, (int)(width / SmallCell));
        if (items <= full * FullRows) return new DropGridLayout(full, Ceiling(items, full), width / full, items, 0);
        var cells = small * SmallRows;
        return items <= cells
            ? new DropGridLayout(small, Ceiling(items, small), width / small, items, 0)
            : new DropGridLayout(small, SmallRows, width / small, cells - 1, items - (cells - 1));
    }

    private static int Ceiling(int n, int per) => (n + per - 1) / per;
}
