using MapleTracker.Core.Parsing;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// Where the status bar's number fields are on screen. Found by <see cref="StatusBarReader.Find"/>.
/// <see cref="Level"/>: where to look for the level boxes ("LV. [2][2]"), left of the HP field.
/// </summary>
public sealed record StatusBarLayout(PixelRect? Hp, PixelRect? Mp, PixelRect Exp, PixelRect RatioFallback, PixelRect? Level = null)
{
    /// <summary>One strip holding all the fields: the only part of the window the status bar reader needs.</summary>
    public PixelRect Bounds
    {
        get
        {
            var rects = new[] { Hp, Mp, Exp, RatioFallback, Level }.OfType<PixelRect>().Where(r => !r.IsEmpty).ToList();
            return PixelRect.FromEdges(rects.Min(r => r.X), rects.Min(r => r.Y), rects.Max(r => r.Right), rects.Max(r => r.Bottom));
        }
    }

    /// <summary>The same layout relative to a copy of <see cref="Bounds"/> instead of the whole window.</summary>
    public StatusBarLayout RelativeTo(PixelRect area)
    {
        PixelRect Move(PixelRect r) => r with { X = r.X - area.X, Y = r.Y - area.Y };
        return new StatusBarLayout(Hp is { } hp ? Move(hp) : null, Mp is { } mp ? Move(mp) : null, Move(Exp), Move(RatioFallback),
            Level is { } level ? Move(level) : null);
    }
}

public sealed record StatusBarReading(
    long? Exp, decimal? ExpPercent, int? Hp, int? HpMax, int? Mp, int? MpMax,
    string RawHp, string RawMp, string RawExp, LevelReading? Level = null)
{
    /// <summary>The EXP field was read. From about level 57 it shows only a percentage: see <see cref="HasExactExp"/>.</summary>
    public bool HasExp => ExpPercent is not null;

    /// <summary>The EXP field was read, and it shows the exact number.</summary>
    public bool HasExactExp => Exp is not null && ExpPercent is not null;
}

public sealed class StatusBarReader(GlyphClassifier classifier)
{
    /// <summary>
    /// Finds the HP/MP/EXP fields from OCR text anywhere in the bottom part of the frame.
    /// Only the label positions are used; OCR's reading of the digits is ignored.
    /// Other text can contain "EXP" too (the pickup log's "You received EXP", chat), so the EXP label with
    /// HP and MP labels on its row wins; among equals, the lowest one.
    /// </summary>
    public static StatusBarLayout? Find(IReadOnlyList<TextLine> lines, int frameWidth, int frameHeight) =>
        FindScored(lines, frameWidth, frameHeight)?.Layout;

    /// <returns>The layout, and how many of the HP and MP labels were found next to the EXP label (0–2).</returns>
    private static (StatusBarLayout Layout, int Score)? FindScored(IReadOnlyList<TextLine> lines, int frameWidth, int frameHeight)
    {
        var words = lines.SelectMany(l => l.Words).Where(w => w.Box.Y > frameHeight * 0.55).ToList();
        var best = words.Where(w => Starts(w.Text, "EX"))
            .Select(exp => (Exp: exp, Hp: LabelLeftOf(words, exp, "HP"), Mp: LabelLeftOf(words, exp, "MP")))
            .Select(c => (c.Exp, c.Hp, c.Mp, Score: (c.Hp is null ? 0 : 1) + (c.Mp is null ? 0 : 1)))
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.Exp.Box.Y)
            .FirstOrDefault();
        if (best.Exp is not { } exp) return null;
        var (hp, mp) = (best.Hp, best.Mp);
        var h = Math.Max(6, exp.Box.Height);

        var top = exp.Box.Y - (int)(h * 0.35);
        var bottom = exp.Box.Bottom + (int)(h * 0.35);
        PixelRect Field(TextWord w, int right) =>
            PixelRect.FromEdges(Math.Max(0, w.Box.X - h / 4), top, Math.Min(frameWidth, right), bottom)
                .ClampTo(frameWidth, frameHeight);

