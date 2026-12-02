using System.Text.RegularExpressions;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// Reads the map name from the minimap window, wherever it is. The window's title bar ("MINI MAP") is found
/// first; the expanded minimap shows the region and the map name on two lines below it. A collapsed
/// minimap shows no name, and then the map is reported as unknown.
/// </summary>
public sealed partial class MinimapReader(TextFinder ocr)
{
    public static TextLine? FindTitle(IReadOnlyList<TextLine> lines, int frameHeight) =>
        lines.Where(l => l.Box.Y < frameHeight / 2 && TitlePattern().IsMatch(l.Text.Trim()))
            .OrderBy(l => l.Box.Y).FirstOrDefault();

    /// <summary>Like <see cref="FindTitle"/>, with a second, enlarged pass over the top of the frame.</summary>
    public static async Task<TextLine?> FindTitleAsync(TextFinder ocr, Frame frame, IReadOnlyList<TextLine> fullFrameLines)
    {
        if (FindTitle(fullFrameLines, frame.Height) is { } title) return title;
        // The title is small light text on a dark bar: clean it up and enlarge it. The minimap is usually
        // top-left, so look there first (a smaller area also reads better), then anywhere in the top half.
        foreach (var area in new[]
                 {
                     new PixelRect(0, 0, frame.Width / 3, frame.Height / 3),
                     new PixelRect(0, 0, frame.Width, frame.Height / 2),
                 })
        {
            var lines = await ocr.ReadAsync(frame, area, scale: 2,
                preprocess: f => ImageOps.LightTextToBlackOnWhite(f, minLuminance: 165, maxSaturation: 255));
            if (FindTitle(lines, frame.Height) is { } found) return found;
        }
        return null;
    }

    /// <returns>(region, map) — e.g. ("El Nath", "The Door to Zakum") — or null if no name is shown.</returns>
    public Task<(string Region, string Map)?> ReadAsync(Frame frame, TextLine title)
    {
        var area = NameArea(title, frame.Width, frame.Height);
        return ReadAreaAsync(frame.Crop(area), area, title);
    }

    /// <summary>Where the region and map names are: the two lines below the title.</summary>
    public static PixelRect NameArea(TextLine title, int frameWidth, int frameHeight)
    {
        var h = Math.Max(8, title.Box.Height);
        return PixelRect.FromEdges(Math.Max(0, title.Box.X - 2 * h), title.Box.Bottom,
            title.Box.X + 34 * h, title.Box.Bottom + 6 * h).ClampTo(frameWidth, frameHeight);
    }

    /// <summary>
    /// Read the names from a copy of <see cref="NameArea"/> (<paramref name="area"/>). Another window over the
    /// minimap (the inventory, say) puts its own text there, so only two left-aligned lines right of the map
    /// icon count as names; anything else is reported as no name, and the last map is kept.
    /// </summary>
    public async Task<(string Region, string Map)?> ReadAreaAsync(Frame copy, PixelRect area, TextLine title)
    {
        // White outlined text on a light panel: keeping only the brightest pixels reads it best (plain
        // enlargement drops the thin "II" of "Hunting Ground II"). Plain enlargement is the fallback.
        return Names(await ocr.ReadAsync(copy, scale: 2, pad: 4,
                   preprocess: f => ImageOps.LightTextToBlackOnWhite(f, minLuminance: 200, maxSaturation: 255)), area, title)
               ?? Names(await ocr.ReadAsync(copy, scale: 2), area, title);
    }

    private static (string Region, string Map)? Names(IReadOnlyList<TextLine> lines, PixelRect area, TextLine title)
    {
        var h = Math.Max(8, title.Box.Height);
        var names = lines
            .Select(l => (Text: Clean(l.Text), Box: l.Box with { X = l.Box.X + area.X, Y = l.Box.Y + area.Y }))
            .Where(l => LooksLikeName(l.Text) && l.Box.X >= title.Box.X + 4 * h) // the map icon is left of the names
            .OrderBy(l => l.Box.Y).ToList();
        for (var i = 0; i + 1 < names.Count; i++)
        {
            var (first, second) = (names[i], names[i + 1]);
            var gap = second.Box.Y - first.Box.Y;
            if (Math.Abs(first.Box.X - second.Box.X) <= h / 2 && gap >= first.Box.Height * 0.8 && gap <= first.Box.Height * 2.5)
                return (first.Text, second.Text);
        }
        return null;
    }

    private static string Clean(string s) => Regex.Replace(s, @"[^A-Za-z0-9' :\-\.]", "").Trim(' ', '.', '-');

    /// <summary>Mostly letters, and not all capitals: window titles ("ITEM INVENTORY") are, map names aren't.</summary>
    private static bool LooksLikeName(string s) =>
        s.Length >= 3 && s.Count(char.IsLetter) >= s.Length * 0.6 && s.Any(char.IsLower) && !TitlePattern().IsMatch(s);

    // OCR reads the small title "MINI MAP" as e.g. "mml map", "mlrll map", "mini map", "milli map", and
    // English OCR also as "rn•nl map" (m as "rn", with a stray bullet) and "mr.l map".
    [GeneratedRegex(@"^(?:m|rn)\S{1,5}\s*map\b", RegexOptions.IgnoreCase)]
    private static partial Regex TitlePattern();
}
