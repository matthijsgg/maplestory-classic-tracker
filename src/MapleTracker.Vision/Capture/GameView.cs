using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Capture;

/// <summary>
/// The picture the game draws, which can be smaller than its window. MapleStory Classic draws at most 1366×768:
/// in its 1920×1080 mode it stretches that picture to fill the window, smoothly, so all text comes out blurred
/// and 1.4× larger. A Windows display scale stretches a window the same way. The readers know the game's pixel
/// fonts at their real size, so every capture is shrunk back to the size the game drew, and all areas are
/// given in those coordinates (<see cref="Width"/> × <see cref="Height"/>).
/// </summary>
public sealed record GameView(PixelRect Client, int Width, int Height)
{
    /// <summary>The sizes the game draws at, largest first.</summary>
    public static readonly IReadOnlyList<(int Width, int Height)> NativeSizes =
        [(1366, 768), (1280, 720), (1024, 768), (800, 600)];

    public bool IsStretched => Width != Client.Width || Height != Client.Height;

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

    /// <summary>A copy of one area (in drawn coordinates) of the game window, shrunk to the drawn size.</summary>
    public Frame? Capture(PixelRect area)
    {
        var r = area.ClampTo(Width, Height);
        if (r.IsEmpty) return null;
        if (!IsStretched) return ScreenCapture.Capture(new PixelRect(Client.X + r.X, Client.Y + r.Y, r.Width, r.Height));

        var (sx, sy, src) = SourceRect(r);
        var copy = ScreenCapture.Capture(new PixelRect(Client.X + src.X, Client.Y + src.Y, src.Width, src.Height));
        return copy is null ? null : ImageOps.Shrink(copy, r.X * sx - src.X, r.Y * sy - src.Y, sx, sy, r.Width, r.Height);
    }

    /// <summary>The whole game window, shrunk to the drawn size.</summary>
    public Frame? CaptureAll() => Capture(new PixelRect(0, 0, Width, Height));

    /// <summary>A screenshot of the whole window (e.g. loaded from disk), shrunk the way the tracker shrinks it.</summary>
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
