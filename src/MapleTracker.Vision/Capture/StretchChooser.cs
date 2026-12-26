using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Capture;

/// <summary>
/// Decides, for the game window at its current size, how the game shows itself in it (<see cref="UiDisplay"/>) and so how the window
/// is captured: the only place that does. Every few seconds the status bar is checked (<see cref="UiLook"/>): if a bilinear stretch
/// of a 768-line picture explains it, copies are solved back (<see cref="Unstretch"/>); with UI Size "Ideal" they are taken 1:1, or one
/// pixel of every 2×2 block. The normal readers read all of these. If nothing explains it, everything stays as
/// <see cref="GameView.For"/> has it. The choice only changes when several checks in a row agree; a check that can't tell (a loading
/// screen) doesn't count.
/// </summary>
public sealed class StretchChooser
{
    public const int Agreeing = 3;
    public static readonly TimeSpan WhileDeciding = TimeSpan.FromSeconds(1), OnceDecided = TimeSpan.FromSeconds(5);

    private (int W, int H) _window;
    private IReadOnlyList<(int Width, int Height)> _candidates = [];
    private (UiDisplay Display, (int Width, int Height) Drawn) _chosen, _pending; // what explains the window; Unknown: nothing does
    private int _agree;
    private bool _decided;
    private DateTimeOffset _next = DateTimeOffset.MinValue;
    private UiLook? _last;

    /// <summary>How the window is read now.</summary>
    public GameView View(PixelRect client) => _window != (client.Width, client.Height) ? GameView.For(client) : _chosen.Display switch
    {
        UiDisplay.Stretched => new GameView(client, _chosen.Drawn.Width, _chosen.Drawn.Height, Solved: true),
        UiDisplay.Ideal1x => new GameView(client, client.Width, client.Height),
        UiDisplay.Ideal2x => new GameView(client, client.Width / 2, client.Height / 2, Doubled: true),
        _ => GameView.For(client),
    };

    /// <summary>What was decided for the window; <see cref="UiDisplay.Unknown"/> until then.</summary>
    public UiDisplay Display => _window != default && _candidates.Count == 0 ? UiDisplay.Native : _chosen.Display;

    /// <summary>Every check needed was made, or none is.</summary>
    public bool Decided => _decided || Display == UiDisplay.Native;

    /// <summary>
    /// The latest checks say that the window changed to or from UI Size "Ideal", and it isn't believed yet: what is read meanwhile is
    /// read at the wrong size, so nothing should be counted from it. Never while it is only about the stretch or the filter, and not for
    /// long: when the next checks can't tell (something covers the status bar), reading goes on as it was.
    /// </summary>
    public bool Switching => _agree > 0 && _pending != _chosen && _checked - _agreed <= SwitchingAtMost && (IsIdeal(_pending.Display) || IsIdeal(_chosen.Display));

    /// <summary>How long after a check that saw another size nothing is read; the checks are 1 second apart then.</summary>
    private static readonly TimeSpan SwitchingAtMost = TimeSpan.FromSeconds(3);

    private DateTimeOffset _checked, _agreed; // the last call, and the last look that spoke for the pending way

    private static bool IsIdeal(UiDisplay display) => display is UiDisplay.Ideal1x or UiDisplay.Ideal2x;

    /// <summary>The filter is on, and the latest check still sees it (not a loading screen, nor something over the status bar).</summary>
    public bool FilterSeen => _chosen.Display == UiDisplay.Filtered && _last?.Display == UiDisplay.Filtered;

    /// <summary>
    /// The pictures a window of this size may be stretched from: the one <see cref="GameView.DrawnSize"/> assumes, and one
    /// of 768 lines with the window's shape. Empty when the game draws at the window's size.
    /// </summary>
    public static IReadOnlyList<(int Width, int Height)> Candidates(int windowWidth, int windowHeight)
    {
        var known = GameView.DrawnSize(windowWidth, windowHeight);
        var found = new List<(int, int)>();
        if (known != (windowWidth, windowHeight)) found.Add(known);
        if (windowHeight > GameView.PictureHeight) found.Add((GameView.PictureWidth(windowWidth, windowHeight), GameView.PictureHeight));
        return found.Distinct().Where(d => Unstretch.CanSolve(windowWidth, windowHeight, d.Item1, d.Item2)).ToList();
    }

    /// <summary>Where the fit is measured (drawn coordinates): the status bar, always there and full of sharp edges.</summary>
    public static PixelRect MeasuredArea(int drawnWidth, int drawnHeight) =>
        PixelRect.FromEdges(drawnWidth / 4, drawnHeight - 40, drawnWidth * 3 / 4, drawnHeight);

    private const int Pieces = 8, MinPieces = 2;

    /// <summary>
    /// The fit over <see cref="MeasuredArea"/>: measured in pieces side by side, of which the middle one counts. Something
    /// that isn't the game's own picture, such as another program's window over a corner, then doesn't decide it.
    /// </summary>
    /// <param name="copy">The window pixels of <see cref="Unstretch.Source"/> for that area, <paramref name="source"/>.</param>
    private static StretchFit Measure(Frame copy, PixelRect source, int windowWidth, int windowHeight, int drawnWidth, int drawnHeight)
    {
        var area = MeasuredArea(drawnWidth, drawnHeight);
        var fits = Enumerable.Range(0, Pieces).Select(k =>
        {
            var piece = PixelRect.FromEdges(area.X + area.Width * k / Pieces, area.Y, area.X + area.Width * (k + 1) / Pieces, area.Bottom);
            var src = Unstretch.Source(piece, windowWidth, windowHeight, drawnWidth, drawnHeight);
            return Unstretch.Measure(copy.Crop(src with { X = src.X - source.X, Y = src.Y - source.Y }), piece,
                windowWidth, windowHeight, drawnWidth, drawnHeight);
        }).ToList();
        static double? Middle(IEnumerable<double?> values) =>
            values.OfType<double>().Order().ToList() is { Count: >= MinPieces } known ? known[known.Count / 2] : null;
        return new StretchFit(Middle(fits.Select(f => f.Horizontal)), Middle(fits.Select(f => f.Vertical)));
    }

