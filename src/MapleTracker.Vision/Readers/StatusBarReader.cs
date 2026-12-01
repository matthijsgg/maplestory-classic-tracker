using MapleTracker.Core.Parsing;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>Where the status bar's number fields are on screen. Found by <see cref="StatusBarReader.Find"/>.</summary>
public sealed record StatusBarLayout(PixelRect? Hp, PixelRect? Mp, PixelRect Exp, PixelRect RatioFallback)
{
    /// <summary>One strip holding all the fields: the only part of the window the status bar reader needs.</summary>
    public PixelRect Bounds
    {
        get
        {
            var rects = new[] { Hp, Mp, Exp, RatioFallback }.OfType<PixelRect>().Where(r => !r.IsEmpty).ToList();
            return PixelRect.FromEdges(rects.Min(r => r.X), rects.Min(r => r.Y), rects.Max(r => r.Right), rects.Max(r => r.Bottom));
        }
    }

    /// <summary>The same layout relative to a copy of <see cref="Bounds"/> instead of the whole window.</summary>
    public StatusBarLayout RelativeTo(PixelRect area)
    {
        PixelRect Move(PixelRect r) => r with { X = r.X - area.X, Y = r.Y - area.Y };
        return new StatusBarLayout(Hp is { } hp ? Move(hp) : null, Mp is { } mp ? Move(mp) : null, Move(Exp), Move(RatioFallback));
    }
}

public sealed record StatusBarReading(
    long? Exp, decimal? ExpPercent, int? Hp, int? HpMax, int? Mp, int? MpMax,
    string RawHp, string RawMp, string RawExp)
{
    public bool HasExp => Exp is not null && ExpPercent is not null;
}

public sealed class StatusBarReader(GlyphClassifier classifier)
{
    /// <summary>
    /// Finds the HP/MP/EXP fields from OCR text anywhere in the bottom part of the frame.
    /// Only the label positions are used; OCR's reading of the digits is ignored.
    /// </summary>
    public static StatusBarLayout? Find(IReadOnlyList<TextLine> lines, int frameWidth, int frameHeight)
    {
        var words = lines.SelectMany(l => l.Words).Where(w => w.Box.Y > frameHeight * 0.55).ToList();
        var exp = words.Where(w => Starts(w.Text, "EX")).OrderByDescending(w => w.Box.Y).FirstOrDefault();
        if (exp is null) return null;

        var h = Math.Max(6, exp.Box.Height);
        bool SameRow(TextWord w) => Math.Abs(w.Box.Y + w.Box.Height / 2 - (exp.Box.Y + exp.Box.Height / 2)) <= h;
        var hp = words.Where(w => Starts(w.Text, "HP") && SameRow(w) && w.Box.X < exp.Box.X).MaxBy(w => w.Box.X);
        var mp = words.Where(w => Starts(w.Text, "MP") && SameRow(w) && w.Box.X < exp.Box.X).MaxBy(w => w.Box.X);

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
        return new StatusBarLayout(hpRect, mpRect, expRect, fallback);
    }

    /// <summary>
    /// Find using a full-frame OCR result; if the labels were too small to recognise, OCR the bottom of the
    /// frame again at double size.
    /// </summary>
    public static async Task<StatusBarLayout?> FindAsync(TextFinder ocr, Frame frame, IReadOnlyList<TextLine> fullFrameLines)
    {
        var layout = Find(fullFrameLines, frame.Width, frame.Height);
        if (layout is not null) return layout;
        var bottom = PixelRect.FromEdges(0, (int)(frame.Height * 0.6), frame.Width, frame.Height);
        return Find(await ocr.ReadAsync(frame, bottom, scale: 2), frame.Width, frame.Height);
    }

    public StatusBarReading Read(Frame frame, StatusBarLayout layout)
    {
        var rawExp = ReadText(frame, layout.Exp);
        var rawHp = layout.Hp is { } hpr ? ReadText(frame, hpr) : "";
        var rawMp = layout.Mp is { } mpr ? ReadText(frame, mpr) : "";

        var exp = StatusTextParser.ParseExp(rawExp);
        var hp = StatusTextParser.ParseRatio(rawHp);
        var mp = StatusTextParser.ParseRatio(rawMp);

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

        return new StatusBarReading(exp?.Exp, exp?.Percent, hp?.Current, hp?.Max, mp?.Current, mp?.Max,
            rawHp, rawMp, rawExp);
    }

    public string ReadText(Frame frame, PixelRect region, double maxGapFactor = 1.6)
    {
        // No colour filter: Classic draws the brackets in lime green next to white digits.
        var mask = InkMask.LightText(frame, region, maxSaturation: 255);
        var glyphs = GlyphSegmenter.Segment(mask, maxGapFactor);
        return classifier.Read(glyphs);
    }

    private static bool Starts(string text, string prefix) =>
        text.TrimStart('[', '(', '.', ' ').StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
}
