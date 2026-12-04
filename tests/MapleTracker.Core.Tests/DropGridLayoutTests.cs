using MapleTracker.Core.Layout;

namespace MapleTracker.Core.Tests;

/// <summary>The Drops grid (docs/MAPLESTORY-IO-PLAN.md, step 9).</summary>
public class DropGridLayoutTests
{
    [Theory]
    [InlineData(0, 3, 0, 32, 0, 0)]
    [InlineData(1, 3, 1, 32, 1, 0)]
    [InlineData(3, 3, 1, 32, 3, 0)]
    [InlineData(4, 3, 2, 32, 4, 0)]   // never an empty row
    [InlineData(7, 3, 3, 32, 7, 0)]
    [InlineData(12, 3, 4, 32, 12, 0)]
    [InlineData(13, 4, 4, 24, 13, 0)] // shrinks
    [InlineData(20, 4, 5, 24, 20, 0)]
    [InlineData(21, 4, 5, 24, 19, 2)] // then stops: 19 and "+2"
    [InlineData(40, 4, 5, 24, 19, 21)]
    public void The_overlay_grid_shrinks_then_stops(int items, int columns, int rows, double cell, int shown, int more)
    {
        Assert.Equal(new DropGridLayout(columns, rows, cell, shown, more), DropGridLayout.Overlay(items));
    }

    [Fact]
    public void The_overlay_grid_never_grows_past_its_largest_size()
    {
        for (var n = 0; n <= 200; n++)
        {
            var l = DropGridLayout.Overlay(n);
            Assert.True(l.Columns * l.CellSize <= 4 * 32 && l.Rows * l.CellSize <= 4 * 32, $"{n} items: {l}");
            Assert.Equal(n, l.Shown + l.More);
            Assert.True(l.Shown + (l.More > 0 ? 1 : 0) <= l.Columns * l.Rows);
        }
    }
}
