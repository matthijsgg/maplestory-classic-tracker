using MapleTracker.Core.Diagnostics;
using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Tests;

public class PickupScoreTests
{
    private static List<PickupEvent> Messages(params string[] lines) =>
        lines.Select(l => PickupScore.ParseDescription(l)!).ToList();

    [Fact]
    public void Describes_and_parses_messages()
    {
        foreach (var text in new[] { "Exp 10", "Mesos 14", "Item 1 Tree Branch", "Item 3 Green Mushroo" })
            Assert.Equal(text, PickupScore.Describe(PickupScore.ParseDescription(text)!));
        Assert.Null(PickupScore.ParseDescription("Item 1"));
        Assert.Null(PickupScore.ParseDescription("Exp ten"));
        Assert.Null(PickupScore.ParseDescription("Gold 5"));
    }

    [Fact]
    public void Counts_right_missed_and_extra_in_order()
    {
        var truth = Messages("Exp 10", "Mesos 14", "Item 1 Tree Branch", "Exp 10", "Mesos 20");
        var counted = Messages("Exp 10", "Mesos 14", "Mesos 14", "Item 1 Tree Bran?", "Mesos 20", "Exp 6");
        var score = PickupScore.Compare(truth, counted);
        Assert.Equal(4, score.Right);   // Exp 10, Mesos 14, Tree Branch (misread name), Mesos 20
        Assert.Equal(1, score.Missed);  // the second Exp 10
        Assert.Equal(2, score.Extra);   // the double Mesos 14, Exp 6
        Assert.Equal(1, score.Items);
        Assert.Equal(0, score.NamesExact);
        Assert.Equal(0.8, score.Accuracy, 3);
    }

    [Fact]
    public void A_different_amount_or_item_is_not_a_match()
    {
        var score = PickupScore.Compare(Messages("Exp 10", "Item 1 Maple Leaf"), Messages("Exp 16", "Item 2 Maple Leaf"));
        Assert.Equal(0, score.Right);
        Assert.Equal(2, score.Missed);
        Assert.Equal(2, score.Extra);
    }

    [Fact]
    public void Empty_truth_is_full_accuracy()
    {
        Assert.Equal(1, PickupScore.Compare([], []).Accuracy);
    }
}
