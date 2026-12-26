using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Capture;

/// <summary>
/// Decides, for the game window at its current size, whether its stretch can be undone exactly (<see cref="Unstretch"/>).
/// Every few seconds the status bar is checked: if a bilinear stretch of a 768-line picture explains it, copies are solved
/// back and the normal readers read them. If not, everything stays as <see cref="GameView.For"/> has it. The choice only
/// changes when several checks in a row agree; a check that can't tell (a loading screen) doesn't count.
/// </summary>
public sealed class StretchChooser
{
    public const int Agreeing = 3;
    public static readonly TimeSpan WhileDeciding = TimeSpan.FromSeconds(1), OnceDecided = TimeSpan.FromSeconds(5);

    private (int W, int H) _window;
    private IReadOnlyList<(int Width, int Height)> _candidates = [];
    private (int Width, int Height)? _chosen, _pending; // the picture that explains the window; null: none does
    private int _agree;
    private bool _decided;
    private DateTimeOffset _next = DateTimeOffset.MinValue;
    private IReadOnlyList<((int Width, int Height) Drawn, StretchFit Fit)> _last = [];

    /// <summary>How the window is read now.</summary>
    public GameView View(PixelRect client) => _chosen is { } c && _window == (client.Width, client.Height)
        ? new GameView(client, c.Width, c.Height, Solved: true)
        : GameView.For(client);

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
        if (_window != (client.Width, client.Height))
        {
            _window = (client.Width, client.Height);
            _candidates = Candidates(client.Width, client.Height);
            _chosen = _pending = null;
            _agree = 0;
            _decided = false;
            _next = now;
            _last = [];
        }
        if (_candidates.Count == 0 || now < _next) return false;
        _next = now + (_decided ? OnceDecided : WhileDeciding);

        _last = Measure(client.Width, client.Height, _candidates, capture);
        (int, int)? fits = null;
        if (_last.Count > 0 && _last[0].Fit.Fits == true) fits = _last[0].Drawn;
        else if (_last.Count == 0 || _last.Any(r => r.Fit.Fits is null)) return false; // can't tell

        if (_decided && fits == _chosen)
        {
            _agree = 0;
            return false;
        }
        _agree = fits == _pending && _agree > 0 ? _agree + 1 : 1;
        _pending = fits;
        _next = now + WhileDeciding;
        if (_agree < Agreeing) return false;

        var changed = fits != _chosen;
        (_chosen, _decided, _agree) = (fits, true, 0);
        _next = now + OnceDecided;
        return changed;
    }

    /// <summary>
    /// For diag.log: "solved, 1366x768 left 0.21/0.27" (grey levels left over, horizontal/vertical); "averaged, …" when the
    /// stretch is known but doesn't fit; "as is, …" for a window read at its own size. Null when nothing is stretched.
    /// </summary>
    public string? Describe()
    {
        if (_candidates.Count == 0) return null;
        var how = _chosen is not null ? "solved" : GameView.DrawnSize(_window.W, _window.H) != _window ? "averaged" : "as is";
        return $"{how}{(_decided ? "" : " (deciding)")}, " +
               (_last.Count == 0 ? "not measured" : string.Join(", ", _last.Select(r => $"{r.Drawn.Width}x{r.Drawn.Height} left {r.Fit}")));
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
