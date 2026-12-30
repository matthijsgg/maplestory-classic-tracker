using System.Buffers.Binary;
using System.Text.Json;

namespace MapleTracker.Core.GameData;

/// <summary>One of a map's background pictures (sky, clouds, hills), as maplestory.io serves it.</summary>
/// <param name="Png">The picture.</param>
/// <param name="OriginX">The point of the picture that is placed at the layer's position.</param>
public sealed record SceneImage(byte[] Png, int Width, int Height, int OriginX, int OriginY);

/// <summary>
/// One entry of a map's <c>back</c> list: which picture, where, and how it repeats. Positions are the game's, around the map's origin;
/// the list is in drawing order, back to front.
/// </summary>
/// <param name="Type">0 once; 1 repeated across; 2 repeated down; 3 both; 4 across, drifting; 5 down, drifting; 6 and 7 both, drifting.</param>
/// <param name="RepeatX">The distance between repeats across (<c>cx</c>); 0: the picture's width.</param>
/// <param name="RepeatY">The distance between repeats down (<c>cy</c>); 0: the picture's height.</param>
public sealed record SceneLayer(SceneImage Image, int Type, int X, int Y, int RepeatX, int RepeatY)
{
    public bool RepeatsAcross => Type is 1 or 3 or 4 or 6 or 7;
    public bool RepeatsDown => Type is 2 or 3 or 5 or 6 or 7;
}

/// <summary>The scenery behind a map: its background layers, without the platforms, monsters or players.</summary>
/// <param name="Ground">The pieces its platforms are built from; null when it has none, or they weren't asked for.</param>
/// <param name="LayersFrom">The map the layers are from when not this one: a map nearby whose background fills a wide picture, where
/// this map's own doesn't (<see cref="GameDataStore.SceneFor"/>).</param>
public sealed record MapScene(int MapId, IReadOnlyList<SceneLayer> Layers, SceneGround? Ground = null, int? LayersFrom = null)
{
    /// <summary>
    /// A background at least this wide (<see cref="FilledWidth"/>) fills the session picture from side to side: the picture is 1200
    /// across and the game's screen 768 high, so this is a picture about as flat as 16:9; taller ones show less of the width.
    /// </summary>
    public const int WideView = 1366;

    /// <summary>
    /// How wide a view, around its middle, the background fills from side to side, with nothing but black next to it: a map no wider
    /// than the screen often has a background only as wide as itself (two strips repeated down), which a wider picture shows as a band.
    /// Layers that repeat across without gaps fill any width (<see cref="int.MaxValue"/>); the others fill where they are, and the
    /// width counts as far as that is unbroken on both sides of the middle. What the pictures show inside their bounds isn't looked at.
    /// </summary>
    public int FilledWidth()
    {
        var spans = new List<(int From, int To)>();
        foreach (var layer in Layers)
        {
            var width = layer.Image.Width;
            if (layer.RepeatsAcross)
            {
                if (layer.RepeatX <= width) return int.MaxValue;
                continue; // clouds far apart: no cover
            }
            var left = layer.X - layer.Image.OriginX; // from the middle of the view
            spans.Add((left, left + width));
        }
        int from = 0, to = 0; // the unbroken stretch over the middle, grown span by span
        for (var grown = true; grown;)
        {
            grown = false;
            foreach (var (l, r) in spans)
            {
                var joins = from == to ? l <= 0 && r >= 0 : l <= to && r >= from;
                if (!joins || l >= from && r <= to) continue;
                (from, to, grown) = (Math.Min(from, l), Math.Max(to, r), true);
            }
        }
        return (int)Math.Min(int.MaxValue, 2L * Math.Min(-from, to));
    }
}

/// <summary>
/// A map's tile set (<c>Map/Tile/{set}.img</c>): the pieces of its platforms, each placed on a grid of 90 by 60 by its origin. The
/// first variants of each, enough to build a small platform; a part the set doesn't have is empty.
/// </summary>
/// <param name="Top">The grass or stone along a platform's top edge (<c>enH0</c>).</param>
/// <param name="Fill">Its inside (<c>bsc</c>).</param>
/// <param name="Bottom">Its bottom edge (<c>enH1</c>).</param>
/// <param name="Left">Its left side (<c>enV0</c>).</param>
/// <param name="Right">Its right side (<c>enV1</c>).</param>
/// <param name="TopCorners">Where the top meets a side (<c>edU</c>): the left one, then the right one when there is one.</param>
/// <param name="BottomCorners">Where the bottom meets a side (<c>edD</c>).</param>
/// <param name="Grass">How far above the grid line the top edge is solid (<see cref="PngRows.FirstSolidRow"/>), on average: where
/// a character stands on top of it.</param>
public sealed record SceneGround(string Set, IReadOnlyList<SceneImage> Top, IReadOnlyList<SceneImage> Fill, IReadOnlyList<SceneImage> Bottom,
    IReadOnlyList<SceneImage> Left, IReadOnlyList<SceneImage> Right, IReadOnlyList<SceneImage> TopCorners, IReadOnlyList<SceneImage> BottomCorners,
    int Grass = 0)
{
    /// <summary>The <see cref="Grass"/> of these top edges: each one's solid part above the line, on average.</summary>
    public static int GrassOf(IReadOnlyList<SceneImage> top) => top.Count == 0
        ? 0
        : (int)Math.Round(top.Average(t => Math.Max(0, t.OriginY - (PngRows.FirstSolidRow(t.Png) ?? t.OriginY))));

    public const int TileWidth = 90, TileHeight = 60;
}

