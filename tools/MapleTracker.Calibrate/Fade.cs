using System.Globalization;
using MapleTracker.Vision.Diagnostics;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;

/// <summary>
/// "fade &lt;recording folder&gt;": how strongly each line read stands out from its drop shadow, read by read, as
/// tab-separated rows (index, time in ms since the start, row, yellow, ink pixels, the median and 90th percentile of
/// text minus shadow, the 90th percentile of the text's brightness, the text). Text and shadow fade together, so text
/// minus shadow is the line's opacity times a constant, whatever is behind it; brightness alone isn't (white text
/// over white clouds stays bright as it fades).
/// </summary>
internal static class Fade
{
    public static async Task<int> RunAsync(string[] args)
    {
        var dir = args[1];
        var result = await PickupReplay.RunAsync(dir, keepCrops: true, stretch: Sentences.Stretch(args), itemNames: Sentences.Names(args));
        var start = result.Steps.Count > 0 ? result.Steps[0].Record.At : DateTimeOffset.UnixEpoch;
        Console.WriteLine("index\tms\trow\tyellow\tn\tp50\tp90\tlum90\ttext");
        foreach (var s in result.Steps)
        {
            if (s.Crop is not { } crop) continue;
            foreach (var line in s.Lines)
            {
                if (Measure(crop, s.RowTop(line.Row), line.Yellow) is not { } m) continue;
                Console.WriteLine(string.Join('\t', s.Record.Index, (int)(s.Record.At - start).TotalMilliseconds, line.Row,
                    line.Yellow ? 1 : 0, m.Ink, m.P50, m.P90, m.Lum90, line.Text));
            }
        }
        return 0;
    }

    public sealed record Strength(int Ink, int P50, int P90, int Lum90);

    /// <summary>Text minus shadow over the ink of the line whose top is at <paramref name="top"/> in <paramref name="crop"/>.</summary>
    public static Strength? Measure(Frame crop, int top, bool yellow)
    {
        var band = new PixelRect(0, top - 1, crop.Width, ShadowTextLines.LineHeight + 2).ClampTo(crop.Width, crop.Height);
        if (band.IsEmpty) return null;
        var mask = InkMask.ShadowedText(crop, band, yellow: yellow);
        var diffs = new List<int>();
        var lums = new List<int>();
        for (var y = 0; y < mask.Height; y++)
        for (var x = 0; x < mask.Width; x++)
        {
            if (!mask[x, y]) continue;
            int fx = band.X + x, fy = band.Y + y;
            if (fx + 1 >= crop.Width || fy + 1 >= crop.Height) continue;
            var l = Lum(crop, fx, fy, yellow);
            diffs.Add(l - Lum(crop, fx + 1, fy + 1, yellow));
            lums.Add(l);
        }
        if (diffs.Count < 10) return null;
        diffs.Sort();
        lums.Sort();
        return new Strength(diffs.Count, diffs[diffs.Count / 2], diffs[diffs.Count * 9 / 10], lums[lums.Count * 9 / 10]);
    }

    private static int Lum(Frame f, int x, int y, bool yellow)
    {
        var (b, g, r) = f.Pixel(x, y);
        return yellow ? Math.Min(255, Math.Min(r, g) * 147 / 100) : (r * 77 + g * 150 + b * 29) >> 8;
    }
}
