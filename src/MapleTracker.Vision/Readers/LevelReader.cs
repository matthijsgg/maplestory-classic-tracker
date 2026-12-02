using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// What the level boxes showed. <see cref="Level"/> is null unless every digit was recognised.
/// <see cref="Raw"/>: the digits as read, "?" for one that wasn't, followed by the unread digits' pixels, for the
/// diagnostics log (so a template can be added from it).
/// </summary>
public sealed record LevelReading(int? Level, int Boxes, int UnknownDigits, string Raw)
{
    public bool HasUnknownDigit => UnknownDigits > 0;
}

/// <summary>
/// Reads the character's level from the status bar: right of the large "LV." each digit is drawn in white in its
/// own orange box, 11 × 13 pixels, 12 apart ("LV. [2][2]"). The digits are a 7 × 7 pixel font, compared with
/// templates. Digits 0, 1, 2, 3 and 5 were checked against screenshots (levels 22, 23, 25, 100); the others are drawn in
/// the same style and still need a screenshot to confirm. A digit that doesn't clearly match one template makes the
/// whole reading unknown, so the level is never guessed.
/// </summary>
public static class LevelReader
{
    public const int BoxWidth = 11, BoxHeight = 13, Glyph = 7;

    /// <summary>Where the digit sits in its box.</summary>
    private const int GlyphX = 2, GlyphY = 3;

    /// <summary>The most pixels a digit may differ from its template, and how much better it must fit than any other.</summary>
    private const int MaxDistance = 7, MinMargin = 3;

    private static readonly string[][] Digits =
    [
        [".#####.", "##...##", "##...##", "##...##", "##...##", "##...##", ".#####."], // 0 (seen)
        ["...##..", "..###..", "...##..", "...##..", "...##..", "...##..", "...##.."], // 1 (seen)
        [".#####.", "##...##", ".....##", "..####.", ".##....", "##.....", "#######"], // 2 (seen)
        [".#####.", "##...##", ".....##", "..####.", ".....##", "##...##", ".#####."], // 3 (seen)
        ["....##.", "...###.", "..####.", ".##.##.", "#######", "....##.", "....##."], // 4
        ["#######", "##.....", "##.....", ".#####.", ".....##", "##...##", ".#####."], // 5 (seen)
        [".#####.", "##.....", "##.....", "######.", "##...##", "##...##", ".#####."], // 6
        ["#######", ".....##", "....##.", "...##..", "..##...", "..##...", "..##..."], // 7
        [".#####.", "##...##", "##...##", ".#####.", "##...##", "##...##", ".#####."], // 8
        [".#####.", "##...##", "##...##", ".######", ".....##", "##...##", ".#####."], // 9
    ];

    private static readonly bool[][] Templates = Digits.Select(rows => rows.SelectMany(r => r.Select(c => c == '#')).ToArray()).ToArray();

    /// <summary>The level in <paramref name="area"/> of <paramref name="frame"/>, or null when no level boxes are there.</summary>
    public static LevelReading? Read(Frame frame, PixelRect area)
    {
        var r = area.ClampTo(frame.Width, frame.Height);
        var boxes = FindBoxes(frame, r);
        if (boxes.Count == 0) return null;
        var level = 0;
        var unknown = 0;
        var raw = "";
        var patterns = new List<string>();
        foreach (var (x, y) in boxes)
        {
            if (Classify(frame, x, y) is { } digit)
            {
                level = level * 10 + digit;
                raw += digit;
            }
            else
            {
                unknown++;
                raw += "?";
                patterns.Add(Pattern(frame, x, y));
            }
        }
        var valid = unknown == 0 && raw[0] != '0' && level is >= 1 and <= 250;
        if (patterns.Count > 0) raw += " " + string.Join(" ", patterns);
        return new LevelReading(valid ? level : null, boxes.Count, unknown, raw);
    }

