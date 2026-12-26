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

    /// <summary>The top left pixel of every 2×2 block: undoes <see cref="ScaleNearest"/> by 2.</summary>
    public static Frame Halve(Frame src)
    {
        int w = src.Width / 2, h = src.Height / 2;
        var data = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            Buffer.BlockCopy(src.Bgra, (2 * y * src.Width + 2 * x) * 4, data, (y * w + x) * 4, 4);
        return new Frame(w, h, data);
    }

    /// <summary>
    /// Shrinks by averaging: output pixel (i, j) is the mean of <paramref name="src"/> over the rectangle
    /// [originX + i·scaleX, originX + (i+1)·scaleX) × [originY + j·scaleY, originY + (j+1)·scaleY), in source
    /// pixels (partly covered pixels count by the part covered). Because the rectangles depend only on the
    /// origin, shrinking a part of an image gives exactly the same pixels as cutting them from the shrunk whole.
    /// </summary>
    public static Frame Shrink(Frame src, double originX, double originY, double scaleX, double scaleY, int width, int height)
    {
        var cols = Weights(originX, scaleX, width, src.Width);
        var rows = Weights(originY, scaleY, height, src.Height);

        // Horizontal pass into floats, then vertical.
        var mid = new float[width * src.Height * 3];
        for (var y = 0; y < src.Height; y++)
        for (var i = 0; i < width; i++)
        {
            float b = 0, g = 0, r = 0, total = 0;
            foreach (var (x, wgt) in cols[i])
            {
                var p = (y * src.Width + x) * 4;
                b += src.Bgra[p] * wgt;
                g += src.Bgra[p + 1] * wgt;
                r += src.Bgra[p + 2] * wgt;
                total += wgt;
            }
            var m = (y * width + i) * 3;
            if (total > 0)
            {
                mid[m] = b / total;
                mid[m + 1] = g / total;
                mid[m + 2] = r / total;
            }
        }

        var data = new byte[width * height * 4];
        for (var j = 0; j < height; j++)
        for (var i = 0; i < width; i++)
        {
            float b = 0, g = 0, r = 0, total = 0;
            foreach (var (y, wgt) in rows[j])
            {
                var m = (y * width + i) * 3;
                b += mid[m] * wgt;
                g += mid[m + 1] * wgt;
                r += mid[m + 2] * wgt;
                total += wgt;
            }
            var o = (j * width + i) * 4;
            if (total > 0)
            {
                data[o] = (byte)Math.Clamp(MathF.Round(b / total), 0, 255);
                data[o + 1] = (byte)Math.Clamp(MathF.Round(g / total), 0, 255);
                data[o + 2] = (byte)Math.Clamp(MathF.Round(r / total), 0, 255);
            }
            data[o + 3] = 255;
        }
        return new Frame(width, height, data);
    }

    /// <summary>For each output index, the source indices it covers and how much of each.</summary>
    private static List<(int Index, float Weight)>[] Weights(double origin, double scale, int count, int srcCount)
    {
        var result = new List<(int, float)>[count];
        for (var i = 0; i < count; i++)
        {
            double start = origin + i * scale, end = start + scale;
            var list = new List<(int, float)>(4);
            for (var s = Math.Max(0, (int)Math.Floor(start)); s < Math.Min(srcCount, (int)Math.Ceiling(end)); s++)
            {
                var cover = Math.Min(end, s + 1) - Math.Max(start, s);
                if (cover > 1e-9) list.Add((s, (float)cover));
            }
            result[i] = list;
        }
        return result;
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