/// <summary>
/// Reads a map's scenery from maplestory.io's raw data (<see cref="GameDataClient.GetWzAsync"/>), one node per request, all cached for
/// good. Only what the picture needs is asked for: per layer its picture set (<c>bS</c>), number, type, the position along the axes
/// it doesn't repeat on, and the spacing along those it does; per picture the picture and its origin. A map's first load takes about
/// 7 requests per layer; after that, none.
/// </summary>
public static class MapSceneLoader
{
    /// <summary>Layers past this are left out: the first are the sky and what is far away, which set the look.</summary>
    public const int MaxLayers = 12;

    /// <summary>A picture larger than this either way is no background.</summary>
    public const int MaxImageSide = 4096;

    /// <summary>
    /// A tile set whose top edges are darker than this on average is the black filler some maps have at their sides (<c>tile_wetWood</c>),
    /// not ground anyone stands on.
    /// </summary>
    public const double MinGroundBrightness = 32;

    /// <summary>Of each part of a tile set, at most this many variants.</summary>
    public const int MaxTileVariants = 3;

    /// <summary>"Map/Map/Map0/010001011.img": where a map's own data is.</summary>
    public static string MapPath(int mapId) => $"Map/Map/Map{mapId / 100_000_000}/{mapId:D9}.img";

    /// <summary>
    /// The scenery of a map. Null when a node it needs can't be had now (off, blocked, offline): asking again later goes on where
    /// this stopped, from the cache. A map without background layers gives a scene without layers.
    /// </summary>
    public static async Task<MapScene?> LoadAsync(GameDataClient client, string version, int mapId, CancellationToken ct = default)
    {
        if (mapId < 0) return new MapScene(mapId, []);
        var map = MapPath(mapId);
        var (list, noBack) = await client.GetWzAsync(version, map + "/back", ct).ConfigureAwait(false);
        if (list is null && !noBack) return null;
        var (ground, groundFailed) = await GroundAsync(client, version, map, ct).ConfigureAwait(false);
        if (groundFailed) return null;
        if (noBack) return new MapScene(mapId, [], ground);

        var layers = new List<SceneLayer>();
        var images = new Dictionary<string, SceneImage?>(StringComparer.Ordinal);
        foreach (var entry in Children(list!).Select(c => int.TryParse(c, out var n) ? n : -1).Where(n => n >= 0).Order().Take(MaxLayers))
        {
            var at = $"{map}/back/{entry}";
            async Task<(JsonElement? Value, bool Failed)> Field(string name)
            {
                var (body, missing) = await client.GetWzAsync(version, $"{at}/{name}", ct).ConfigureAwait(false);
                return body is null ? (null, !missing) : (ValueOf(body), false);
            }
            async Task<int?> Int(string name)
            {
                var (value, failed) = await Field(name).ConfigureAwait(false);
                return failed ? null : IntOf(value);
            }

            var (set, setFailed) = await Field("bS").ConfigureAwait(false);
            if (setFailed) return null;
            if (set is not { ValueKind: JsonValueKind.String } s || s.GetString() is not { Length: > 0 } name || name.Contains('/') || !GameDataClient.IsWzPath(name))
                continue; // a layer without a picture set: nothing to draw
            if (await Int("ani") is not { } ani || await Int("no") is not { } no || await Int("type") is not { } type) return null;
            if (no < 0) continue;
            if (type is < 0 or > 7) type = 0;
            // Along an axis it repeats on, the position only shifts the repeats; across one it doesn't, the spacing means nothing.
            var layer = new SceneLayer(null!, type, 0, 0, 0, 0);
            int? x = 0, y = 0, cx = 0, cy = 0;
            if (layer.RepeatsAcross) cx = await Int("cx");
            else x = await Int("x");
            if (layer.RepeatsDown) cy = await Int("cy");
            else y = await Int("y");
            if (x is null || y is null || cx is null || cy is null) return null;

            // An animated layer (ani = 1) is drawn with its first frame.
            var picture = ani == 1 ? $"Map/Back/{name}.img/ani/{no}/0" : $"Map/Back/{name}.img/back/{no}";
            if (!images.TryGetValue(picture, out var image))
            {
                var (loaded, failed) = await ImageAsync(client, version, picture, ct).ConfigureAwait(false);
                if (failed) return null;
                images[picture] = image = loaded;
            }
            if (image is null) continue;
            layers.Add(layer with { Image = image, X = x.Value, Y = y.Value, RepeatX = Math.Max(0, cx.Value), RepeatY = Math.Max(0, cy.Value) });
        }
        return new MapScene(mapId, layers, ground);
    }

