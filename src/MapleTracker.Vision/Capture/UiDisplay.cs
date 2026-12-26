using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Capture;

/// <summary>How the game draws its interface in the window, as far as the status bar shows (<see cref="StretchChooser"/> decides).</summary>
public enum UiDisplay
{
    /// <summary>Not decided yet, or nothing fits: the window is read as if there were no other way (<see cref="GameView.For"/>).</summary>
    Unknown,

    /// <summary>The window is one of the sizes the game draws at (or hardly larger): one window pixel per drawn pixel.</summary>
    Native,

    /// <summary>UI Size "Default": 768 lines stretched to the window with a plain bilinear filter, which can be solved back.</summary>
    Stretched,

    /// <summary>UI Size "Ideal" in a window where that means 1×: the interface at its own size in a larger picture.</summary>
    Ideal1x,

    /// <summary>UI Size "Ideal" at 2×: every drawn pixel is a block of 2×2.</summary>
    Ideal2x,

    /// <summary>"Default Ratio (Filter Applied)": stretched and then sharpened. What was clipped to white can't be brought back.</summary>
    Filtered,
}

/// <summary>
/// One look at the status bar: which <see cref="UiDisplay"/> it shows, and what says so. In order:
/// <list type="number">
/// <item>a bilinear stretch explains it (<see cref="StretchFit"/>): <see cref="UiDisplay.Stretched"/>;</item>
/// <item>it is made of blocks of 2×2 equal pixels: <see cref="UiDisplay.Ideal2x"/>;</item>
/// <item>the level's boxes (<see cref="LevelReader"/>) are there at 1×, digits and all, and not at the Default size:
/// <see cref="UiDisplay.Ideal1x"/>;</item>
/// <item>the boxes are there at the Default size, and the labels are whiter than a stretch leaves them:
/// <see cref="UiDisplay.Filtered"/>.</item>
/// </list>
/// The white share comes last because it means nothing by itself: a status bar at 1× is whiter than a filtered one.
/// <para>
/// Checked on pictures made from real frames of two other projects (2026-12, UI Size Default, 3840×2160 and 2560×1600), and on
/// one real piece of a filtered status bar. No real "Ideal" picture has been seen yet.
/// </para>
/// </summary>
/// <param name="Display">Null: can't tell now (a loading screen, or something over the status bar).</param>
/// <param name="Drawn">The size of the picture behind the window, for <see cref="UiDisplay.Stretched"/>.</param>
/// <param name="Fits">How well a stretch from each candidate size explains it, best first.</param>
/// <param name="AtDefaultSize">The status bar was seen at the Default size: a look that says "unknown" is then sure it isn't Ideal.</param>
/// <param name="White">The share of nearly white pixels around the labels; null when not measured, or when something white covers them.</param>
public sealed record UiLook(UiDisplay? Display, (int Width, int Height) Drawn,
    IReadOnlyList<((int Width, int Height) Drawn, StretchFit Fit)> Fits, bool AtDefaultSize = false, double? White = null)
{
    /// <summary>
    /// More white than this around the labels: the filter. Bilinear 1.9–2.5%, bicubic 3.4–4.3%, sharpened as the game does it
    /// 5.2–6.0% (measured on stretched copies of six real frames at six sizes, the sharpening checked against one real filtered piece).
    /// The other project's 8.8% is for an area that takes in the chat's input line, which is white only while it is open.
    /// </summary>
    public const double FilteredWhite = 0.045;

    /// <summary>A pixel of this luminance counts as white.</summary>
    public const int WhiteLevel = 250;

    /// <summary>The status bar's design is 1024 wide, in the middle of the window at its bottom edge (seen at 1366 and 1228 wide).</summary>
    private const int BarWidth = 1024;

    /// <summary>The rows looked at, from the window's bottom: the status bar without the chat line and buttons above it.</summary>
    internal const int BarRows = 40;

    /// <summary>Looks at a window of this size.</summary>
    /// <param name="candidates">The pictures it may be stretched from (<see cref="StretchChooser.Candidates"/>).</param>
    /// <param name="capture">Copies a rectangle of the window (relative to its client area).</param>
    public static UiLook At(int windowWidth, int windowHeight, IReadOnlyList<(int Width, int Height)> candidates, Func<PixelRect, Frame?> capture)
    {
        var fits = StretchChooser.Measure(windowWidth, windowHeight, candidates, capture);
        if (fits.Count > 0 && fits[0].Fit.Fits == true) return new UiLook(UiDisplay.Stretched, fits[0].Drawn, fits);
        if (fits.Count == 0 || fits.Any(f => f.Fit.Fits is null)) return new UiLook(null, default, fits);
        if (IsDoubled(windowWidth, windowHeight, capture)) return new UiLook(UiDisplay.Ideal2x, default, fits);

        var own = LevelAt(new GameView(new PixelRect(0, 0, windowWidth, windowHeight), windowWidth, windowHeight), capture);
        var (width, height) = candidates[^1]; // of 768 lines, or the only one there is
        var averaged = new GameView(new PixelRect(0, 0, windowWidth, windowHeight), width, height);
        var atDefault = LevelAt(averaged, capture) is not null;
        if (own?.Level is not null) return new UiLook(atDefault ? null : UiDisplay.Ideal1x, default, fits, atDefault);
        if (!atDefault) return new UiLook(UiDisplay.Unknown, default, fits);
        // 2× is close to the Default size in some windows (1.88 at 1440 lines): with part of the bar covered it can pass for that.
        if (windowWidth % 2 == 0 && windowHeight % 2 == 0 && LevelAt(new GameView(new PixelRect(0, 0, windowWidth, windowHeight),
                windowWidth / 2, windowHeight / 2, Doubled: true), capture)?.Level is not null) return new UiLook(null, default, fits, atDefault);
        var white = WhiteShare(windowWidth, windowHeight, (double)windowHeight / height, capture);
        return new UiLook(white > FilteredWhite ? UiDisplay.Filtered : UiDisplay.Unknown, default, fits, atDefault, white);
    }

    /// <summary>The level's boxes in the picture <paramref name="view"/> gives, where the status bar has them.</summary>
    public static LevelReading? LevelAt(GameView view, Func<PixelRect, Frame?> capture)
    {
        var left = (view.Width - BarWidth) / 2;
        var area = PixelRect.FromEdges(left + 100, view.Height - BarRows, left + 240, view.Height).ClampTo(view.Width, view.Height);
        return view.Capture(area, capture) is { } copy ? LevelReader.Read(copy, copy.Bounds) : null;
    }

    private const int Pieces = 8, MinPieces = 2, SharpEdge = 40, MinEdges = 24;

    /// <summary>
    /// Whether the status bar is made of 2×2 blocks of one colour. Looked at in pieces side by side, as the stretch is: most of
    /// those with sharp edges in them must be. Any other stretch leaves blended pixels at every edge.
    /// </summary>
    public static bool IsDoubled(int windowWidth, int windowHeight, Func<PixelRect, Frame?> capture)
    {
        if (windowWidth % 2 != 0 || windowHeight % 2 != 0) return false;
        int left = windowWidth / 8 * 2, width = windowWidth / 4 * 2;
        if (capture(new PixelRect(left, windowHeight - 2 * BarRows, width, 2 * BarRows)) is not { } copy) return false;
        int whole = 0, broken = 0;
        for (var k = 0; k < Pieces; k++)
        {
            var (edges, uneven, blocks) = (0, 0, 0);
            int from = copy.Width * k / Pieces / 2, to = copy.Width * (k + 1) / Pieces / 2;
            for (var y = 0; y + 1 < copy.Height; y += 2)
            for (var x = from; x < to; x++)
            {
                blocks++;
                var pixel = copy.Pixel(2 * x, y);
                if (copy.Pixel(2 * x + 1, y) != pixel || copy.Pixel(2 * x, y + 1) != pixel || copy.Pixel(2 * x + 1, y + 1) != pixel) uneven++;
                else if (x > from && Math.Abs(copy.Pixel(2 * x - 2, y).G - pixel.G) >= SharpEdge) edges++;
            }
            if (uneven * 200 > blocks) broken++; // half a percent: the mouse pointer
            else if (edges >= MinEdges) whole++;
        }
        return whole >= MinPieces && whole > broken;
    }

    /// <summary>
    /// The share of white around "HP", "MP" and "EXP" and their numbers (x 260–620, y 733–748 of the 1024×768 design). Null when
    /// a run of white is longer than any letter's: something else is over the bar.
    /// </summary>
    public static double? WhiteShare(int windowWidth, int windowHeight, double scale, Func<PixelRect, Frame?> capture)
    {
        const int longest = 16;
        var area = PixelRect.FromEdges(
            (int)Math.Round(windowWidth / 2.0 + (260 - BarWidth / 2) * scale), (int)Math.Round(windowHeight - 35 * scale),
            (int)Math.Round(windowWidth / 2.0 + (620 - BarWidth / 2) * scale), (int)Math.Round(windowHeight - 20 * scale));
        if (area.X < 0 || capture(area) is not { } copy) return null;
        var white = 0;
        for (var y = 0; y < copy.Height; y++)
        for (int x = 0, run = 0; x < copy.Width; x++)
        {
            var (b, g, r) = copy.Pixel(x, y);
            if (0.299 * r + 0.587 * g + 0.114 * b < WhiteLevel - 0.5)
            {
                run = 0;
                continue;
            }
            white++;
            if (++run > longest * scale) return null;
        }
        return (double)white / (copy.Width * copy.Height);
    }

    /// <summary>For diag.log: "1366x768 left 0.21/0.27", then what else was measured.</summary>
    public override string ToString() =>
        (Fits.Count == 0 ? "not measured" : string.Join(", ", Fits.Select(r => $"{r.Drawn.Width}x{r.Drawn.Height} left {r.Fit}"))) +
        (White is { } w ? FormattableString.Invariant($", white {w:P1}") : "");
}

