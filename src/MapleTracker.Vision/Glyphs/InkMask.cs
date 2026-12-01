using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Glyphs;

/// <summary>
/// A black-and-white view of a region: true where there is text "ink".
/// </summary>
public sealed class InkMask(int width, int height, bool[] ink)
{
    public int Width { get; } = width;
    public int Height { get; } = height;

    public bool this[int x, int y] => ink[y * Width + x];

    /// <summary>
    /// Light, unsaturated pixels (white or grey text) on a darker background. Coloured pixels
    /// (yellow labels, red/blue bars) are ignored. The brightness cut-off adapts to the region.
    /// </summary>
    public static InkMask LightText(Frame frame, PixelRect region, int maxSaturation = 80, int minContrast = 50,
        double cutFraction = 0.35)
    {
        var r = region.ClampTo(frame.Width, frame.Height);
        var lum = new int[r.Width * r.Height];
        var sat = new int[r.Width * r.Height];
        var histogram = new int[256];
        for (var y = 0; y < r.Height; y++)
        for (var x = 0; x < r.Width; x++)
        {
            var (b, g, rd) = frame.Pixel(r.X + x, r.Y + y);
            var l = (rd * 77 + g * 150 + b * 29) >> 8;
            var i = y * r.Width + x;
            lum[i] = l;
            sat[i] = Math.Max(rd, Math.Max(g, b)) - Math.Min(rd, Math.Min(g, b));
            histogram[l]++;
        }

        var background = Percentile(histogram, lum.Length, 0.5);
        var bright = Percentile(histogram, lum.Length, 0.98);
        var mask = new bool[lum.Length];
        if (bright - background >= minContrast)
        {
            var cut = background + (int)((bright - background) * cutFraction);
            for (var i = 0; i < mask.Length; i++)
                mask[i] = lum[i] >= cut && sat[i] <= maxSaturation;
        }
        return new InkMask(r.Width, r.Height, mask);
    }

    private static int Percentile(int[] histogram, int total, double p)
    {
        var target = (int)(total * p);
        var seen = 0;
        for (var v = 0; v < histogram.Length; v++)
        {
            seen += histogram[v];
            if (seen > target) return v;
        }
        return 255;
    }
}
