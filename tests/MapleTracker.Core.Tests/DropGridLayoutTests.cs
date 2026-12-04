using MapleTracker.Core.Layout;

namespace MapleTracker.Core.Tests;

/// <summary>The Drops grid (docs/MAPLESTORY-IO-PLAN.md, step 9): one cell per distinct item, as wide as the panel.</summary>
public class DropGridLayoutTests
{
    [Theory]
    [InlineData(0, 4, 0, 0, 0)]
    [InlineData(1, 4, 1, 1, 0)]
    [InlineData(4, 4, 1, 4, 0)]
    [InlineData(5, 4, 2, 5, 0)]   // never an empty row
    [InlineData(16, 4, 4, 16, 0)]
    [InlineData(17, 6, 3, 17, 0)] // shrinks
    [InlineData(30, 6, 5, 30, 0)]
    [InlineData(31, 6, 5, 29, 2)] // then stops: 29 and "+2"
    [InlineData(60, 6, 5, 29, 31)]
    public void The_overlay_grid_shrinks_then_stops(int items, int columns, int rows, int shown, int more)
    {
        var l = DropGridLayout.Overlay(items);
        Assert.Equal((columns, rows, shown, more), (l.Columns, l.Rows, l.Shown, l.More));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(40)]
    public void The_cells_fill_the_panels_width(int items)
    {
        var l = DropGridLayout.Overlay(items);
        Assert.Equal(DropGridLayout.PanelWidth, l.Columns * l.CellSize, 3);
        Assert.True(l.CellSize >= DropGridLayout.SmallCell);
    }

    [Fact]
    public void The_overlay_grid_never_grows_past_its_largest_size()
    {
        for (var n = 0; n <= 200; n++)
        {
            var l = DropGridLayout.Overlay(n);
            Assert.True(l.Rows * l.CellSize <= DropGridLayout.PanelWidth, $"{n} items: {l}");
            Assert.Equal(n, l.Shown + l.More);
            Assert.True(l.Shown + (l.More > 0 ? 1 : 0) <= l.Columns * l.Rows);
        }
    }

    [Fact]
    public void A_wider_panel_gets_more_columns()
    {
        Assert.Equal(5, DropGridLayout.Overlay(10, width: 180).Columns);
    }
}