    /// <summary>
    /// The top-left corners of the level boxes: the first row (top down) with boxes on it, as one run of boxes 11–13
    /// pixels apart. A box is orange along its whole width one row below its top (its corners are rounded), and
    /// mostly orange inside.
    /// </summary>
    internal static List<(int X, int Y)> FindBoxes(Frame frame, PixelRect area)
    {
        for (var y = Math.Max(1, area.Y); y + BoxHeight <= area.Bottom; y++)
        {
            var found = new List<(int X, int Y)>();
            var x = area.X;
            while (x < area.Right)
            {
                if (!Orange(frame, x, y + 1))
                {
                    x++;
                    continue;
                }
                var start = x;
                while (x < area.Right && Orange(frame, x, y + 1)) x++;
                var width = x - start;
                if (width is >= BoxWidth - 1 and <= BoxWidth + 1 && Orange(frame, start + width / 2, y) &&
                    !Orange(frame, start + width / 2, y - 1) && MostlyOrange(frame, start, y))
                    found.Add((start, y));
            }
            if (found.Count == 0) continue;
            // One run of neighbouring boxes; anything else orange on the row is not the level.
            var run = new List<(int X, int Y)> { found[0] };
            foreach (var box in found.Skip(1))
            {
                if (box.X - run[^1].X is >= BoxWidth and <= BoxWidth + 2) run.Add(box);
                else if (run.Count == 1) run = [box];
                else break;
            }
            if (run.Count <= 3) return run;
        }
        return [];
    }

    /// <summary>The digit in the box at (x, y), or null when no template clearly fits (allowing a pixel of shift).</summary>
    internal static int? Classify(Frame frame, int x, int y)
    {
        var best = (Digit: -1, Distance: int.MaxValue);
        var second = int.MaxValue;
        for (var d = 0; d < Templates.Length; d++)
        {
            var distance = int.MaxValue;
            for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
                distance = Math.Min(distance, Distance(frame, x + GlyphX + dx, y + GlyphY + dy, Templates[d]));
            if (distance < best.Distance)
            {
                second = best.Distance;
                best = (d, distance);
            }
            else if (distance < second)
            {
                second = distance;
            }
        }
        return best.Distance <= MaxDistance && second - best.Distance >= MinMargin ? best.Digit : null;
    }

    /// <summary>The digit's white pixels as text (".#####.|##...##|…"), for the log when it wasn't recognised.</summary>
    public static string Pattern(Frame frame, int x, int y) =>
        string.Join("|", Enumerable.Range(0, Glyph).Select(row =>
            new string(Enumerable.Range(0, Glyph).Select(col => White(frame, x + GlyphX + col, y + GlyphY + row) ? '#' : '.').ToArray())));

    private static int Distance(Frame frame, int x, int y, bool[] template)
    {
        var distance = 0;
        for (var row = 0; row < Glyph; row++)
        for (var col = 0; col < Glyph; col++)
            if (White(frame, x + col, y + row) != template[row * Glyph + col])
                distance++;
        return distance;
    }

    private static bool MostlyOrange(Frame frame, int x, int y)
    {
        var orange = 0;
        for (var row = 0; row < BoxHeight; row++)
        for (var col = 0; col < BoxWidth; col++)
            if (Orange(frame, x + col, y + row))
                orange++;
        return orange >= BoxWidth * BoxHeight / 2;
    }

    /// <summary>The boxes' orange (about 255, 136, 17), also blurred by the 1920×1080 mode's shrinking or a JPEG.</summary>
    private static bool Orange(Frame frame, int x, int y)
    {
        if (x < 0 || y < 0 || x >= frame.Width || y >= frame.Height) return false;
        var (b, g, r) = frame.Pixel(x, y);
        return r > 170 && g is > 80 and < 180 && b < 90 && r - b > 120;
    }

    /// <summary>
    /// A digit pixel. Inside an orange box only blue tells white (255) from orange (about 17): split halfway, so a stroke
    /// that blurring spread over two pixels still counts where it is more white than orange.
    /// </summary>
    private static bool White(Frame frame, int x, int y)
    {
        if (x < 0 || y < 0 || x >= frame.Width || y >= frame.Height) return false;
        var (b, g, r) = frame.Pixel(x, y);
        return b >= 130 && g >= 130 && r >= 150;
    }
}