    /// <summary>
    /// The tile set of the map's first layer that has one (<c>{layer}/info/tS</c>), with the first variants of each part. Failed: a node
    /// it needs can't be had now. About 30 requests the first time for a set.
    /// </summary>
    private static async Task<(SceneGround? Ground, bool Failed)> GroundAsync(GameDataClient client, string version, string map, CancellationToken ct)
    {
        string? set = null;
        for (var layer = 0; layer <= 7 && set is null; layer++)
        {
            var (node, missing) = await client.GetWzAsync(version, $"{map}/{layer}/info/tS", ct).ConfigureAwait(false);
            if (node is null && !missing) return (null, true);
            if (node is not null && ValueOf(node) is { ValueKind: JsonValueKind.String } v && v.GetString() is { Length: > 0 } name &&
                !name.Contains('/') && GameDataClient.IsWzPath(name))
                set = name;
        }
        if (set is null) return (null, false);

        var failed = false;
        async Task<IReadOnlyList<SceneImage>> Part(string part)
        {
            if (failed) return [];
            var at = $"Map/Tile/{set}.img/{part}";
            var (list, missing) = await client.GetWzAsync(version, at, ct).ConfigureAwait(false);
            if (list is null)
            {
                failed |= !missing;
                return [];
            }
            var images = new List<SceneImage>();
            foreach (var n in Children(list).Select(c => int.TryParse(c, out var i) ? i : -1).Where(i => i >= 0).Order().Take(MaxTileVariants))
            {
                var (image, imageFailed) = await ImageAsync(client, version, $"{at}/{n}", ct).ConfigureAwait(false);
                if (imageFailed)
                {
                    failed = true;
                    return [];
                }
                if (image is not null) images.Add(image);
            }
            return images;
        }
        var top = await Part("enH0");
        var ground = new SceneGround(set, top, await Part("bsc"), await Part("enH1"), await Part("enV0"), await Part("enV1"),
            await Part("edU"), await Part("edD"), SceneGround.GrassOf(top));
        if (failed) return (null, true);
        var dark = top.Select(t => PngRows.Brightness(t.Png)).OfType<double>().DefaultIfEmpty(255).Average() < MinGroundBrightness;
        return (ground.Top.Count > 0 && ground.Fill.Count > 0 && !dark ? ground : null, false);
    }

    /// <summary>A picture and its origin. Failed: it can't be had now; no image and not failed: there is none (or it is no PNG).</summary>
    private static async Task<(SceneImage? Image, bool Failed)> ImageAsync(GameDataClient client, string version, string path, CancellationToken ct)
    {
        var (node, missing) = await client.GetWzAsync(version, path, ct).ConfigureAwait(false);
        if (node is null) return (null, !missing);
        if (ValueOf(node) is not { ValueKind: JsonValueKind.String } value || Png(value.GetString()) is not { } png) return (null, false);
        var (origin, noOrigin) = await client.GetWzAsync(version, path + "/origin", ct).ConfigureAwait(false);
        if (origin is null && !noOrigin) return (null, true);
        var (ox, oy) = origin is null ? (0, 0) : Point(ValueOf(origin));
        return (new SceneImage(png.Bytes, png.Width, png.Height, ox, oy), false);
    }

    /// <summary>A node's children's names (<c>{"children":[…],"type":…,"value":…}</c>).</summary>
    internal static IReadOnlyList<string> Children(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("children", out var c) &&
                   c.ValueKind == JsonValueKind.Array
                ? c.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>A node's value; null when it has none or the answer isn't one.</summary>
    internal static JsonElement? ValueOf(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("value", out var v) ? v.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A number, also one written as text (<c>no</c> comes as "1"); 0 otherwise.</summary>
    internal static int IntOf(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.Number } v when v.TryGetInt32(out var n) => n,
        { ValueKind: JsonValueKind.String } v when int.TryParse(v.GetString(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var n) => n,
        _ => 0,
    };

    private static (int X, int Y) Point(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty("x", out var x) && v.TryGetProperty("y", out var y) &&
        x.TryGetInt32(out var px) && y.TryGetInt32(out var py)
            ? (px, py)
            : (0, 0);

    /// <summary>A base64 PNG with its size from its header; null when it isn't one, or is too large to be a background.</summary>
    internal static (byte[] Bytes, int Width, int Height)? Png(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return null;
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return null;
        }
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (bytes.Length < 24 || !bytes.AsSpan(0, 8).SequenceEqual(signature) || !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return null;
        var width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4));
        return width is > 0 and <= MaxImageSide && height is > 0 and <= MaxImageSide ? (bytes, width, height) : null;
    }
}
