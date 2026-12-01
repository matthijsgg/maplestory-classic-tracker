using MapleTracker.Core.Parsing;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// Reads the pickup log ("You have gained mesos (+16)" …). It searches the lower right part of the window
/// until it sees pickup lines, then narrows to where they appeared. Only lines that parse as pickups are
/// returned (top to bottom), so moving name tags or chat don't disturb duplicate detection.
/// </summary>
public sealed class PickupLogReader(TextFinder ocr, PickupLogParser parser)
{
    private static readonly TimeSpan ForgetRegionAfter = TimeSpan.FromSeconds(90);
    private PixelRect? _region;
    private DateTimeOffset _lastHit;

    public PixelRect? Region => _region;

    public async Task<IReadOnlyList<string>> ReadAsync(Frame frame, StatusBarLayout? status, DateTimeOffset now)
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

    /// <summary>Read the messages from a copy of <paramref name="area"/> (a <see cref="SearchArea"/>).</summary>
    public async Task<IReadOnlyList<string>> ReadAreaAsync(Frame crop, PixelRect area, int frameWidth, int frameHeight,
        DateTimeOffset now)
    {
        var lines = await ocr.ReadAsync(crop, scale: 2,
            preprocess: f => ImageOps.LightTextToBlackOnWhite(f, minLuminance: 170, maxSaturation: 90));

        // Positions in the whole window, for learning where the log is.
        var hits = lines.Where(l => parser.Parse(l.Text) is not null)
            .Select(l => (l.Text, Box: l.Box with { X = l.Box.X + area.X, Y = l.Box.Y + area.Y }))
            .OrderBy(l => l.Box.Y).ToList();
        if (hits.Count == 0) return [];

        _lastHit = now;
        var h = Math.Max(8, hits.Max(l => l.Box.Height));
        var left = Math.Max(0, hits.Min(l => l.Box.X) - 3 * h);
        var top = Math.Max(0, hits.Min(l => l.Box.Y) - 8 * h);
        var bottom = Math.Min(frameHeight, hits.Max(l => l.Box.Bottom) + 2 * h);
        var learned = PixelRect.FromEdges(left, top, frameWidth, bottom);
        _region = _region is { } old
            ? PixelRect.FromEdges(Math.Min(old.X, learned.X), Math.Min(old.Y, learned.Y), frameWidth,
                Math.Max(old.Bottom, learned.Bottom))
            : learned;

        return hits.Select(l => l.Text).ToList();
    }

    private static PixelRect DefaultSearch(int frameWidth, int frameHeight, StatusBarLayout? status)
    {
        var bottom = status is not null ? status.Exp.Y : (int)(frameHeight * 0.92);
        return PixelRect.FromEdges(frameWidth / 2, (int)(frameHeight * 0.35), frameWidth, bottom);
    }
}
