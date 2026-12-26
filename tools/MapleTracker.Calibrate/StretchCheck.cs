using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Imaging;

/// <summary>The calibrate tool's <c>stretch</c>: residual and choice for a raw screenshot (see Program.cs for its options).</summary>
internal static class StretchCheck
{
    /// <summary>Window sizes looked for in a screenshot with borders, largest first.</summary>
    private static readonly (int W, int H)[] UsualSizes =
    [
        (3840, 2160), (2560, 1600), (2560, 1440), (1920, 1200), (1920, 1080), (1708, 960), (1680, 1050), (1600, 900),
        (1280, 960), (1366, 768), (1280, 720), (1024, 768), (800, 600),
    ];

    /// <summary>The most a title bar and borders add to a window's size.</summary>
    private const int MostBorder = 80;

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("stretch <screenshot.png> [--window w,h] [--client x,y] [--save <out.png>]");
            return 1;
        }
        if (Open(await Frame.LoadAsync(args[1]), args) is not var (window, view)) return 1;

        if (Array.IndexOf(args, "--save") is var s and > 0 && s + 1 < args.Length && view.IsStretched)
        {
            var picture = Picture(window, view);
            await picture.SavePngAsync(args[s + 1]);
            Console.WriteLine($"Saved:      {args[s + 1]} ({picture.Width}x{picture.Height})");
        }
        return 0;
    }

    /// <summary>The picture the game drew, brought back the way the app does for this view.</summary>
    public static Frame Picture(Frame window, GameView view) =>
        view.Solved ? Unstretch.Recover(window, view.Width, view.Height)
        : view.Doubled ? ImageOps.Halve(window)
        : view.IsStretched ? GameView.ShrinkWindowFrame(window) : window;

    /// <summary>
    /// A screenshot of the game window (or a diagnostics frame, which has the size the game draws at) as the other commands read it:
    /// with UI Size "Ideal" at its own size, else a stretched one averaged down.
    /// </summary>
    public static Frame AsRead(Frame window) =>
        UiLook.At(window.Width, window.Height, StretchChooser.Candidates(window.Width, window.Height), window.Crop).Display switch
        {
            UiDisplay.Ideal1x => window,
            UiDisplay.Ideal2x => ImageOps.Halve(window),
            _ => GameView.ShrinkWindowFrame(window),
        };

    /// <summary>
    /// The game's window in a screenshot, and how the app would undo its stretch; prints what was found and why. Null when the
    /// window (given with <c>--window</c> and <c>--client</c>) isn't in the screenshot.
    /// </summary>
    public static (Frame Window, GameView View)? Open(Frame shot, string[] args)
    {
        Console.WriteLine($"Screenshot: {shot.Width}x{shot.Height}");
        var given = Pair(args, "--window");
        var (w, h) = given ?? Guess(shot);
        if (w <= 0 || h <= 0 || w > shot.Width || h > shot.Height)
        {
            Console.WriteLine($"A {w}x{h} window doesn't fit in this screenshot.");
            return null;
        }
        Console.WriteLine($"Game area:  {w}x{h}" + (given is null ? " (guessed; --window w,h to set it)" : ""));

        var candidates = StretchChooser.Candidates(w, h);
        if (candidates.Count == 0)
        {
            Console.WriteLine("Choice:     none needed, the game draws at this size.");
            return (shot.Crop(new PixelRect(0, 0, w, h)), new GameView(new PixelRect(0, 0, w, h), w, h));
        }

        (int X, int Y)? at = Pair(args, "--client");
        if (at is null && (w, h) == (shot.Width, shot.Height)) at = (0, 0);
        if (at is null)
        {
            foreach (var (dw, dh) in candidates) at ??= StretchChooser.FindClient(shot, w, h, dw, dh);
            // Fits nowhere: the usual place, even borders and the title bar above.
            var side = (shot.Width - w) / 2;
            Console.WriteLine(at is { } found
                ? $"Starts at:  {found.X},{found.Y} (where the stretch fits best)"
                : $"Starts at:  {side},{Math.Max(0, shot.Height - h - side)} (assumed: the stretch fits nowhere; --client x,y to set it)");
            at ??= (side, Math.Max(0, shot.Height - h - side));
        }
        var window = shot.Crop(new PixelRect(at.Value.X, at.Value.Y, w, h));
        if ((window.Width, window.Height) != (w, h))
        {
            Console.WriteLine("The game area runs off the screenshot.");
            return null;
        }

        var fits = StretchChooser.Measure(w, h, candidates, window.Crop);
        foreach (var (drawn, fit) in fits)
            Console.WriteLine($"Residual:   {fit} horizontal/vertical if drawn at {drawn.Width}x{drawn.Height} " +
                              $"(limit {StretchFit.Limit:0.0}): {(fit.Fits switch { true => "fits", false => "doesn't fit", _ => "can't tell" })}");

        // What tells the other display settings apart.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var look = UiLook.At(w, h, candidates, window.Crop);
        var took = clock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"Blocks:     {UiLook.IsDoubled(w, h, window.Crop) switch
        {
            true => "the status bar is made of 2x2 blocks (Ideal at 2x)",
            null => "part of the status bar is made of 2x2 blocks: is something over the rest?",
            _ => "no 2x2 blocks",
        }}");
        Console.WriteLine($"Level:      at 1x {Level(new GameView(new PixelRect(0, 0, w, h), w, h))}, " +
                          $"at the Default size {Level(new GameView(new PixelRect(0, 0, w, h), candidates[^1].Width, candidates[^1].Height))}");
        Console.WriteLine("White:      " + (UiLook.WhiteShare(w, h, (double)h / candidates[^1].Height, window.Crop) is { } white
            ? FormattableString.Invariant($"{100 * white:0.00}% around the status bar's labels at the Default size (filter: over {100 * UiLook.FilteredWhite:0.0}%; ") +
              "means something only when no stretch fits and the level is seen at the Default size)"
            : "something white is over the status bar's labels, or it isn't there"));
        Console.WriteLine($"Look:       {look.Display?.ToString() ?? "can't tell"} ({took:0} ms, the first one)");

        // The app's own decision, over as many checks as it takes.
        var chooser = new StretchChooser();
        var client = new PixelRect(0, 0, w, h);
        for (var k = 0; k < StretchChooser.Agreeing; k++)
            chooser.Update(client, DateTimeOffset.UnixEpoch + k * StretchChooser.WhileDeciding, window.Crop);
        var view = chooser.View(client);
        Console.WriteLine($"Mode:       {(chooser.Decided ? chooser.Display.ToString() : "not decided")}");
        Console.WriteLine($"Choice:     {chooser.Describe()}");
        Console.WriteLine(view.Solved ? "            The stretch is undone exactly; the normal readers read it."
            : view.Doubled ? "            One pixel of every 2x2 block; the normal readers read it."
            : view.IsStretched ? "            Averaged down and read as blurred text, as before."
            : "            Read at the window's own size, as before.");
        if (chooser.Display == UiDisplay.Filtered) Console.WriteLine("            " + FilterNotice.Text);
        return (window, view);

        string Level(GameView v) => UiLook.LevelAt(v, window.Crop) is { } level
            ? level.Level is { } n ? $"reads {n}" : $"{level.Boxes} boxes"
            : "not seen";
    }

    private static (int W, int H) Guess(Frame shot)
    {
        // A raw frame is the game area itself; a window with borders is a little larger than a usual size.
        if (UsualSizes.Contains((shot.Width, shot.Height))) return (shot.Width, shot.Height);
        var inside = UsualSizes.Where(u => shot.Width - u.W is >= 0 and <= MostBorder && shot.Height - u.H is >= 0 and <= MostBorder).ToList();
        return inside.Count > 0 ? inside[0] : (shot.Width, shot.Height);
    }

    private static (int, int)? Pair(string[] args, string name) =>
        Array.IndexOf(args, name) is var i and > 0 && i + 1 < args.Length && args[i + 1].Split(',', 'x') is [var a, var b] &&
        int.TryParse(a, out var x) && int.TryParse(b, out var y) ? (x, y) : null;
}