/// <summary>
/// The one line that says the game's display filter is what keeps the tracker from reading. Only while the status bar shows the
/// filter, and only after it, or the pickup log, really couldn't be read for a while: a loading screen, a covered status bar or a
/// bright map never brings it up.
/// </summary>
public sealed class FilterNotice
{
    public const string Text = "The game's display filter is on. Turn it off in the game's settings for reliable reading.";

    public static readonly TimeSpan StatusUnread = TimeSpan.FromSeconds(20), LogUnread = TimeSpan.FromMinutes(1);

    /// <summary>EXP went up this often without a line of the log being read: there were lines, and they can't be read.</summary>
    public const int RisesUnread = 5;

    /// <summary>Longer than this between two checks: the game wasn't in front, and what came before doesn't count.</summary>
    private static readonly TimeSpan Break = TimeSpan.FromSeconds(5);

    private DateTimeOffset? _checked, _statusSince, _logSince;
    private decimal? _percent;
    private int _rises;

    /// <param name="filterSeen">The filter is on and the latest look at the status bar shows it.</param>
    /// <param name="percent">The EXP percentage read last; null while the status bar can't be read.</param>
    /// <param name="logRead">A line of the pickup log was read now.</param>
    /// <returns>The line to show, or null.</returns>
    public string? Update(DateTimeOffset now, bool filterSeen, decimal? percent, bool logRead)
    {
        if (!filterSeen || now - _checked > Break) (_statusSince, _logSince, _percent, _rises) = (null, null, null, 0);
        _checked = now;
        if (!filterSeen) return null;

        _statusSince = percent is null ? _statusSince ?? now : null;
        if (logRead || _logSince is null) (_logSince, _rises) = (now, 0);
        if (percent is { } p)
        {
            if (p > _percent) _rises++;
            _percent = p;
        }
        return now - _statusSince >= StatusUnread || _rises >= RisesUnread && now - _logSince >= LogUnread ? Text : null;
    }
}
