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

    public TextFinder()
    {
        _engine = PickEngine() ?? throw new InvalidOperationException(
            "Windows OCR is not available. Install an OCR language in Windows Settings > Time & Language > Language.");
    }

    public string Language => _engine.RecognizerLanguage.LanguageTag;

    /// <summary>Prefer English (the game's language); otherwise any installed Latin-script language works.</summary>
    private static OcrEngine? PickEngine()
    {
        foreach (var lang in OcrEngine.AvailableRecognizerLanguages)
            if (lang.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                return OcrEngine.TryCreateFromLanguage(lang);
        return OcrEngine.TryCreateFromUserProfileLanguages()
               ?? OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault(e => e is not null);
    }

    /// <summary>Recognise text in a region. <paramref name="scale"/> enlarges small text first.</summary>
    public async Task<IReadOnlyList<TextLine>> ReadAsync(Frame frame, PixelRect? region = null, int scale = 1,
        Func<Frame, Frame>? preprocess = null)
    {
        var r = (region ?? frame.Bounds).ClampTo(frame.Width, frame.Height);
        if (r.IsEmpty) return [];
        var crop = r == frame.Bounds ? frame : frame.Crop(r);
        if (preprocess is not null) crop = preprocess(crop);
        if (scale > 1) crop = ImageOps.ScaleNearest(crop, scale);
        if (crop.Width > OcrEngine.MaxImageDimension || crop.Height > OcrEngine.MaxImageDimension) return [];

        using var bitmap = crop.ToSoftwareBitmap();
        var result = await _engine.RecognizeAsync(bitmap);
        return result.Lines.Select(line => new TextLine(line.Text, line.Words.Select(w => new TextWord(w.Text,
            new PixelRect(
                r.X + (int)(w.BoundingRect.X / scale),
                r.Y + (int)(w.BoundingRect.Y / scale),
                (int)Math.Ceiling(w.BoundingRect.Width / scale),
                (int)Math.Ceiling(w.BoundingRect.Height / scale)))).ToList())).ToList();
    }
}