    /// <summary>The fit of each candidate, best first.</summary>
    /// <param name="capture">Copies a rectangle of the window (relative to its client area).</param>
    public static IReadOnlyList<((int Width, int Height) Drawn, StretchFit Fit)> Measure(int windowWidth, int windowHeight,
        IEnumerable<(int Width, int Height)> candidates, Func<PixelRect, Frame?> capture)
    {
        var result = new List<((int, int), StretchFit Fit)>();
        foreach (var (w, h) in candidates)
        {
            var source = Unstretch.Source(MeasuredArea(w, h), windowWidth, windowHeight, w, h);
            if (capture(source) is { } copy) result.Add(((w, h), Measure(copy, source, windowWidth, windowHeight, w, h)));
        }
        return result.OrderBy(r => r.Fit.Worst ?? double.MaxValue).ToList();
    }

    /// <summary>Checks the window when it is time to. True when the way to read it changed.</summary>
    public bool Update(PixelRect client, DateTimeOffset now, Func<PixelRect, Frame?> capture)
    {
        _checked = now;
        if (_window != (client.Width, client.Height))
        {
            _window = (client.Width, client.Height);
            _candidates = Candidates(client.Width, client.Height);
            _chosen = _pending = default;
            _agree = 0;
            _decided = false;
            _next = now;
            _last = null;
        }
        if (_candidates.Count == 0 || now < _next) return false;
        _next = now + (_decided ? OnceDecided : WhileDeciding);

        _last = UiLook.At(client.Width, client.Height, _candidates, capture);
        if (_last.Display is not { } display) return false; // can't tell
        // Ideal and the filter are only believed on clear signs, and only given up for clear signs of something else: the status
        // bar's level can be covered while the rest of it isn't.
        if (display == UiDisplay.Unknown && !_last.AtDefaultSize &&
            _chosen.Display is UiDisplay.Ideal1x or UiDisplay.Ideal2x or UiDisplay.Filtered) return false;
        var seen = (display, _last.Drawn);

        if (_decided && seen == _chosen)
        {
            _agree = 0;
            return false;
        }
        _agree = seen == _pending && _agree > 0 ? _agree + 1 : 1;
        _pending = seen;
        _agreed = now;
        _next = now + WhileDeciding;
        if (_agree < Agreeing) return false;

        var before = View(client);
        (_chosen, _decided, _agree) = (seen, true, 0);
        _next = now + OnceDecided;
        return View(client) != before; // whether the filter is on makes no difference to the copies
    }

    /// <summary>
    /// For diag.log: "solved, 1366x768 left 0.21/0.27" (grey levels left over, horizontal/vertical); "averaged, …" when the
    /// stretch is known but doesn't fit; "halved, …" for 2×2 blocks; "as is, …" for a window read at its own size. Then the white
    /// share, when it was needed. Null when nothing is stretched.
    /// </summary>
    public string? Describe()
    {
        if (_candidates.Count == 0) return null;
        var view = View(new PixelRect(0, 0, _window.W, _window.H));
        var how = view.Solved ? "solved" : view.Doubled ? "halved" : view.IsStretched ? "averaged" : "as is";
        return $"{how}{(_decided ? "" : " (deciding)")}, {_last?.ToString() ?? "not measured"}";
    }

    /// <summary>
    /// Where the game's picture starts in a screenshot with a title bar and borders around it: the offset at which the stretch
    /// fits best, looked for along each axis on its own. Null when it fits nowhere.
    /// </summary>
    public static (int X, int Y)? FindClient(Frame screenshot, int windowWidth, int windowHeight, int drawnWidth, int drawnHeight)
    {
        int spareX = screenshot.Width - windowWidth, spareY = screenshot.Height - windowHeight;
        if (spareX < 0 || spareY < 0) return null;
        var src = Unstretch.Source(MeasuredArea(drawnWidth, drawnHeight), windowWidth, windowHeight, drawnWidth, drawnHeight);
        (double Left, int At)? Best(int spare, Func<int, PixelRect> at, Func<StretchFit, double?> axis) =>
            Enumerable.Range(0, spare + 1).AsParallel()
                .Select(o => (Left: axis(Measure(screenshot.Crop(at(o)), src, windowWidth, windowHeight, drawnWidth, drawnHeight)), At: o))
                .Where(r => r.Left is not null).Select(r => (r.Left!.Value, r.At)).OrderBy(r => r).Cast<(double, int)?>().FirstOrDefault();

        // Each axis is solved line by line, so the other axis's offset hardly matters: start from the usual even borders.
        var y = Best(spareY, o => src with { X = src.X + spareX / 2, Y = src.Y + o }, f => f.Vertical);
        if (y is not { } foundY || foundY.Left > StretchFit.Limit) return null;
        var x = Best(spareX, o => src with { X = src.X + o, Y = src.Y + foundY.At }, f => f.Horizontal);
        return x is { } foundX && foundX.Left <= StretchFit.Limit ? (foundX.At, foundY.At) : null;
    }
}
