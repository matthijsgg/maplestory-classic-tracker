using MapleTracker.Vision.Imaging;
using Windows.Globalization;
using Windows.Media.Ocr;

namespace MapleTracker.Vision.Ocr;

public sealed record TextWord(string Text, PixelRect Box);

public sealed record TextLine(string Text, IReadOnlyList<TextWord> Words)
{
    public PixelRect Box => Words.Count == 0
        ? default
        : PixelRect.FromEdges(Words.Min(w => w.Box.X), Words.Min(w => w.Box.Y),
            Words.Max(w => w.Box.Right), Words.Max(w => w.Box.Bottom));
}

/// <summary>
/// Windows' built-in OCR (runs locally, nothing leaves the PC). Used to find landmarks and
/// to read normal-font text such as pickup messages and map names.
/// </summary>
public sealed class TextFinder
{
    private readonly OcrEngine _engine;

    /// <param name="language">An installed OCR language such as "nl-NL" (development and tests); null picks one.</param>
    public TextFinder(string? language = null)
    {
        _engine = (language is null ? PickEngine() : OcrEngine.TryCreateFromLanguage(new Language(language)))
                  ?? throw new InvalidOperationException(language is null
                      ? "Windows OCR is not available. Install an OCR language in Windows Settings > Time & Language > Language."
                      : $"The Windows OCR language {language} is not installed.");
    }

    public string Language => _engine.RecognizerLanguage.LanguageTag;

    /// <summary>The OCR languages installed on this PC.</summary>
    public static IReadOnlyList<string> InstalledLanguages =>
        OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList();

    /// <summary>Prefer English (the game's language); otherwise any installed Latin-script language works.</summary>
    private static OcrEngine? PickEngine()
    {
        foreach (var lang in OcrEngine.AvailableRecognizerLanguages)
            if (lang.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                return OcrEngine.TryCreateFromLanguage(lang);
        return OcrEngine.TryCreateFromUserProfileLanguages()
               ?? OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault(e => e is not null);
    }

    /// <summary>
    /// Recognise text in a region. <paramref name="scale"/> enlarges small text first. <paramref name="pad"/>
    /// adds a white border after <paramref name="preprocess"/> (OCR misses text touching the edge); the boxes
    /// returned are still in <paramref name="frame"/> coordinates.
    /// </summary>
    public async Task<IReadOnlyList<TextLine>> ReadAsync(Frame frame, PixelRect? region = null, int scale = 1,
        Func<Frame, Frame>? preprocess = null, int pad = 0)
    {
        var r = (region ?? frame.Bounds).ClampTo(frame.Width, frame.Height);
        if (r.IsEmpty) return [];

        // Windows OCR refuses images larger than MaxImageDimension (2600 px) on either side. A 1920-wide window
        // enlarged ×2 is 3840 px wide, so read such areas in overlapping tiles instead of giving up.
        var max = (int)OcrEngine.MaxImageDimension / scale - 2 * pad;
        if (r.Width > max || r.Height > max)
        {
            var overlap = Math.Min(max / 4, 300);
            var merged = new List<TextLine>();
            foreach (var tile in Tiles(r, max, overlap))
            foreach (var line in await ReadAsync(frame, tile, scale, preprocess, pad))
                if (!merged.Any(l => l.Text == line.Text && Overlaps(l.Box, line.Box)))
                    merged.Add(line);
            return merged;
        }

        var crop = r == frame.Bounds ? frame : frame.Crop(r);
        if (preprocess is not null) crop = preprocess(crop);
        if (pad > 0) crop = ImageOps.Pad(crop, pad);
        if (scale > 1) crop = ImageOps.ScaleNearest(crop, scale);

        using var bitmap = crop.ToSoftwareBitmap();
        var result = await _engine.RecognizeAsync(bitmap);
        return result.Lines.Select(line => new TextLine(line.Text, line.Words.Select(w => new TextWord(w.Text,
            new PixelRect(
                r.X - pad + (int)(w.BoundingRect.X / scale),
                r.Y - pad + (int)(w.BoundingRect.Y / scale),
                (int)Math.Ceiling(w.BoundingRect.Width / scale),
                (int)Math.Ceiling(w.BoundingRect.Height / scale)))).ToList())).ToList();
    }

    /// <summary>Splits <paramref name="r"/> into tiles at most <paramref name="max"/> px on each side, overlapping.</summary>
    public static IEnumerable<PixelRect> Tiles(PixelRect r, int max, int overlap)
    {
        static IEnumerable<(int Start, int End)> Spans(int start, int length, int max, int overlap)
        {
            if (length <= max)
            {
                yield return (start, start + length);
                yield break;
            }
            var step = max - overlap;
            for (var s = start; ; s += step)
            {
                var e = Math.Min(s + max, start + length);
                yield return (e - max, e); // the last tile ends at the edge and stays full size
                if (e == start + length) yield break;
            }
        }

        foreach (var (top, bottom) in Spans(r.Y, r.Height, max, overlap))
        foreach (var (left, right) in Spans(r.X, r.Width, max, overlap))
            yield return PixelRect.FromEdges(left, top, right, bottom);
    }

    private static bool Overlaps(PixelRect a, PixelRect b) =>
        a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;
}
