using MapleTracker.Core.Parsing;
using MapleTracker.Core.Tracking;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// Reads the pickup log ("You have gained mesos (+16)" …). It searches the lower right part of the window
/// until it sees pickup lines, then narrows to where they appeared. Only lines that parse as pickups are
/// returned (top to bottom), so moving name tags or chat don't disturb duplicate detection.
/// <para>
/// Classic at 1366×768 draws the log in a small pixel font with a drop shadow that Windows OCR can't read,
/// so lines are read with the glyph reader (<see cref="ShadowTextLines"/>) first. Characters it has no
/// template for come out as '?', and such lines don't parse. Windows OCR is the fallback for other fonts.
/// </para>
/// </summary>
public sealed partial class PickupLogReader(TextFinder ocr, PickupLogParser parser, GlyphClassifier? font = null)
{
    private static readonly TimeSpan ForgetRegionAfter = TimeSpan.FromSeconds(90);
    private readonly GlyphClassifier _font = font ?? GlyphClassifier.LoadPickupFont();
    private PixelRect? _region;
    private DateTimeOffset _lastHit;
    private int? _gridPhase;

    public PixelRect? Region => _region;

    /// <summary>The rows (in the window) that line tops lie on, mod <see cref="ShadowTextLines.LinePitch"/>; null until learned.</summary>
    public int? GridPhase => _gridPhase;

    /// <summary>
    /// The lines of the last read that look like text, recognised or not ('?' for unknown characters).
    /// For diagnostics: they show which characters still need templates.
    /// </summary>
    public IReadOnlyList<string> LastSeen { get; private set; } = [];

    /// <summary>How many of <see cref="LastSeen"/> did not parse as a pickup.</summary>
    public int LastUnread { get; private set; }

    public async Task<IReadOnlyList<PickupLogLine>> ReadAsync(Frame frame, StatusBarLayout? status, DateTimeOffset now)
    {
        var area = SearchArea(frame.Width, frame.Height, status, now);
        return await ReadAreaAsync(frame.Crop(area), area, frame.Width, frame.Height, now);
    }

    /// <summary>Where to look now: where messages appeared before, or the lower right part of the window.</summary>
    public PixelRect SearchArea(int frameWidth, int frameHeight, StatusBarLayout? status, DateTimeOffset now)
    {
        if (_region is not null && now - _lastHit > ForgetRegionAfter) _region = null;
        return (_region ?? DefaultSearch(frameWidth, frameHeight, status)).ClampTo(frameWidth, frameHeight);
    }

