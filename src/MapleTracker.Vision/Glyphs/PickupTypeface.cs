using System.Reflection;
using System.Text.Json;

namespace MapleTracker.Vision.Glyphs;

/// <summary>
/// The pickup log's font as the game draws it: Arial 12px without anti-aliasing, laid out the way Windows lays out
/// that font (fractional advances, each letter placed on a whole column), which matches the live lines column for
/// column. Made by the calibrate tool ("typeface") from Windows' own rendering, so the tracker needn't draw text.
/// </summary>
public sealed class PickupTypeface
{
    /// <summary>A character's pixels, relative to the pen (x) and to the top of '(' (y, the top of the line's grid row).</summary>
    /// <param name="Advance">How far the pen moves on, in pixels (fractional).</param>
    /// <param name="Rows">The ink, '#' per pixel, top row first.</param>
    /// <param name="Width">The font's own (unhinted) advance: the game measures a long item name by it to cut it short.</param>
    public sealed record Glyph(char Char, double Advance, int Left, int Top, string[] Rows, double Width = 0);

    private readonly Dictionary<char, Glyph> _glyphs;

    public PickupTypeface(IEnumerable<Glyph> glyphs) => _glyphs = glyphs.ToDictionary(g => g.Char);

    public IReadOnlyCollection<Glyph> Glyphs => _glyphs.Values;

    public bool Has(char c) => _glyphs.ContainsKey(c);

    public Glyph this[char c] => _glyphs[c];

    private static PickupTypeface? _embedded;

    /// <summary>The typeface built into the tracker (pickup-typeface.json); null when it wasn't built.</summary>
    public static PickupTypeface? Embedded()
    {
        if (_embedded is not null) return _embedded;
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MapleTracker.Vision.Glyphs.pickup-typeface.json");
        if (stream is null) return null;
        var glyphs = JsonSerializer.Deserialize<List<Glyph>>(stream) ?? [];
        return _embedded = new PickupTypeface(glyphs);
    }

    /// <summary>
    /// The ink of <paramref name="text"/> drawn from pen position 0, top of the line at 0: each letter on the column
    /// its fractional pen position rounds to.
    /// </summary>
    public List<(int X, int Y)> Ink(string text)
    {
        var ink = new List<(int X, int Y)>();
        double pen = 0;
        foreach (var c in text)
        {
            var g = _glyphs[c];
            var x0 = (int)Math.Floor(pen + 0.5) + g.Left;
            for (var y = 0; y < g.Rows.Length; y++)
            for (var x = 0; x < g.Rows[y].Length; x++)
                if (g.Rows[y][x] == '#') ink.Add((x0 + x, g.Top + y));
            pen += g.Advance;
        }
        return ink;
    }

    /// <summary>
    /// The widest an item name is shown in the pickup log (in <see cref="Glyph.Width"/>s): a longer one is cut to its longest
    /// start that fits and ends in "...". Seen cut: "Charm of the U..." (81.3, with its next letter 88.0), "Horny Mushroo..."
    /// (82.0, 92.0), "Green Mushroo..." (83.4, 93.4); seen whole: "Wild Boar Tooth" (86.0).
    /// </summary>
    public const double MaxNameWidth = 87;

    /// <summary><paramref name="name"/> as the pickup log shows it: cut short with "..." when wider than <see cref="MaxNameWidth"/>.</summary>
    public string ShownName(string name)
    {
        double width = 0;
        for (var i = 0; i < name.Length; i++)
        {
            width += _glyphs.TryGetValue(name[i], out var g) ? g.Width : 0;
            if (width > MaxNameWidth) return name[..i] + "...";
        }
        return name;
    }

    /// <summary>Each character of <paramref name="text"/> with its pen column (from pen position 0); spaces included.</summary>
    public List<(Glyph Glyph, int Pen)> Place(string text)
    {
        var placed = new List<(Glyph, int)>(text.Length);
        double pen = 0;
        foreach (var c in text)
        {
            var g = _glyphs[c];
            placed.Add((g, (int)Math.Floor(pen + 0.5)));
            pen += g.Advance;
        }
        return placed;
    }

    /// <summary>The same, moved so that the text's last ink column is <paramref name="right"/> − 1.</summary>
    public List<(int X, int Y)> InkEndingAt(string text, int right)
    {
        var ink = Ink(text);
        if (ink.Count == 0) return ink;
        var dx = right - 1 - ink.Max(p => p.X);
        return ink.Select(p => (p.X + dx, p.Y)).ToList();
    }
}
