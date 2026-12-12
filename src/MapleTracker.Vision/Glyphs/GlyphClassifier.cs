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
        return Extract(glyphs, textHeight, rowTop);
    }

    /// <summary>Features relative to a given line: its height and top, e.g. from ascender top to descender bottom.</summary>
    public static IReadOnlyList<GlyphFeatures> Extract(IReadOnlyList<Glyph> glyphs, int textHeight, int rowTop) =>
        glyphs.Select(g => new GlyphFeatures(
            Grid(g),
            (float)g.Width / g.Height,
            (float)g.Height / textHeight,
            (float)(g.Top - rowTop) / textHeight)).ToList();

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
/// Glyphs shorter than <paramref name="separatorMaxRelHeight"/> of the line are not matched: low ones are
/// '.', high ones <paramref name="smallHigh"/> (an apostrophe in text, unknown in numbers).
/// <para>
/// With <paramref name="minMargin"/>, a glyph is also '?' when a template of another character is almost as close
/// as the best one (closer than best + minMargin): it lies between two characters, and either could be wrong.
/// </para>
/// </summary>
public sealed class GlyphClassifier(IReadOnlyList<GlyphTemplate> templates, double maxDistance = 0.30,
    float separatorMaxRelHeight = GlyphFeatureExtractor.SeparatorMaxRelHeight, char smallHigh = '?', double minMargin = 0)
{
    public IReadOnlyList<GlyphTemplate> Templates => templates;

    /// <summary>The status bar's digit font.</summary>
    public static GlyphClassifier LoadDefault() => new(LoadTemplates("status-font.json"));

    /// <summary>
    /// The pickup log's font (letters, digits and punctuation seen so far). Its threshold is tight: correct
    /// matches are ≤ 0.10, while characters without a template land on a look-alike at ≥ 0.17 (a 3 on 2, a 0
    /// on 9), and must come out as '?' so an amount is dropped instead of misread. A glyph about as close to two
    /// characters is '?' too (<see cref="PickupMinMargin"/>).
    /// </summary>
    public static GlyphClassifier LoadPickupFont(double minMargin = PickupMinMargin) =>
        PickupFont(LoadTemplates("pickup-font.json"), minMargin);

    /// <summary>A classifier with the pickup font's settings over other templates (scoring, calibration).</summary>
    public static GlyphClassifier PickupFont(IReadOnlyList<GlyphTemplate> templates, double minMargin = PickupMinMargin) =>
        new(templates, maxDistance: 0.13, separatorMaxRelHeight: PickupSeparatorMaxRelHeight, smallHigh: '\'',
            minMargin: minMargin);

    /// <summary>
    /// How much closer the best character must be than any other; 0 is off. Measured with "Calibrate score" (2026-12-12):
    /// over the clean live glyphs in the font file 0.03 turns the one wrong read (a g read as q) into '?' and loses no
    /// right one, but over scenery it costs more than it saves. Of 279 lines in 160 diag frames, 15 read differently,
    /// almost all a right letter turned '?' ("received" → "rece?ved", "gained" → "g?ined"), and both recordings counted
    /// fewer messages right (456 against 461 of 508 live) with more extra (73 against 67). The status font has none
    /// either: its digits sit closer together (0.06 already loses 1 in 7), and a misread there is caught by the EXP
    /// and % check.
    /// </summary>
    public const double PickupMinMargin = 0;

    /// <summary>For the pickup font, relative to the whole line (ascenders to descenders).</summary>
    public const float PickupSeparatorMaxRelHeight = 0.3f;

    private static List<GlyphTemplate> LoadTemplates(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MapleTracker.Vision.Glyphs." + name);
        return stream is null ? [] : JsonSerializer.Deserialize<List<GlyphTemplate>>(stream) ?? [];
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
        if (f.RelHeight < separatorMaxRelHeight)
            return f.RelTop > 0.4f ? ('.', 0) : (smallHigh, smallHigh == '?' ? 1 : 0); // low and small: '.' or ','

        var best = ('?', double.MaxValue);
        var second = double.MaxValue; // the closest template of another character
        foreach (var t in templates)
        {
            var d = Distance(f, t);
            if (d < best.Item2)
            {
                if (!SameShape(t.Char, best.Item1)) second = best.Item2;
                best = (t.Char, d);
            }
            else if (d < second && !SameShape(t.Char, best.Item1)) second = d;
        }
        if (best.Item2 > maxDistance) return ('?', best.Item2);
        return second - best.Item2 < minMargin ? ('?', best.Item2) : best;
    }

    /// <summary>A capital I and a small l are the same bar in the pickup font (see <see cref="GlyphLine.BarsToLetters"/>).</summary>
    private static bool SameShape(char a, char b) => a == b || a is 'I' or 'l' && b is 'I' or 'l';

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
    public static List<GlyphTemplate>? BuildTemplates(IReadOnlyList<Glyph> glyphs, string expected, string source) =>
        glyphs.Count == expected.Count(c => !char.IsWhiteSpace(c))
            ? BuildTemplates(GlyphFeatureExtractor.Extract(glyphs), expected, source)
            : null;

    /// <summary>Like the other overload, from features computed by the caller (e.g. relative to a whole line).</summary>
    public static List<GlyphTemplate>? BuildTemplates(IReadOnlyList<GlyphFeatures> features, string expected, string source)
    {
        var chars = expected.Where(c => !char.IsWhiteSpace(c)).ToArray();
        if (chars.Length != features.Count) return null;
        var result = new List<GlyphTemplate>();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is '.' or ',' or '\'' or '?') continue;
            var f = features[i];
            result.Add(new GlyphTemplate(chars[i], f.Grid, f.Aspect, f.RelHeight, f.RelTop, source));
        }
        return result;
    }
}
