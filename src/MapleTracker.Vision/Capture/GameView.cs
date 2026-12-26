using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Capture;

/// <summary>
/// The picture the game draws, which can be smaller than its window. MapleStory Classic draws at most 1366×768:
/// in its 1920×1080 mode it stretches that picture to fill the window, smoothly, so all text comes out blurred
/// and 1.4× larger. A Windows display scale stretches a window the same way. The readers know the game's pixel
/// fonts at their real size, so every capture is shrunk back to the size the game drew, and all areas are
/// given in those coordinates (<see cref="Width"/> × <see cref="Height"/>).
/// <para>
/// With UI Size "Ideal" the picture is as large as the window (or half of it, <paramref name="Doubled"/>) and only the interface keeps
/// its size: it stays at the window's edges and bottom middle, so distances from there hold and shares of the height don't.
/// </para>
/// </summary>
/// <param name="Solved">
/// The stretch is known to be plain bilinear (<see cref="StretchChooser"/>): captures are solved back to the game's own
/// pixels (<see cref="Unstretch"/>) and read like an unstretched window's. Otherwise they are averaged down
/// (<see cref="ImageOps.Shrink"/>), which blurs them the way <see cref="StretchModel"/> describes.
/// </param>
/// <param name="Doubled">
/// Every drawn pixel is a block of 2×2 (<see cref="UiDisplay.Ideal2x"/>): captures take one pixel of each block.
/// </param>
public sealed record GameView(PixelRect Client, int Width, int Height, bool Solved = false, bool Doubled = false)
{
    /// <summary>The height of the picture the game draws for every larger window.</summary>
    public const int PictureHeight = 768;

    /// <summary>The width of that picture: the nearest even number with the window's shape (1366 for 16:9, 1228 for 1920×1200).</summary>
    public static int PictureWidth(int windowWidth, int windowHeight) =>
        2 * (int)Math.Round((double)windowWidth * PictureHeight / windowHeight / 2, MidpointRounding.AwayFromZero);

    /// <summary>The sizes the game draws at, largest first.</summary>
    public static readonly IReadOnlyList<(int Width, int Height)> NativeSizes =
        [(1366, 768), (1280, 720), (1024, 768), (800, 600)];

    public bool IsStretched => Width != Client.Width || Height != Client.Height;

    /// <summary>Copies are averaged down from a stretched window: blurred. Otherwise they are the game's own pixels, as far as is known.</summary>
    public bool IsAveraged => IsStretched && !Solved && !Doubled;

    public static GameView For(PixelRect client)
    {
        var (w, h) = DrawnSize(client.Width, client.Height);
        return new GameView(client, w, h);
    }

    /// <summary>
    /// The size the game draws at in a window of this size: the window size itself when it is one of the
    /// <see cref="NativeSizes"/> (or unknown), else the largest native size with the same shape that is smaller.
    /// </summary>
    public static (int Width, int Height) DrawnSize(int windowWidth, int windowHeight)
    {
        if (windowWidth <= 0 || windowHeight <= 0 || NativeSizes.Contains((windowWidth, windowHeight)))
            return (windowWidth, windowHeight);
        var shape = (double)windowWidth / windowHeight;
        foreach (var (w, h) in NativeSizes)
            if (w < windowWidth && h < windowHeight && Math.Abs(shape / ((double)w / h) - 1) < 0.01)
                return (w, h);
        return (windowWidth, windowHeight);
    }

    /// <summary>How the readers must expect stretched text to look; null when they get the game's own pixels.</summary>
    public StretchModel? Blur => Solved || Doubled ? null : StretchModel.For(Client.Width, Client.Height, Width, Height);

    /// <summary>A copy of one area (in drawn coordinates) of the game window, brought back to the drawn size.</summary>
    public Frame? Capture(PixelRect area) => Capture(area, Grab);

    /// <summary>A copy of window pixels, relative to the client area.</summary>
    public Frame? Grab(PixelRect r) => ScreenCapture.Capture(new PixelRect(Client.X + r.X, Client.Y + r.Y, r.Width, r.Height));

    /// <param name="grab">Copies window pixels, relative to the client area.</param>
    internal Frame? Capture(PixelRect area, Func<PixelRect, Frame?> grab)
    {
        var r = area.ClampTo(Width, Height);
        if (r.IsEmpty) return null;
        if (!IsStretched) return grab(r);
        if (Doubled) return grab(new PixelRect(2 * r.X, 2 * r.Y, 2 * r.Width, 2 * r.Height)) is { } blocks ? ImageOps.Halve(blocks) : null;
        if (Solved)
            return grab(Unstretch.Source(r, Client.Width, Client.Height, Width, Height)) is { } pixels
                ? Unstretch.Recover(pixels, r, Client.Width, Client.Height, Width, Height)
                : null;

        var (sx, sy, src) = SourceRect(r);
        var copy = grab(src);
        return copy is null ? null : ImageOps.Shrink(copy, r.X * sx - src.X, r.Y * sy - src.Y, sx, sy, r.Width, r.Height);
    }

    /// <summary>The whole game window, brought back to the drawn size.</summary>
    public Frame? CaptureAll() => Capture(new PixelRect(0, 0, Width, Height));

    /// <summary>A screenshot of the whole window (e.g. loaded from disk), averaged down the way the tracker does when it can't solve the stretch.</summary>
    public static Frame ShrinkWindowFrame(Frame window)
    {
        var view = For(new PixelRect(0, 0, window.Width, window.Height));
        if (!view.IsStretched) return window;
        var (sx, sy, _) = view.SourceRect(new PixelRect(0, 0, view.Width, view.Height));
        return ImageOps.Shrink(window, 0, 0, sx, sy, view.Width, view.Height);
    }

    /// <summary>The window pixels (relative to the client area) that an area in drawn coordinates covers.</summary>
    private (double ScaleX, double ScaleY, PixelRect Source) SourceRect(PixelRect r)
    {
        double sx = (double)Client.Width / Width, sy = (double)Client.Height / Height;
        var src = PixelRect.FromEdges(
            (int)Math.Floor(r.X * sx), (int)Math.Floor(r.Y * sy),
            Math.Min(Client.Width, (int)Math.Ceiling(r.Right * sx)), Math.Min(Client.Height, (int)Math.Ceiling(r.Bottom * sy)));
        return (sx, sy, src);
    }
}
