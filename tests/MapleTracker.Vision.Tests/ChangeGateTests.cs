using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Tests;

public class ChangeGateTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(250);

    /// <summary>A dark 200×60 area, optionally with "text" (thin white strokes) in a few rows, and a smooth bright patch.</summary>
    private static Frame Area(int lines = 0, int shift = 0, bool brightPatch = false, byte background = 30)
    {
        const int w = 200, h = 60;
        var px = new byte[w * h * 4];
        void Set(int x, int y, byte v)
        {
            var i = (y * w + x) * 4;
            px[i] = px[i + 1] = px[i + 2] = v;
            px[i + 3] = 255;
        }
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            Set(x, y, background);
        if (brightPatch)
            for (var y = 0; y < 20; y++)
            for (var x = 120; x < 200; x++)
                Set(x, y, 235); // like a cloud: bright but no edges inside
        for (var line = 0; line < lines; line++)
        {
            var top = 50 - line * 12 - shift;
            for (var x = 10; x < 110; x += 4) // vertical strokes, 1 px wide: letters
            for (var y = top; y < top + 8; y++)
                if (y is >= 0 and < h) Set(x, y, 245);
        }
        return new Frame(w, h, px);
    }

    [Fact]
    public void Signature_sees_text_strokes_but_not_smooth_bright_areas()
    {
        // The 80×20 bright patch (1,600 pixels) only counts along its rim, where it meets the dark background.
        var patch = TextSignature.Of(Area(brightPatch: true)).Total;
        Assert.InRange(patch, 1, 2 * (80 + 20) * 2);
        // 25 strokes of 8 pixels: every stroke pixel is a text edge.
        Assert.Equal(200, TextSignature.Of(Area(lines: 1)).Total);
        // A uniform area has none.
        Assert.Equal(0, TextSignature.Of(Area()).Total);
    }

    [Fact]
    public void A_new_line_is_a_gain_and_fading_is_only_a_loss()
    {
        var one = TextSignature.Of(Area(lines: 1));
        var two = TextSignature.Of(Area(lines: 2));
        var none = TextSignature.Of(Area());

        var (gained, lost) = two.Compare(one)!.Value;
        Assert.True(gained >= 200);
        Assert.Equal(0, lost);

        (gained, lost) = none.Compare(one)!.Value;
        Assert.Equal(0, gained);
        Assert.True(lost >= 200);

        Assert.Null(TextSignature.Of(new Frame(10, 10, new byte[400])).Compare(one));
    }

    [Fact]
    public void Unchanged_area_is_read_only_at_the_longest_interval()
    {
        var gate = new ChangeGate("t", Tick, TimeSpan.FromSeconds(1), threshold: 3);
        var reads = new List<int>();
        for (var i = 0; i < 12; i++)
            if (gate.ShouldRead(Area(lines: 1), T0 + Tick * i)) reads.Add(i);
        Assert.Equal([0, 4, 8], reads); // first look, then once a second
    }

    [Fact]
    public void A_change_is_read_at_the_next_check()
    {
        var gate = new ChangeGate("t", Tick, TimeSpan.FromSeconds(1), threshold: 3);
        Assert.True(gate.ShouldRead(Area(lines: 1), T0));
        Assert.False(gate.ShouldRead(Area(lines: 1), T0 + Tick));
        Assert.True(gate.ShouldRead(Area(lines: 2), T0 + Tick * 2));
        Assert.False(gate.ShouldRead(Area(lines: 2), T0 + Tick * 3));
    }

    [Fact]
    public void Gains_only_ignores_fading_but_not_scrolling()
    {
        var gate = new ChangeGate("t", Tick, TimeSpan.FromSeconds(5), threshold: 30, gainsOnly: true);
        Assert.True(gate.ShouldRead(Area(lines: 2), T0));
        Assert.False(gate.ShouldRead(Area(lines: 1), T0 + Tick));            // top line faded out
        Assert.True(gate.ShouldRead(Area(lines: 2, shift: 6), T0 + Tick * 2)); // a new line pushed the old one up
    }

    [Fact]
    public void Read_again_after_a_change_so_the_value_can_be_confirmed()
    {
        var gate = new ChangeGate("t", Tick, TimeSpan.FromSeconds(1), threshold: 3, readAgainAfterChange: true);
        Assert.True(gate.ShouldRead(Area(lines: 1), T0));
        Assert.True(gate.ShouldRead(Area(lines: 1), T0 + Tick)); // confirmation of the first value
        Assert.False(gate.ShouldRead(Area(lines: 1), T0 + Tick * 2));
        Assert.True(gate.ShouldRead(Area(lines: 2), T0 + Tick * 3));
        Assert.True(gate.ShouldRead(Area(lines: 2), T0 + Tick * 4));
        Assert.False(gate.ShouldRead(Area(lines: 2), T0 + Tick * 5));
    }

    [Fact]
    public void A_change_waits_for_the_shortest_interval_but_is_not_forgotten()
    {
        var gate = new ChangeGate("t", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), threshold: 3);
        Assert.True(gate.ShouldRead(Area(lines: 1), T0));
        Assert.False(gate.ShouldRead(Area(lines: 2), T0 + Tick));     // changed, but too soon
        Assert.False(gate.ShouldRead(Area(lines: 2), T0 + Tick * 2));
        Assert.True(gate.ShouldRead(Area(lines: 2), T0 + Tick * 4));  // one second after the last read
    }

    [Fact]
    public void Busy_scenery_backs_off_until_something_is_found()
    {
        var backoff = TimeSpan.FromMilliseconds(750);
        var gate = new ChangeGate("t", Tick, TimeSpan.FromSeconds(5), threshold: 30, gainsOnly: true, backoffInterval: backoff);
        var t = T0;
        for (var i = 0; i < 8; i++)
        {
            Assert.True(gate.ShouldRead(Area(lines: 1, shift: i % 2 * 6), t)); // "changes" every check
            gate.ReadDone(TimeSpan.FromMilliseconds(40), foundSomething: false);
            t += Tick;
        }
        Assert.Equal(backoff, gate.MinInterval);
        Assert.False(gate.ShouldRead(Area(lines: 1, shift: 6), t));

        gate.ReadDone(TimeSpan.FromMilliseconds(40), foundSomething: true);
        Assert.Equal(Tick, gate.MinInterval);

        var stats = gate.TakeStats();
        Assert.Equal(9, stats.Checks);
        Assert.Equal(8, stats.Reads);
        Assert.Equal(0, gate.TakeStats().Checks);
    }

    /// <summary>A dark area with one line of yellow party text (162, 162, 20), like "Bonus EXP for PARTY (+2)".</summary>
    private static Frame YellowLine(bool withLine)
    {
        const int w = 200, h = 60;
        var px = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = 30;
            px[i * 4 + 3] = 255;
        }
        if (withLine)
            for (var x = 10; x < 110; x += 4)
            for (var y = 40; y < 48; y++)
            {
                var i = (y * w + x) * 4;
                (px[i], px[i + 1], px[i + 2]) = (20, 162, 162); // BGRA
            }
        return new Frame(w, h, px);
    }

    [Fact]
    public void Yellow_party_lines_wake_the_pickup_gate()
    {
        // As white text only (the other areas), a yellow line is no text at all.
        Assert.Equal(0, TextSignature.Of(YellowLine(true)).Total);
        Assert.Equal(200, TextSignature.Of(YellowLine(true), yellowText: true).Total);

        var gate = new ChangeGate("pickup log", Tick, TimeSpan.FromSeconds(5), threshold: 30, gainsOnly: true, yellowText: true);
        Assert.True(gate.ShouldRead(YellowLine(false), T0)); // first look
        Assert.False(gate.ShouldRead(YellowLine(false), T0 + Tick));
        Assert.True(gate.ShouldRead(YellowLine(true), T0 + Tick * 2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    [InlineData(90)]
    public void A_quick_slot_page_shown_for_a_moment_is_read_twice(int pressedAfterMs)
    {
        // 2026-12-29: the skill page changed all the time and the potion page showed only while LB was held, for 0.3 s
        // here. Wherever in the read rhythm the button is pressed, its counts are read twice (confirmed) while it shows.
        var check = TimeSpan.FromMilliseconds(100);
        var gate = TrackerEngine.QuickSlotGate(check);
        var skills = new[] { Area(lines: 1), Area(lines: 1, shift: 2) }; // animating
        var potions = Area(lines: 3);
        var t = T0;
        for (var i = 0; i < 30; i++, t += check) gate.ShouldRead(skills[i % 2], t);
        t += TimeSpan.FromMilliseconds(pressedAfterMs);
        var reads = 0;
        for (var i = 0; i < 3; i++, t += check)
            if (gate.ShouldRead(potions, t)) reads++;
        Assert.True(reads >= 2, $"{reads} reads while the page showed");
    }
}
