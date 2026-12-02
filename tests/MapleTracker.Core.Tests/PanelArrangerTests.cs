using MapleTracker.Core.Layout;
using MapleTracker.Core.Settings;

namespace MapleTracker.Core.Tests;

public class PanelArrangerTests
{
    private const int Gap = 8;
    private static readonly PanelBox Game = new(0, 0, 1280, 720);

    private static PanelSlot At(string id, int x, int y, int w, int h, bool visible = true) =>
        new(id, visible, w, h, new PanelLayout { OffsetX = x, OffsetY = y });

    private static PanelSlot Under(string id, string below, int dx, int w, int h, bool visible = true) =>
        new(id, visible, w, h, new PanelLayout { OffsetX = dx, Below = below });

    [Fact]
    public void A_panel_hanging_under_another_follows_its_height_both_ways()
    {
        PanelSlot[] small = [At("exp", 100, 50, 200, 100), Under("kills", "exp", 0, 200, 80)];
        PanelSlot[] tall = [At("exp", 100, 50, 200, 300), Under("kills", "exp", 0, 200, 80)];

        Assert.Equal(new PanelBox(100, 158, 200, 80), PanelArranger.Arrange(small, Gap)["kills"]);
        Assert.Equal(new PanelBox(100, 358, 200, 80), PanelArranger.Arrange(tall, Gap)["kills"]);
    }

    [Fact]
    public void A_growing_panel_pushes_the_panel_below_it_down_and_lets_it_come_back()
    {
        PanelSlot[] Panels(int dropsHeight) => [At("drops", 10, 100, 220, dropsHeight), At("profit", 30, 300, 200, 90)];

        Assert.Equal(300, PanelArranger.Arrange(Panels(120), Gap)["profit"].Y);  // room enough: stays put
        Assert.Equal(458, PanelArranger.Arrange(Panels(350), Gap)["profit"].Y);  // drops grew into it: pushed
        Assert.Equal(300, PanelArranger.Arrange(Panels(150), Gap)["profit"].Y);  // shrank again: back
    }

    [Fact]
    public void Pushing_carries_on_down_a_column_but_leaves_other_columns_alone()
    {
        PanelSlot[] panels =
        [
            At("exp", 0, 0, 200, 400),
            At("mesos", 0, 300, 200, 100),
            At("drops", 0, 420, 200, 100),
            At("kills", 900, 300, 200, 100),
        ];
        var placed = PanelArranger.Arrange(panels, Gap);

        Assert.Equal(408, placed["mesos"].Y);
        Assert.Equal(516, placed["drops"].Y);
        Assert.Equal(300, placed["kills"].Y);
    }

    [Fact]
    public void A_hidden_panel_takes_no_room_in_a_stack()
    {
        PanelSlot[] panels =
        [
            At("exp", 0, 0, 200, 100),
            Under("map", "exp", 0, 200, 60, visible: false),
            Under("kills", "map", 0, 200, 80),
        ];
        Assert.Equal(108, PanelArranger.Arrange(panels, Gap)["kills"].Y);
    }

    [Fact]
    public void Panels_hanging_under_each_other_in_a_loop_still_get_a_place()
    {
        PanelSlot[] panels = [Under("a", "b", 0, 100, 50), Under("b", "a", 0, 100, 50)];
        var placed = PanelArranger.Arrange(panels, Gap);
        Assert.Equal(2, placed.Count);
        Assert.False(placed["a"].Y < placed["b"].Bottom && placed["b"].Y < placed["a"].Bottom); // and they don't overlap
    }

    [Fact]
    public void Dragging_near_a_panel_snaps_under_it_and_lines_up_its_left_edge()
    {
        var exp = new PanelBox(100, 50, 200, 120);
        var result = PanelArranger.Snap(new PanelBox(106, 183, 180, 90), [("exp", exp)], Game, grid: 8, Gap, threshold: 12);

        Assert.Equal(new SnapResult(100, 178, "exp"), result);
    }

    [Fact]
    public void Dragging_next_to_a_panel_snaps_beside_it_without_hanging_under_it()
    {
        var exp = new PanelBox(100, 50, 200, 120);
        var result = PanelArranger.Snap(new PanelBox(311, 53, 180, 90), [("exp", exp)], Game, grid: 8, Gap, threshold: 12);

        Assert.Equal(new SnapResult(308, 50, null), result);
    }

    [Fact]
    public void Far_from_other_panels_it_snaps_to_the_grid()
    {
        var exp = new PanelBox(100, 50, 200, 120);
        var result = PanelArranger.Snap(new PanelBox(603, 405, 180, 90), [("exp", exp)], Game, grid: 8, Gap, threshold: 12);

        Assert.Equal(new SnapResult(600, 408, null), result);
    }

    [Fact]
    public void It_snaps_to_the_game_window_edges()
    {
        var result = PanelArranger.Snap(new PanelBox(1085, 3, 180, 90), [], Game, grid: 8, Gap, threshold: 12);

        Assert.Equal(new SnapResult(1280 - Gap - 180, Gap, null), result);
    }

    [Fact]
    public void A_panel_moves_together_with_the_panels_hanging_under_it()
    {
        var group = PanelArranger.WithHangers("exp", [("exp", null), ("mesos", "exp"), ("drops", "mesos"), ("kills", null)]);
        Assert.Equal(["drops", "exp", "mesos"], group.Order());
    }
}
