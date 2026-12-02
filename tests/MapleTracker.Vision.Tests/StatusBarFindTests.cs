using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

/// <summary>Finding the status bar from OCR words, without screenshots.</summary>
public class StatusBarFindTests
{
    private static TextLine Line(params (string Text, int X, int Y)[] words) =>
        new(string.Join(' ', words.Select(w => w.Text)),
            words.Select(w => new TextWord(w.Text, new PixelRect(w.X, w.Y, 6 * w.Text.Length, 9))).ToList());

    [Fact]
    public void Prefers_the_EXP_label_with_HP_and_MP_next_to_it()
    {
        // The real status bar, and lower down "You received EXP" (pickup log, or a panel in a capture).
        var lines = new[]
        {
            Line(("HP[774/880]", 503, 738), ("MP[50/407]", 612, 738), ("EXP", 724, 738)),
            Line(("No", 1125, 753), ("kills", 1145, 753), ("received", 1250, 753), ("EXP", 1348, 753)),
        };
        var layout = StatusBarReader.Find(lines, 1366, 768);
        Assert.NotNull(layout);
        Assert.InRange(layout.Exp.X, 700, 730);
        Assert.NotNull(layout.Hp);
        Assert.NotNull(layout.Mp);
    }

    [Fact]
    public void Takes_a_lone_EXP_label_when_nothing_better_is_there()
    {
        var layout = StatusBarReader.Find([Line(("EXP", 724, 738))], 1366, 768);
        Assert.NotNull(layout);
        Assert.Null(layout.Hp);
    }
}
