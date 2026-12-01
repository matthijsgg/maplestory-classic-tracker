namespace MapleTracker.Vision.Imaging;

public static class ImageOps
{
    public static Frame ScaleNearest(Frame src, int factor)
    {
        int w = src.Width * factor, h = src.Height * factor;
        var data = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            var sy = y / factor;
            for (var x = 0; x < w; x++)
                Buffer.BlockCopy(src.Bgra, (sy * src.Width + x / factor) * 4, data, (y * w + x) * 4, 4);
        }
        return new Frame(w, h, data);
    }

    /// <summary>
    /// Black text on white for OCR: pixels at least <paramref name="minLuminance"/> bright and not strongly
    /// coloured become black, everything else white. Light text over busy backgrounds reads far better this way.
    /// </summary>
    public static Frame LightTextToBlackOnWhite(Frame src, int minLuminance, int maxSaturation = 90)
    {
        var data = new byte[src.Bgra.Length];
        for (var i = 0; i < data.Length; i += 4)
        {
            int b = src.Bgra[i], g = src.Bgra[i + 1], r = src.Bgra[i + 2];
            var lum = (r * 77 + g * 150 + b * 29) >> 8;
            var sat = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            var v = lum >= minLuminance && sat <= maxSaturation ? (byte)0 : (byte)255;
            data[i] = data[i + 1] = data[i + 2] = v;
            data[i + 3] = 255;
        }
        return new Frame(src.Width, src.Height, data);
    }

    /// <summary>Black text on white for OCR from dark text on a light field: dark pixels black, the rest white.</summary>
    public static Frame DarkTextToBlackOnWhite(Frame src, int maxLuminance)
    {
        var data = new byte[src.Bgra.Length];
        for (var i = 0; i < data.Length; i += 4)
        {
            var lum = (src.Bgra[i + 2] * 77 + src.Bgra[i + 1] * 150 + src.Bgra[i] * 29) >> 8;
            data[i] = data[i + 1] = data[i + 2] = lum <= maxLuminance ? (byte)0 : (byte)255;
            data[i + 3] = 255;
        }
        return new Frame(src.Width, src.Height, data);
    }

    /// <summary>Adds a white border; OCR struggles with text touching the edge.</summary>
    public static Frame Pad(Frame src, int pad, byte value = 255)
    {
        int w = src.Width + 2 * pad, h = src.Height + 2 * pad;
        var data = new byte[w * h * 4];
        Array.Fill(data, value);
        for (var y = 0; y < src.Height; y++)
            Buffer.BlockCopy(src.Bgra, y * src.Width * 4, data, ((y + pad) * w + pad) * 4, src.Width * 4);
        return new Frame(w, h, data);
    }
}
