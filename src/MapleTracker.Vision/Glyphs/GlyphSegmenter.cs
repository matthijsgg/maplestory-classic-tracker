namespace MapleTracker.Vision.Glyphs;

/// <summary>One character cut out of an <see cref="InkMask"/>.</summary>
public sealed class Glyph(int left, int top, int width, int height, bool[] pixels)
{
    public int Left { get; } = left;
    public int Top { get; } = top;
    public int Width { get; } = width;
    public int Height { get; } = height;
    public int Right => Left + Width;
    public int Bottom => Top + Height;

    public bool this[int x, int y] => pixels[y * Width + x];

    public override string ToString()
    {
        var sb = new System.Text.StringBuilder();
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++) sb.Append(this[x, y] ? '#' : '.');
            sb.AppendLine();
        }
        return sb.ToString();
    }
}

public static class GlyphSegmenter
{
    /// <summary>
    /// Splits ink into characters: 8-connected blobs, merged when they overlap horizontally
    /// (so '%' or a broken stroke stays one character), ordered left to right.
    /// Blobs far wider or taller than text (bars, frame lines) are dropped first.
    /// A gap wider than <paramref name="maxGapFactor"/> × text height ends the run.
    /// </summary>
    public static IReadOnlyList<Glyph> Segment(InkMask mask, double maxGapFactor = 1.6)
    {
        var blobs = FindBlobs(mask);
        if (blobs.Count == 0) return [];

        var textHeight = MedianHeight(blobs);
        blobs = blobs.Where(b => b.Right - b.Left <= 3 * textHeight && b.Bottom - b.Top <= 2.5 * textHeight).ToList();
        if (blobs.Count == 0) return [];

        blobs.Sort((a, b) => a.Left.CompareTo(b.Left));
        var groups = new List<Blob>();
        foreach (var blob in blobs)
        {
            if (groups.Count > 0 && blob.Left < groups[^1].Right)
                groups[^1].Absorb(blob);
            else
                groups.Add(blob);
        }

        textHeight = MedianHeight(groups);
        var glyphs = new List<Glyph>();
        foreach (var group in groups)
        {
            if (glyphs.Count > 0 && group.Left - glyphs[^1].Right > maxGapFactor * textHeight)
                break;
            glyphs.Add(group.ToGlyph(mask));
        }
        return glyphs;
    }

    /// <summary>Every 8-connected blob of ink, as a glyph (its box, in mask coordinates), in no particular order.</summary>
    public static IReadOnlyList<Glyph> Components(InkMask mask) => FindBlobs(mask).Select(b => b.ToGlyph(mask)).ToList();

    private static int MedianHeight(List<Blob> blobs)
    {
        var heights = blobs.Select(b => b.Bottom - b.Top).Where(h => h >= 3).OrderBy(h => h).ToList();
        return heights.Count > 0 ? heights[heights.Count / 2] : 1;
    }

    private static List<Blob> FindBlobs(InkMask mask)
    {
        var seen = new bool[mask.Width * mask.Height];
        var blobs = new List<Blob>();
        var stack = new Stack<(int X, int Y)>();
        for (var y = 0; y < mask.Height; y++)
        for (var x = 0; x < mask.Width; x++)
        {
            if (!mask[x, y] || seen[y * mask.Width + x]) continue;
            var blob = new Blob(x, y);
            seen[y * mask.Width + x] = true;
            stack.Push((x, y));
            while (stack.Count > 0)
            {
                var (cx, cy) = stack.Pop();
                blob.Add(cx, cy);
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= mask.Width || ny >= mask.Height) continue;
                    var ni = ny * mask.Width + nx;
                    if (seen[ni] || !mask[nx, ny]) continue;
                    seen[ni] = true;
                    stack.Push((nx, ny));
                }
            }
            blobs.Add(blob);
        }
        return blobs;
    }

    private sealed class Blob(int x, int y)
    {
        public int Left = x, Top = y, Right = x + 1, Bottom = y + 1;

        public void Add(int px, int py)
        {
            Left = Math.Min(Left, px);
            Top = Math.Min(Top, py);
            Right = Math.Max(Right, px + 1);
            Bottom = Math.Max(Bottom, py + 1);
        }

        public void Absorb(Blob other)
        {
            Left = Math.Min(Left, other.Left);
            Top = Math.Min(Top, other.Top);
            Right = Math.Max(Right, other.Right);
            Bottom = Math.Max(Bottom, other.Bottom);
        }

        public Glyph ToGlyph(InkMask mask)
        {
            int w = Right - Left, h = Bottom - Top;
            var pixels = new bool[w * h];
            for (var yy = 0; yy < h; yy++)
            for (var xx = 0; xx < w; xx++)
                pixels[yy * w + xx] = mask[Left + xx, Top + yy];
            return new Glyph(Left, Top, w, h, pixels);
        }
    }
}
