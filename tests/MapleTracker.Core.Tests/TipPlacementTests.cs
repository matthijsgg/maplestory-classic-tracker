using MapleTracker.Core.Layout;
using Xunit;

namespace MapleTracker.Core.Tests;

public class TipPlacementTests
{
    private static readonly PanelBox Screen = new(0, 0, 1920, 1040);

    [Fact]
    public void Below_and_right_of_the_cursor() => Assert.Equal((116, 120), TipPlacement.Beside(100, 100, 300, 80, Screen));

    [Fact]
    public void Flipped_at_the_right_and_bottom_edges() =>
        Assert.Equal((1900 - 8 - 300, 1000 - 8 - 80), TipPlacement.Beside(1900, 1000, 300, 80, Screen));

    [Theory]
    [InlineData(1900, 500, 300, 700)] // fits neither below nor above the cursor
    [InlineData(200, 1070, 1800, 80)] // neither right nor left; the cursor is over the taskbar
    public void Always_on_the_screen(int x, int y, int w, int h)
    {
        var (left, top) = TipPlacement.Beside(x, y, w, h, Screen);

        Assert.InRange(left, 0, 1920 - w);
        Assert.InRange(top, 0, 1040 - h);
    }

    [Fact]
    public void On_a_second_screen_left_of_the_first() =>
        Assert.Equal((-20 - 8 - 300, 120), TipPlacement.Beside(-20, 100, 300, 80, new PanelBox(-1920, 0, 1920, 1080)));
}
