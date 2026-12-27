using MapleTracker.Core.GameData;

namespace MapleTracker.Core.Sharing;

/// <summary>A picture of a <see cref="MapScene"/>, at its own size, in the view's whole pixels.</summary>
public readonly record struct ScenePiece(SceneImage Image, int X, int Y);

/// <summary>The scenery as the game would show it: <see cref="Width"/> × <see cref="Height"/> pixels, the pieces in drawing order.</summary>
public sealed record SceneView(int Width, int Height, IReadOnlyList<ScenePiece> Pieces);

/// <summary>
/// Lays out a map's scenery the way the game draws its background layers, with the camera on the map's origin: a layer's picture
/// has its origin at the layer's position, measured from the middle of the screen, and repeats where its type says. At the origin
/// the parallax (<c>rx</c>, <c>ry</c>) moves nothing, so it isn't needed. The view is as tall as the game's screen
/// (<see cref="ViewHeight"/>), which is what the scenery is drawn for, and as wide as the picture's shape asks; the painter scales it
/// to the picture. Where the scenery ends above the bottom of the view (the platforms would cover that in the game), the camera
/// rises until it doesn't.
/// </summary>
public static class MapSceneLayout
{
    public const int ViewHeight = 768;

    /// <summary>More pieces than this (a tiny picture repeated) and the rest is left out.</summary>
    public const int MaxPieces = 4000;

    /// <param name="width">The picture's size; the view has its shape.</param>
    public static SceneView Place(MapScene scene, double width, double height)
    {
        var viewWidth = (int)Math.Clamp(Math.Round(width / Math.Max(1, height) * ViewHeight), 1, 8 * ViewHeight);
        var down = Gap(scene, viewWidth);
        var pieces = new List<ScenePiece>();
        foreach (var layer in scene.Layers)
        {
            var image = layer.Image;
            int left = layer.X + viewWidth / 2 - image.OriginX, top = layer.Y + ViewHeight / 2 - image.OriginY + down;
            var across = layer.RepeatsAcross ? Starts(left, Step(layer.RepeatX, image.Width), viewWidth) : Once(left, image.Width, viewWidth);
            var rows = layer.RepeatsDown ? Starts(top, Step(layer.RepeatY, image.Height), ViewHeight) : Once(top, image.Height, ViewHeight);
            foreach (var y in rows)
            foreach (var x in across)
            {
                if (pieces.Count >= MaxPieces) return new SceneView(viewWidth, ViewHeight, pieces);
                // A repeat placed further apart than the picture is wide leaves a gap; one closer overlaps: as in the game.
                if (x + image.Width > 0 && y + image.Height > 0) pieces.Add(new ScenePiece(image, x, y));
            }
        }
        return new SceneView(viewWidth, ViewHeight, pieces);
    }

    /// <summary>
    /// How far the scenery must move down for its lowest edge to reach the bottom of the view: 0 when it does already, or when only
    /// layers that repeat down (a sky) are there. Only what is in view across counts.
    /// </summary>
    private static int Gap(MapScene scene, int viewWidth)
    {
        int? lowest = null;
        foreach (var layer in scene.Layers.Where(l => !l.RepeatsDown))
        {
            var left = layer.X + viewWidth / 2 - layer.Image.OriginX;
            if (!layer.RepeatsAcross && (left >= viewWidth || left + layer.Image.Width <= 0)) continue;
            var bottom = layer.Y + ViewHeight / 2 - layer.Image.OriginY + layer.Image.Height;
            lowest = Math.Max(lowest ?? bottom, bottom);
        }
        return lowest is { } b && b < ViewHeight ? ViewHeight - b : 0;
    }

    /// <summary>The spacing of repeats: the layer's own (<c>cx</c>, <c>cy</c>), else the picture's size; never less than a few pixels.</summary>
    private static int Step(int repeat, int size) => Math.Max(4, repeat > 0 ? repeat : size);

    /// <summary>Where the repeats start that are (partly) in 0…<paramref name="length"/>, given one at <paramref name="at"/>.</summary>
    private static IEnumerable<int> Starts(int at, int step, int length)
    {
        var first = at - (int)Math.Ceiling(at / (double)step) * step; // ≤ 0
        while (first > 0) first -= step;
        for (var p = first; p < length; p += step) yield return p;
    }

    private static IEnumerable<int> Once(int at, int size, int length) => at < length && at + size > 0 ? [at] : [];
}
