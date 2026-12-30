namespace MapleTracker.Core.GameData;

/// <summary>One tile of a platform, at its place in the platform (its top left corner, from the platform's).</summary>
public sealed record PlatformPiece(SceneImage Image, int X, int Y);

/// <summary>
/// A small platform built from a map's tile set, as the game's maps are: tiles on a grid of 90 by 60, each placed by its origin.
/// </summary>
/// <param name="Pieces">In drawing order: the inside, the sides and bottom, the top, the corners.</param>
/// <param name="Line">How far down from its top a character stands: on top of the grass (<see cref="SceneGround.Grass"/>).</param>
/// <param name="Middle">Where across a character stands: the middle of its tiles, not of its overhanging edges.</param>
public sealed record MapPlatform(IReadOnlyList<PlatformPiece> Pieces, int Width, int Height, int Line, int Middle)
{
    /// <summary>
    /// A platform <paramref name="tiles"/> wide and <paramref name="rows"/> tiles deep; with no rows, a ledge: its top and bottom edges
    /// only, as the game's floating platforms are. Null without tiles.
    /// </summary>
    public static MapPlatform? Build(SceneGround ground, int tiles, int rows = 0)
    {
        if (tiles < 1 || rows < 0 || ground.Top.Count == 0 || rows > 0 && ground.Fill.Count == 0) return null;
        const int w = SceneGround.TileWidth, h = SceneGround.TileHeight;
        var placed = new List<(SceneImage Image, int X, int Y)>();
        void Put(IReadOnlyList<SceneImage> part, int variant, int x, int y)
        {
            if (part.Count > 0) placed.Add((part[variant % part.Count], x - part[variant % part.Count].OriginX, y - part[variant % part.Count].OriginY));
        }

        for (var r = 0; r < rows; r++)
        {
            for (var i = 0; i < tiles; i++) Put(ground.Fill, i + r, i * w, r * h);
            Put(ground.Left, r, 0, r * h);
            Put(ground.Right, r, tiles * w, r * h);
        }
        for (var i = 0; i < tiles; i++) Put(ground.Bottom, i, i * w, rows * h);
        for (var i = 0; i < tiles; i++) Put(ground.Top, i, i * w, 0);
        Put(ground.BottomCorners, 0, 0, rows * h);
        Put(ground.BottomCorners, 1, tiles * w, rows * h);
        Put(ground.TopCorners, 0, 0, 0);
        Put(ground.TopCorners, 1, tiles * w, 0);

        int left = placed.Min(p => p.X), top = placed.Min(p => p.Y);
        int right = placed.Max(p => p.X + p.Image.Width), bottom = placed.Max(p => p.Y + p.Image.Height);
        return new MapPlatform(placed.Select(p => new PlatformPiece(p.Image, p.X - left, p.Y - top)).ToList(), right - left, bottom - top, Math.Max(0, -top - ground.Grass),
            tiles * w / 2 - left);
    }
}
