using System.Reflection;
using System.Text;
using System.Text.Json;

namespace MapleTracker.Vision.Glyphs;

/// <summary>Scale-free description of one glyph, relative to the text height of its row.</summary>
public sealed record GlyphFeatures(float[] Grid, float Aspect, float RelHeight, float RelTop);

public sealed record GlyphTemplate(char Char, float[] Grid, float Aspect, float RelHeight, float RelTop, string Source);

public static class GlyphFeatureExtractor
{
    public const int GridWidth = 6;
    public const int GridHeight = 9;

    /// <summary>Glyphs shorter than this fraction of the text height are separators ('.' or ',').</summary>
    public const float SeparatorMaxRelHeight = 0.4f;

    public static IReadOnlyList<GlyphFeatures> Extract(IReadOnlyList<Glyph> glyphs)
    {
        if (glyphs.Count == 0) return [];
        var heights = glyphs.Select(g => g.Height).Where(h => h >= 3).OrderBy(h => h).ToList();
        var textHeight = heights.Count > 0 ? heights[heights.Count / 2] : glyphs.Max(g => g.Height);
        var tops = glyphs.Where(g => Math.Abs(g.Height - textHeight) <= Math.Max(1, textHeight * 0.15))
            .Select(g => g.Top).OrderBy(t => t).ToList();
        var rowTop = tops.Count > 0 ? tops[tops.Count / 2] : glyphs.Min(g => g.Top);

        return glyphs.Select(g => new GlyphFeatures(
            Grid(g),
            (float)g.Width / g.Height,
            (float)g.Height / textHeight,
            (float)(g.Top - rowTop) / textHeight)).ToList();
    }

    /// <summary>Area-weighted resample of the glyph's box onto a fixed grid (works for any glyph size).</summary>
    private static float[] Grid(Glyph g)
    {
        var grid = new float[GridWidth * GridHeight];
        for (var cy = 0; cy < GridHeight; cy++)
        for (var cx = 0; cx < GridWidth; cx++)
        {
            double x0 = (double)cx * g.Width / GridWidth, x1 = (double)(cx + 1) * g.Width / GridWidth;
            double y0 = (double)cy * g.Height / GridHeight, y1 = (double)(cy + 1) * g.Height / GridHeight;
            double ink = 0;
            for (var py = (int)y0; py < Math.Min(g.Height, (int)Math.Ceiling(y1)); py++)
            {
                var oy = Math.Min(y1, py + 1) - Math.Max(y0, py);
                if (oy <= 0) continue;
                for (var px = (int)x0; px < Math.Min(g.Width, (int)Math.Ceiling(x1)); px++)
                {
                    if (!g[px, py]) continue;
                    var ox = Math.Min(x1, px + 1) - Math.Max(x0, px);
                    if (ox > 0) ink += ox * oy;
                }
            }
            grid[cy * GridWidth + cx] = (float)(ink / ((x1 - x0) * (y1 - y0)));
        }
        return grid;
    }
}

/// <summary>
/// Reads characters by comparing each glyph with known templates (nearest match).
/// Unknown shapes come out as '?', so a misread never silently turns into a digit.
/// </summary>
public sealed class GlyphClassifier(IReadOnlyList<GlyphTemplate> templates, double maxDistance = 0.30)
{
    public IReadOnlyList<GlyphTemplate> Templates => templates;

    public static GlyphClassifier LoadDefault()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("MapleTracker.Vision.Glyphs.status-font.json");
        var loaded = stream is null ? [] : JsonSerializer.Deserialize<List<GlyphTemplate>>(stream) ?? [];
        return new GlyphClassifier(loaded);
    }

    public string Read(IReadOnlyList<Glyph> glyphs) =>
        Read(GlyphFeatureExtractor.Extract(glyphs));

    public string Read(IReadOnlyList<GlyphFeatures> features)
    {
        var sb = new StringBuilder(features.Count);
        foreach (var f in features) sb.Append(Classify(f).Char);
        return sb.ToString();
    }

    public (char Char, double Distance) Classify(GlyphFeatures f)
    {
        if (f.RelHeight < GlyphFeatureExtractor.SeparatorMaxRelHeight)
            return f.RelTop > 0.4f ? ('.', 0) : ('?', 1); // low and small: '.' or ','

        var best = ('?', double.MaxValue);
        foreach (var t in templates)
        {
            var d = Distance(f, t);
            if (d < best.Item2) best = (t.Char, d);
        }
        return best.Item2 <= maxDistance ? best : ('?', best.Item2);
    }

    public static double Distance(GlyphFeatures f, GlyphTemplate t)
    {
        double grid = 0;
        for (var i = 0; i < f.Grid.Length; i++) grid += Math.Abs(f.Grid[i] - t.Grid[i]);
        grid /= f.Grid.Length;
        return grid
               + 0.25 * Math.Abs(Math.Log(f.Aspect / t.Aspect))
               + 0.5 * Math.Abs(f.RelHeight - t.RelHeight)
               + 0.3 * Math.Abs(f.RelTop - t.RelTop);
    }

    /// <summary>
    /// Turns glyphs whose text is known into templates. Spaces in <paramref name="expected"/> are ignored,
    /// separators ('.' and ',') are recognised by size and not stored. Returns null if the counts differ.
    /// </summary>
    public static List<GlyphTemplate>? BuildTemplates(IReadOnlyList<Glyph> glyphs, string expected, string source)
    {
        var chars = expected.Where(c => !char.IsWhiteSpace(c)).ToArray();
        if (chars.Length != glyphs.Count) return null;
        var features = GlyphFeatureExtractor.Extract(glyphs);
        var result = new List<GlyphTemplate>();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is '.' or ',' || chars[i] == '?') continue;
            var f = features[i];
            result.Add(new GlyphTemplate(chars[i], f.Grid, f.Aspect, f.RelHeight, f.RelTop, source));
        }
        return result;
    }
}