    /// <summary>
    /// Read the log from a copy of <paramref name="area"/> (a <see cref="SearchArea"/>). Returns every line
    /// that looks like text, also ones that don't parse (yet): their rows let <see cref="PickupLogTracker"/>
    /// follow the log as it scrolls. Nothing when no line parses.
    /// </summary>
    public async Task<IReadOnlyList<PickupLogLine>> ReadAreaAsync(Frame crop, PixelRect area, int frameWidth, int frameHeight,
        DateTimeOffset now)
    {
        // The search area always reaches the window's right edge, where the log's lines end. The lines lie on
        // a grid: where earlier lines were, or where Classic puts them in a window of this height.
        var phase = _gridPhase ?? ShadowTextLines.DefaultGridPhase(frameHeight);
        var gridPhase = ShadowTextLines.Mod(phase - area.Y, ShadowTextLines.LinePitch);
        var glyphLines = Merge(Read(crop, gridPhase, yellow: false), Read(crop, gridPhase, yellow: true));
        LastSeen = glyphLines.Select(l => l.Yellow ? "[yellow] " + l.Text : l.Text).ToList();
        LastUnread = glyphLines.Count(l => parser.Parse(l.Text) is null && !InventoryFull().IsMatch(l.Text));
        var hits = glyphLines.Where(l => parser.Parse(l.Text) is not null).ToList();
        var lines = glyphLines;
        if (hits.Count > 0)
        {
            // Learn the grid from lines of normal height (no scenery stuck on top).
            var phases = hits.Where(l => l.Box.Height <= ShadowTextLines.LineHeight)
                .GroupBy(l => ShadowTextLines.Mod(l.Box.Y + area.Y, ShadowTextLines.LinePitch))
                .OrderByDescending(g => g.Count()).ToList();
            if (phases.Count > 0) _gridPhase = phases[0].Key;
        }

        if (hits.Count == 0)
        {
            var ocrLines = await ocr.ReadAsync(crop, scale: 2,
                preprocess: f => ImageOps.LightTextToBlackOnWhite(f, minLuminance: 170, maxSaturation: 90));
            lines = hits = ocrLines.Where(l => parser.Parse(l.Text) is not null).Select(l => (l.Text, l.Box, Yellow: false)).ToList();
            if (hits.Count > 0) LastSeen = LastSeen.Concat(hits.Select(h => h.Text)).ToList();
        }
        if (hits.Count == 0) return [];

        // Positions in the whole window, for learning where the log is.
        var boxes = hits.Select(l => l.Box with { X = l.Box.X + area.X, Y = l.Box.Y + area.Y }).ToList();
        _lastHit = now;
        var h = Math.Max(8, boxes.Max(b => b.Height));
        var left = Math.Max(0, boxes.Min(b => b.X) - 3 * h);
        var top = Math.Max(0, boxes.Min(b => b.Y) - 8 * h);
        var bottom = Math.Min(frameHeight, boxes.Max(b => b.Bottom) + 2 * h);
        var learned = PixelRect.FromEdges(left, top, frameWidth, bottom);
        _region = _region is { } old
            ? PixelRect.FromEdges(Math.Min(old.X, learned.X), Math.Min(old.Y, learned.Y), frameWidth,
                Math.Max(old.Bottom, learned.Bottom))
            : learned;

        // Rows on the log's grid (lines read slightly off it, under scenery, round to their row).
        var grid = _gridPhase ?? phase;
        return lines.OrderBy(l => l.Box.Y)
            .Select(l => new PickupLogLine(
                (int)Math.Round((l.Box.Y + area.Y - grid) / (double)ShadowTextLines.LinePitch), l.Text, l.Yellow))
            .ToList();
    }

    private List<(string Text, PixelRect Box, bool Yellow)> Read(Frame crop, int gridPhase, bool yellow) =>
        ShadowTextLines.Find(crop, crop.Bounds, gridPhase, yellow)
            .Select(l => (Text: l.Read(_font), l.Box, Yellow: yellow)).Where(l => LooksLikeText(l.Text)).ToList();

    /// <summary>
    /// The white and the yellow lines together. Where both colours found a line on the same row (scenery read as
    /// text in one of them), the one that parses wins, the white one when both do.
    /// </summary>
    private List<(string Text, PixelRect Box, bool Yellow)> Merge(List<(string Text, PixelRect Box, bool Yellow)> white,
        List<(string Text, PixelRect Box, bool Yellow)> yellow)
    {
        var lines = new List<(string Text, PixelRect Box, bool Yellow)>(white);
        foreach (var y in yellow)
        {
            var i = lines.FindIndex(w => Math.Abs(w.Box.Y - y.Box.Y) <= 3);
            if (i < 0) lines.Add(y);
            else if (parser.Parse(lines[i].Text) is null && parser.Parse(y.Text) is not null) lines[i] = y;
        }
        return lines.OrderBy(l => l.Box.Y).ToList();
    }

    /// <summary>Enough recognised letters to be a line of text rather than scenery read as '?', '.' and '\''.</summary>
    private static bool LooksLikeText(string line) => line.Count(char.IsLetterOrDigit) >= 6;

    /// <summary>"You can't get anymore items.": read fine, but not a pickup.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\bget\s+an\S{0,3}m\S{0,3}re\b")]
    private static partial System.Text.RegularExpressions.Regex InventoryFull();

    /// <summary>Where the log is looked for before any line has been seen: the lower right part of the window.</summary>
    public static PixelRect DefaultSearch(int frameWidth, int frameHeight, StatusBarLayout? status = null)
    {
        var bottom = status is not null ? status.Exp.Y : (int)(frameHeight * 0.92);
        return PixelRect.FromEdges(frameWidth / 2, (int)(frameHeight * 0.35), frameWidth, bottom);
    }
}
