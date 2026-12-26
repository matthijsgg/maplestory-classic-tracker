namespace MapleTracker.Core.Layout;

/// <summary>Where the box beside the cursor goes (an item's name and prices), in screen pixels.</summary>
public static class TipPlacement
{
    /// <summary>
    /// Below and right of the cursor, flipped to the other side where <paramref name="screen"/> ends, and always inside
    /// it (from its top left corner when the box is bigger than the screen).
    /// </summary>
    public static (int X, int Y) Beside(int cursorX, int cursorY, int width, int height, PanelBox screen)
    {
        var x = cursorX + 16 + width <= screen.Right ? cursorX + 16 : cursorX - 8 - width;
        var y = cursorY + 20 + height <= screen.Bottom ? cursorY + 20 : cursorY - 8 - height;
        return (Math.Max(screen.X, Math.Min(x, screen.Right - width)), Math.Max(screen.Y, Math.Min(y, screen.Bottom - height)));
    }
}
