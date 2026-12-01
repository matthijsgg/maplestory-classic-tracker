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
    public Task<(string Region, string Map)?> ReadAsync(Frame frame, TextLine title) =>
        ReadAreaAsync(frame.Crop(NameArea(title, frame.Width, frame.Height)));

    /// <summary>Where the region and map names are: the two lines below the title.</summary>
    public static PixelRect NameArea(TextLine title, int frameWidth, int frameHeight)
    {
        var h = Math.Max(8, title.Box.Height);
        return PixelRect.FromEdges(Math.Max(0, title.Box.X - 2 * h), title.Box.Bottom,
            title.Box.X + 34 * h, title.Box.Bottom + 6 * h).ClampTo(frameWidth, frameHeight);
    }

    /// <summary>Read the names from a copy of <see cref="NameArea"/>.</summary>
    public async Task<(string Region, string Map)?> ReadAreaAsync(Frame area)
    {
        // Plain enlargement works best for the outlined name font; cleaned-up text is the fallback.
        var names = await NamesAsync(ocr.ReadAsync(area, scale: 2));
        if (names.Count == 0)
            names = await NamesAsync(ocr.ReadAsync(area, scale: 2,
                preprocess: f => ImageOps.LightTextToBlackOnWhite(f, minLuminance: 165, maxSaturation: 255)));
        return names.Count switch
        {
            >= 2 => (names[0], names[1]),
            1 => (names[0], names[0]),
            _ => null,
        };
    }

    private static async Task<List<string>> NamesAsync(Task<IReadOnlyList<TextLine>> read) =>
        (await read).OrderBy(l => l.Box.Y).Select(l => Clean(l.Text)).Where(LooksLikeName).ToList();

    private static string Clean(string s) => Regex.Replace(s, @"[^A-Za-z0-9' :\-\.]", "").Trim(' ', '.', '-');

    private static bool LooksLikeName(string s) =>
        s.Length >= 3 && s.Count(char.IsLetter) >= s.Length * 0.6 && !TitlePattern().IsMatch(s);

    // OCR reads the small title "MINI MAP" as e.g. "mml map", "mlrll map", "mini map".
    [GeneratedRegex(@"^m[a-z]{1,4}\s*map\b", RegexOptions.IgnoreCase)]
    private static partial Regex TitlePattern();
}