        var expRect = Field(exp, exp.Box.X + 16 * h);
        PixelRect? hpRect = hp is null ? null : Field(hp, (mp is not null && mp.Box.X > hp.Box.X ? mp.Box.X : exp.Box.X) - 1);
        PixelRect? mpRect = mp is null ? null : Field(mp, exp.Box.X - 1);
        var fallback = PixelRect.FromEdges(Math.Max(0, exp.Box.X - 30 * h), top, exp.Box.X - 1, bottom)
            .ClampTo(frameWidth, frameHeight);
        // The level boxes sit left of the HP field, a little lower than the labels (at 1366×768: x 329–352, y 744–756,
        // with the EXP label at x 724, y 738–747).
        var levelRight = (hp?.Box.X ?? exp.Box.X - 24 * h) - h / 2;
        var level = PixelRect.FromEdges(Math.Max(0, exp.Box.X - 55 * h), exp.Box.Y - h, Math.Max(0, levelRight),
            exp.Box.Bottom + 2 * h).ClampTo(frameWidth, frameHeight);
        return (new StatusBarLayout(hpRect, mpRect, expRect, fallback, level.IsEmpty ? null : level), best.Score);
    }

    /// <summary>
    /// Find using a full-frame OCR result. The labels are small, and which OCR pass recognises all three
    /// depends on the window size and the OCR language, so until EXP is found with HP and MP next to it, the
    /// bottom of the frame is read again at double size: cleaned up (keeping only light text), then plain.
    /// </summary>
    public static async Task<StatusBarLayout?> FindAsync(TextFinder ocr, Frame frame, IReadOnlyList<TextLine> fullFrameLines)
    {
        var best = FindScored(fullFrameLines, frame.Width, frame.Height);
        var bottom = PixelRect.FromEdges(0, (int)(frame.Height * 0.6), frame.Width, frame.Height);
        foreach (var lightOnly in new[] { true, false })
        {
            if (best is { Score: 2 }) break;
            var lines = lightOnly
                ? await ocr.ReadAsync(frame, bottom, scale: 2, pad: 4,
                    preprocess: f => ImageOps.LightTextToBlackOnWhite(f, minLuminance: 180, maxSaturation: 255))
                : await ocr.ReadAsync(frame, bottom, scale: 2);
            if (FindScored(lines, frame.Width, frame.Height) is { } found && (best is null || found.Score > best.Value.Score))
                best = found;
        }
        return best?.Layout;
    }

    public StatusBarReading Read(Frame frame, StatusBarLayout layout)
    {
        var rawExp = ReadText(frame, layout.Exp);
        var rawHp = layout.Hp is { } hpr ? ReadText(frame, hpr) : "";
        var rawMp = layout.Mp is { } mpr ? ReadText(frame, mpr) : "";

        var exp = StatusTextParser.ParseExp(rawExp);
        var hp = StatusTextParser.ParseRatio(rawHp);
        var mp = StatusTextParser.ParseRatio(rawMp);

        // In the 1920×1080 mode (shrunk back to 1366×768) the lime-green brackets blur to about the ink cut-off and
        // break apart ("?P5.682?12.03%?"). A field that doesn't parse is read once more with a lower cut-off, which
        // keeps them whole; it is only used when it parses. (Lower still and the digits start to break.)
        // Also when only a percentage was read: a number that shows up with the lower cut-off was there.
        if (exp?.Exp is null)
        {
            var lowText = ReadText(frame, layout.Exp, cutFraction: LowCut);
            var lowExp = StatusTextParser.ParseExp(lowText);
            if (exp is null || lowExp?.Exp is not null) exp = lowExp ?? exp;
            if (exp is null && StatusTextParser.ParsePercentOnly(ReadText(frame, layout.Exp, cutFraction: LabelCut), lowText) is { } percent)
                exp = (null, percent);
        }
        if (hp is null && layout.Hp is { } hpLow) hp = StatusTextParser.ParseRatio(ReadText(frame, hpLow, cutFraction: LowCut));
        if (mp is null && layout.Mp is { } mpLow) mp = StatusTextParser.ParseRatio(ReadText(frame, mpLow, cutFraction: LowCut));

        if (hp is null || mp is null)
        {
            // Labels not found by OCR: read the whole row left of EXP; the first [a/b] is HP, the second MP.
            var row = ReadText(frame, layout.RatioFallback, maxGapFactor: 100);
            var ratios = StatusTextParser.ParseRatios(row).ToList();
            if (ratios.Count >= 2)
            {
                hp ??= ratios[^2];
                mp ??= ratios[^1];
            }
        }

        var level = layout.Level is { } levelArea ? LevelReader.Read(frame, levelArea) : null;
        return new StatusBarReading(exp?.Exp, exp?.Percent, hp?.Current, hp?.Max, mp?.Current, mp?.Max,
            rawHp, rawMp, rawExp, level);
    }

    /// <summary>Ink cut-off for a second read of a field that didn't parse (the default is 0.35).</summary>
    private const double LowCut = 0.30;

    /// <summary>
    /// Ink cut-off at which the label "EXP" keeps apart when no number follows it (1920×1080 mode). The cut-off is relative
    /// to the field's brightest ink, so without the number the default loses the label.
    /// </summary>
    private const double LabelCut = 0.40;

    public string ReadText(Frame frame, PixelRect region, double maxGapFactor = 1.6, double cutFraction = 0.35)
    {
        // No colour filter: Classic draws the brackets in lime green next to white digits.
        var mask = InkMask.LightText(frame, region, maxSaturation: 255, cutFraction: cutFraction);
        var glyphs = GlyphSegmenter.Segment(mask, maxGapFactor);
        return classifier.Read(glyphs);
    }

    /// <summary>The nearest word starting with <paramref name="label"/> on the same row, left of <paramref name="exp"/>.</summary>
    private static TextWord? LabelLeftOf(IEnumerable<TextWord> words, TextWord exp, string label)
    {
        var h = Math.Max(6, exp.Box.Height);
        return words.Where(w => Starts(w.Text, label) && w.Box.X < exp.Box.X &&
                                Math.Abs(w.Box.Y + w.Box.Height / 2 - (exp.Box.Y + exp.Box.Height / 2)) <= h)
            .MaxBy(w => w.Box.X);
    }

    private static bool Starts(string text, string prefix) =>
        text.TrimStart('[', '(', '.', ' ').StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
}
