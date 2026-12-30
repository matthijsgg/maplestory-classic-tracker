using System.Buffers.Binary;
using System.Net;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Sharing;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Tests;

/// <summary>
/// A map's scenery for the session picture: read from maplestory.io's raw data (shapes as it answered on 2026-12-27), cached, laid
/// out as the game draws its background, and shown only with the map.
/// </summary>
public sealed class MapSceneTests : IDisposable
{
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "mt-scene-" + Guid.NewGuid().ToString("N"));
    private readonly FakeMapleIo _io = new();
    private readonly GameDataSettings _settings = new();

    private const string Map = "/api/wz/MCW/1.2/Map/Map/Map0/000000040.img/back";
    private const string Set = "/api/wz/MCW/1.2/Map/Back/back_test.img";
    private const string MapRoot = "/api/wz/MCW/1.2/Map/Map/Map0/000000040.img";
    private const string Tiles = "/api/wz/MCW/1.2/Map/Tile/tile_test.img";

    public MapSceneTests()
    {
        // Snail Hunting Ground I (map 40 in FakeMapleIo's list): a sky, a hill once, an animated strip, and an entry without a picture set.
        // "no" comes as text, the other numbers as numbers.
        Node(Map, children: ["0", "1", "2", "10"]);
        Field(0, "bS", "\"back_test\""); Field(0, "no", "\"0\""); Field(0, "ani", "0"); Field(0, "type", "3"); Field(0, "cy", "0"); // no cx
        Field(1, "bS", "\"back_test\""); Field(1, "no", "\"1\""); Field(1, "ani", "0"); Field(1, "type", "0"); Field(1, "x", "100"); Field(1, "y", "50");
        Field(2, "bS", "\"back_test\""); Field(2, "no", "\"2\""); Field(2, "ani", "1"); Field(2, "type", "1"); Field(2, "y", "-20"); Field(2, "cx", "600");
        Image($"{Set}/back/0", 256, 256, (128, 128));
        Image($"{Set}/back/1", 300, 100, (150, 100));
        Image($"{Set}/ani/2/0", 200, 80, origin: null);
    }

    public void Dispose()
    {
        _io.Dispose();
        if (Directory.Exists(_cache)) Directory.Delete(_cache, recursive: true);
    }

    private GameDataClient Client() => new(_settings, _io.Http, _cache, gap: TimeSpan.Zero);

    private void Node(string path, string[]? children = null, string? value = null) =>
        _io.Answers[path] = (HttpStatusCode.OK,
            $$"""{"children":[{{string.Join(",", (children ?? []).Select(c => $"\"{c}\""))}}],"type":4{{(value is null ? "" : $",\"value\":{value}")}}}""");

    private void Field(int entry, string name, string value) => Node($"{Map}/{entry}/{name}", value: value);

    private void Image(string path, int width, int height, (int X, int Y)? origin)
    {
        Node(path, children: origin is null ? ["z"] : ["origin", "z"], value: $"\"{Png(width, height)}\"");
        if (origin is { } o) Node(path + "/origin", value: $$"""{"x":{{o.X}},"y":{{o.Y}},"isEmpty":false}""");
    }

    /// <summary>The start of a PNG: signature and header, which is all the loader reads.</summary>
    private static string Png(int width, int height)
    {
        var b = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(b, 0);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(20), height);
        return Convert.ToBase64String(b);
    }

    // ── Reading it ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Reads_the_layers_in_drawing_order_with_their_pictures()
    {
        var scene = await MapSceneLoader.LoadAsync(Client(), "1.2", 40);

        Assert.NotNull(scene);
        Assert.Equal(3, scene.Layers.Count); // entry 10 has no picture set
        var (sky, hill, strip) = (scene.Layers[0], scene.Layers[1], scene.Layers[2]);
        Assert.True(sky.RepeatsAcross && sky.RepeatsDown);
        Assert.Equal((256, 256, 128, 128), (sky.Image.Width, sky.Image.Height, sky.Image.OriginX, sky.Image.OriginY));
        Assert.Equal((0, 100, 50), (hill.Type, hill.X, hill.Y));
        Assert.Equal((150, 100), (hill.Image.OriginX, hill.Image.OriginY));
        Assert.Equal((1, -20, 600), (strip.Type, strip.Y, strip.RepeatX));
        Assert.Equal((200, 80, 0, 0), (strip.Image.Width, strip.Image.Height, strip.Image.OriginX, strip.Image.OriginY)); // its first frame
    }

    [Fact]
    public async Task Reads_the_first_variants_of_the_tile_set_of_the_first_layer_that_has_one()
    {
        Assert.Null((await MapSceneLoader.LoadAsync(Client(), "1.2", 10))!.Ground); // no layer has one

        Node($"{MapRoot}/2/info/tS", value: "\"tile_test\"");
        Node($"{MapRoot}/5/info/tS", value: "\"tile_other\"");
        Node($"{Tiles}/enH0", children: ["0", "1", "2", "3"]);
        Node($"{Tiles}/bsc", children: ["0"]);
        Node($"{Tiles}/edU", children: ["0"]);
        foreach (var n in new[] { 0, 1, 2, 3 }) Image($"{Tiles}/enH0/{n}", 90, 44, (0, 44));
        Image($"{Tiles}/bsc/0", 90, 60, origin: null);
        Image($"{Tiles}/edU/0", 30, 50, (30, 44));

        var scene = await MapSceneLoader.LoadAsync(Client(), "1.2", 40);

        var ground = scene!.Ground!;
        Assert.Equal(3, scene.Layers.Count);
        Assert.Equal("tile_test", ground.Set);
        Assert.Equal(3, ground.Top.Count); // the first three variants
        Assert.Equal((90, 44, 0, 44), (ground.Top[0].Width, ground.Top[0].Height, ground.Top[0].OriginX, ground.Top[0].OriginY));
        Assert.Equal((0, 0), (ground.Fill[0].OriginX, ground.Fill[0].OriginY));
        Assert.Single(ground.TopCorners);
        Assert.Equal(44, ground.Grass); // these pictures have no alpha: solid from their top
        Assert.Empty(ground.Bottom); // a part the set doesn't have
        Assert.Equal(0, _io.Count($"{Tiles}/enH0/3"));
        Assert.Equal(0, _io.Count($"{MapRoot}/5/info/tS")); // the first set is the one
    }

    [Fact]
    public async Task A_tile_set_that_is_only_black_filler_is_no_ground()
    {
        // tile_wetWood: the black at the sides of the Tree Dungeon maps, whose platforms are objects.
        byte[][] black = [[255, 255, 255, 255], [255, 255, 255, 255]];
        Node($"{MapRoot}/1/info/tS", value: "\"tile_test\"");
        Node($"{Tiles}/enH0", children: ["0"]);
        Node($"{Tiles}/bsc", children: ["0"]);
        Node($"{Tiles}/enH0/0", value: $"\"{Convert.ToBase64String(Rgba(black, 0, colour: ((byte)0, (byte)0, (byte)0)))}\"");
        Image($"{Tiles}/bsc/0", 90, 60, origin: null);

        Assert.Null((await MapSceneLoader.LoadAsync(Client(), "1.2", 40))!.Ground);
        Assert.InRange(PngRows.Brightness(Rgba(black, 0, colour: ((byte)20, (byte)30, (byte)10)))!.Value, 29.9, 30.1); // the brightest of each pixel's channels
        Assert.Null(PngRows.Brightness(Rgba([[0, 0]], 0))); // nothing opaque
    }

    [Fact]
    public void A_ledge_is_its_top_and_bottom_edges_placed_by_their_origins_and_a_block_has_its_inside_and_sides()
    {
        var ledge = MapPlatform.Build(TestGround, 2)!;
        // Top edges above the line, bottom edges under it, the corners 30 outside on both ends.
        Assert.Equal((210, 69, 44, 120), (ledge.Width, ledge.Height, ledge.Line, ledge.Middle));
        Assert.DoesNotContain(ledge.Pieces, p => p.Image == TestGround.Fill[0] || p.Image == TestGround.Left[0]);
        Assert.Equal(TestGround.TopCorners[0], ledge.Pieces[^1].Image); // drawn last, over the edges
        Assert.Equal((180, 0), (ledge.Pieces[^1].X, ledge.Pieces[^1].Y)); // the right one: the only one there is

        var block = MapPlatform.Build(TestGround, 2, rows: 1)!;
        Assert.Equal((230, 129, 44, 120), (block.Width, block.Height, block.Line, block.Middle));
        Assert.Contains(block.Pieces, p => p.Image == TestGround.Fill[0]);

        // On top of the grass: 30 of the top edge's 44 rows above the line are solid.
        Assert.Equal(14, MapPlatform.Build(TestGround with { Grass = 30 }, 2)!.Line);

        Assert.Null(MapPlatform.Build(TestGround, 0));
        Assert.Null(MapPlatform.Build(TestGround with { Top = [] }, 2));
    }

    [Fact]
    public void The_grass_is_solid_from_the_first_row_at_least_half_opaque()
    {
        // 4 wide: two clear rows, one with a single opaque pixel, one half, one whole; written with each of the PNG filters.
        byte[][] alpha = [[0, 0, 0, 0], [0, 0, 0, 0], [255, 0, 0, 0], [0, 255, 255, 0], [255, 255, 255, 255]];
        foreach (var filter in new byte[] { 0, 1, 2, 3, 4 })
            Assert.Equal(3, PngRows.FirstSolidRow(Rgba(alpha, filter)));
        Assert.Equal(4, PngRows.FirstSolidRow(Rgba(alpha, 0), share: 0.9));
        Assert.Null(PngRows.FirstSolidRow(Rgba([[0, 0, 0, 0]], 0)));
        Assert.Null(PngRows.FirstSolidRow([1, 2, 3]));
        Assert.Equal(0, PngRows.FirstSolidRow(Convert.FromBase64String(Png(4, 4)))); // no alpha channel: all of it is solid

        var top = new SceneImage(Rgba(alpha, 0), 4, 5, 0, 5);
        Assert.Equal(2, SceneGround.GrassOf([top])); // the line is under the last row: rows 3 and 4 are solid
    }

    /// <summary>An 8-bit RGBA PNG with these alpha values (grey pixels), each row written with <paramref name="filter"/>.</summary>
    private static byte[] Rgba(byte[][] alpha, byte filter, (byte R, byte G, byte B)? colour = null)
    {
        int width = alpha[0].Length, stride = width * 4;
        var raw = new MemoryStream();
        var previous = new byte[stride];
        foreach (var row in alpha)
        {
            var line = new byte[stride];
            for (var x = 0; x < width; x++)
                (line[x * 4], line[x * 4 + 1], line[x * 4 + 2], line[x * 4 + 3]) =
                    colour is { } c ? (c.R, c.G, c.B, row[x]) : ((byte)(40 * x), (byte)90, (byte)160, row[x]);
            raw.WriteByte(filter);
            for (var x = 0; x < stride; x++)
            {
                int a = x >= 4 ? line[x - 4] : 0, b = previous[x], c = x >= 4 ? previous[x - 4] : 0;
                int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                var predicted = filter switch { 1 => a, 2 => b, 3 => (a + b) / 2, 4 => pa <= pb && pa <= pc ? a : pb <= pc ? b : c, _ => 0 };
                raw.WriteByte((byte)(line[x] - predicted));
            }
            previous = line;
        }
        var packed = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Compress, leaveOpen: true)) z.Write(raw.ToArray());
        var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            png.Write(length);
            png.Write(System.Text.Encoding.ASCII.GetBytes(type));
            png.Write(data);
            png.Write(new byte[4]); // the CRC isn't checked
        }
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), alpha.Length);
        (header[8], header[9]) = (8, 6);
        Chunk("IHDR", header);
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", []);
        return png.ToArray();
    }

    /// <summary>A tile set's pieces, by their sizes and origins only.</summary>
    internal static readonly SceneGround TestGround = new("tile_test", [Tile(90, 44, 0, 44)], [Tile(90, 60, 0, 0)], [Tile(90, 20, 0, 0)],
        [Tile(20, 60, 20, 0)], [Tile(20, 60, 0, 0)], [Tile(30, 50, 30, 44)], [Tile(30, 25, 30, 0)]);

    private static SceneImage Tile(int width, int height, int x, int y) => new([], width, height, x, y);

    [Fact]
    public async Task Asks_only_for_what_the_layout_uses()
    {
        await MapSceneLoader.LoadAsync(Client(), "1.2", 40);

        Assert.Equal(0, _io.Count($"{Map}/0/x"));  // repeats across: its position doesn't matter
        Assert.Equal(0, _io.Count($"{Map}/0/y"));
        Assert.Equal(0, _io.Count($"{Map}/1/cx")); // once: no spacing
        Assert.Equal(0, _io.Count($"{Map}/0/rx"));
        Assert.Equal(0, _io.Count($"{Map}/10/no"));
        Assert.Equal(1, _io.Count($"{Map}/0/cx")); // not there: 0
    }

    [Fact]
    public async Task Once_read_it_comes_from_the_cache_even_what_isnt_there()
    {
        await MapSceneLoader.LoadAsync(Client(), "1.2", 40);
        var asked = _io.Requests.Count;

        var again = await MapSceneLoader.LoadAsync(Client(), "1.2", 40);

        Assert.Equal(3, again!.Layers.Count);
        Assert.Equal(asked, _io.Requests.Count);
    }

    [Fact]
    public async Task What_cant_be_had_now_gives_nothing_and_the_next_try_goes_on_from_the_cache()
    {
        _io.Answers[$"{Map}/1/x"] = (HttpStatusCode.InternalServerError, "");
        Assert.Null(await MapSceneLoader.LoadAsync(Client(), "1.2", 40));

        Field(1, "x", "100");
        var scene = await MapSceneLoader.LoadAsync(Client(), "1.2", 40);

        Assert.Equal(3, scene!.Layers.Count);
        Assert.Equal(1, _io.Count($"{Map}/0/bS"));
        Assert.Equal(2, _io.Count($"{Map}/1/x"));
    }

    [Fact]
    public async Task A_map_without_background_layers_has_an_empty_scene_and_switched_off_nothing_is_asked()
    {
        Assert.Empty((await MapSceneLoader.LoadAsync(Client(), "1.2", 10))!.Layers);

        _settings.Enabled = false;
        var before = _io.Requests.Count;
        Assert.Null(await MapSceneLoader.LoadAsync(Client(), "1.2", 20));
        Assert.Equal(before, _io.Requests.Count);
    }

    [Theory]
    [InlineData("../../../secret")]
    [InlineData("back test")]
    [InlineData("back/test")]
    public async Task A_picture_set_name_that_isnt_a_plain_name_is_never_asked_for(string name)
    {
        Field(1, "bS", System.Text.Json.JsonSerializer.Serialize(name));

        var scene = await MapSceneLoader.LoadAsync(Client(), "1.2", 40);

        Assert.Equal(2, scene!.Layers.Count);
        Assert.DoesNotContain(_io.Requests, r => r.Contains("secret") || r.Contains("back test") || r.Contains("back/test.img"));
    }

    [Fact]
    public async Task Raw_data_paths_are_checked_before_they_become_a_file_or_an_address()
    {
        Assert.True(GameDataClient.IsWzPath("Map/Back/back_grassySoil.img/back/2"));
        Assert.False(GameDataClient.IsWzPath("Map/../Back"));
        Assert.False(GameDataClient.IsWzPath("Map/Back\\x"));
        Assert.False(GameDataClient.IsWzPath(""));
        Assert.False(GameDataClient.IsWzPath(string.Join("/", Enumerable.Repeat("a", GameDataClient.MaxWzDepth + 1))));
        await Assert.ThrowsAsync<ArgumentException>(() => Client().GetWzAsync("1.2", "Map/../../x"));
        await Assert.ThrowsAsync<ArgumentException>(() => Client().GetWzAsync("CBT2", "Map"));
        Assert.Equal("Map/Map/Map1/100000000.img", MapSceneLoader.MapPath(100_000_000));
    }

    [Fact]
    public async Task The_store_loads_it_in_the_background_for_a_map_reading()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;

        Assert.Null(store.SceneFor("Maple Road: Snail Hunting Ground I"));
        await store.IdleAsync();

        Assert.False(store.SceneLoading("Maple Road: Snail Hunting Ground I"));
        Assert.Equal(40, store.SceneFor("Maple Road: Snail Hunting Ground I")!.MapId);
        Assert.Null(store.SceneFor("Nowhere: Not A Map"));
    }

    private const string MushroomTownBack = "/api/wz/MCW/1.2/Map/Map/Map0/000000010.img/back";

    [Fact]
    public async Task A_map_whose_background_is_a_narrow_band_gets_the_background_of_the_nearest_map_that_fills_the_picture()
    {
        // Snail Hunting Ground I's sky now only repeats down (256 wide): a band. Its portals lead nowhere, to itself, to a map
        // without a background, and to Mushroom Town, whose sky repeats both ways.
        Field(0, "type", "2");
        Field(0, "x", "0");
        _io.Answers["/api/MCW/1.2/map/40"] = (HttpStatusCode.OK, """
            {"name":"Snail Hunting Ground I","streetName":"Maple Road","id":40,
             "portals":[{"portalName":"sp","toMap":999999999},{"portalName":"in","toMap":40},{"portalName":"w","toMap":20},{"portalName":"e","toMap":10}]}
            """);
        Node(MushroomTownBack, children: ["0"]);
        Node($"{MushroomTownBack}/0/bS", value: "\"back_test\"");
        Node($"{MushroomTownBack}/0/no", value: "\"0\"");
        Node($"{MushroomTownBack}/0/ani", value: "0");
        Node($"{MushroomTownBack}/0/type", value: "3");
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;

        store.SceneFor("Maple Road: Snail Hunting Ground I");
        await store.IdleAsync();
        var scene = store.SceneFor("Maple Road: Snail Hunting Ground I")!;

        Assert.Equal(40, scene.MapId);
        Assert.Equal(10, scene.LayersFrom);
        var sky = Assert.Single(scene.Layers);
        Assert.Equal(3, sky.Type);
        Assert.Equal(1, _io.Count("/api/wz/MCW/1.2/Map/Map/Map0/000000020.img/back")); // looked at on the way, no background
    }

    [Fact]
    public async Task A_map_whose_background_fills_the_picture_keeps_it_and_nothing_else_is_looked_at()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;

        store.SceneFor("Maple Road: Snail Hunting Ground I");
        await store.IdleAsync();

        Assert.Null(store.SceneFor("Maple Road: Snail Hunting Ground I")!.LayersFrom);
        Assert.Equal(0, _io.Count("/api/MCW/1.2/map/40"));
        Assert.Equal(0, _io.Count(MushroomTownBack));
    }

    [Fact]
    public void How_wide_a_background_fills_is_what_covers_the_middle_without_a_break()
    {
        static SceneLayer Strip(int x, int width) => new(Picture(width, 600, ox: width / 2), 2, x, 0, 0, 0);

        Assert.Equal(0, Scene().FilledWidth());
        Assert.Equal(400, Scene(Strip(0, 400)).FilledWidth());
        Assert.Equal(400, Scene(Strip(0, 400), Strip(300, 100)).FilledWidth());   // one side reaches further: the shorter counts
        Assert.Equal(800, Scene(Strip(0, 400), Strip(300, 200), Strip(-300, 200)).FilledWidth());
        Assert.Equal(400, Scene(Strip(0, 400), Strip(500, 200), Strip(-500, 200)).FilledWidth()); // a gap between: black shows
        Assert.Equal(400, Scene(Strip(0, 400), new SceneLayer(Picture(100, 100), 1, 0, 0, 300, 0)).FilledWidth()); // clouds far apart
        Assert.Equal(int.MaxValue, Scene(Strip(0, 400), new SceneLayer(Picture(100, 100), 3, 0, 0, 0, 0)).FilledWidth());
        Assert.Equal(int.MaxValue, Scene(new SceneLayer(Picture(100, 100), 1, 0, 0, 90, 0)).FilledWidth()); // overlapping repeats
    }

    // ── Laying it out ──────────────────────────────────────────────────────────────────────────────────────

    private static SceneImage Picture(int width, int height, int ox = 0, int oy = 0) => new([], width, height, ox, oy);

    private static MapScene Scene(params SceneLayer[] layers) => new(1, layers);

    /// <summary>Ground across the bottom of the view, so nothing has to move down.</summary>
    private static readonly SceneLayer Ground = new(new SceneImage([], 64, 400, 0, 0), 1, 0, 0, 0, 0);

    [Fact]
    public void A_picture_placed_at_the_origin_is_in_the_middle_of_the_view()
    {
        var hill = Picture(300, 100, 150, 100);

        var view = MapSceneLayout.Place(Scene(new SceneLayer(hill, 0, 0, 0, 0, 0), Ground), 1200, 768);

        Assert.Equal((1200, 768), (view.Width, view.Height));
        Assert.Equal(new ScenePiece(hill, 600 - 150, 384 - 100), Assert.Single(view.Pieces, p => p.Image == hill));
    }

    [Fact]
    public void The_view_is_as_tall_as_the_game_screen_and_has_the_pictures_shape()
    {
        var view = MapSceneLayout.Place(Scene(), 1200, 600);
        Assert.Equal((1536, MapSceneLayout.ViewHeight), (view.Width, view.Height));
        view = MapSceneLayout.Place(Scene(), 1200, 1536);
        Assert.Equal((600, MapSceneLayout.ViewHeight), (view.Width, view.Height));
    }

    [Fact]
    public void A_layer_repeated_across_covers_the_width_at_its_spacing()
    {
        var strip = Picture(200, 80);

        var pieces = MapSceneLayout.Place(Scene(new SceneLayer(strip, 1, 0, 100, 600, 0), Ground), 1200, 768).Pieces.Where(p => p.Image == strip).ToList();

        Assert.All(pieces, p => Assert.Equal(384 + 100, p.Y));
        var xs = pieces.Select(p => p.X).ToList();
        Assert.Equal([0, 600], xs); // one from the middle, one 600 px before it
        Assert.All(xs.Zip(xs.Skip(1)), pair => Assert.Equal(600, pair.Second - pair.First));
    }

    [Fact]
    public void A_sky_repeated_both_ways_covers_the_whole_view()
    {
        var sky = Picture(256, 256, 128, 128);

        var view = MapSceneLayout.Place(Scene(new SceneLayer(sky, 3, 0, 0, 0, 0)), 1000, 768);

        Assert.True(view.Pieces.Min(p => p.X) <= 0 && view.Pieces.Max(p => p.X + 256) >= view.Width);
        Assert.True(view.Pieces.Min(p => p.Y) <= 0 && view.Pieces.Max(p => p.Y + 256) >= view.Height);
        Assert.Equal(view.Pieces.Count, view.Pieces.Distinct().Count());
    }

    [Fact]
    public void Scenery_that_ends_above_the_bottom_is_moved_down_to_it_and_the_sky_with_it()
    {
        var sky = Picture(256, 256);
        var ground = Picture(400, 100); // origin at its top left: placed at y 0 it ends 100 below the middle of the view

        var view = MapSceneLayout.Place(Scene(new SceneLayer(sky, 3, 0, 0, 0, 0), new SceneLayer(ground, 1, 0, 0, 0, 0)), 1200, 768);

        var groundPieces = view.Pieces.Where(p => p.Image == ground).ToList();
        Assert.All(groundPieces, p => Assert.Equal(768 - 100, p.Y));
        Assert.True(view.Pieces.Where(p => p.Image == sky).Min(p => p.Y) <= 0);

        // Low enough already, or a sky alone: nothing moves.
        var low = MapSceneLayout.Place(Scene(new SceneLayer(ground, 1, 0, 300, 0, 0)), 1200, 768);
        Assert.All(low.Pieces, p => Assert.Equal(384 + 300, p.Y));
        var skyOnly = MapSceneLayout.Place(Scene(new SceneLayer(sky, 3, 0, 0, 0, 0)), 1200, 768);
        Assert.Equal(384 - 2 * 256, skyOnly.Pieces.Min(p => p.Y));
    }

    [Fact]
    public void Only_scenery_across_the_whole_width_decides_how_far_it_moves_down()
    {
        // West Domain of Perion: cloud bands end high, one narrow rock reaches almost to the bottom.
        var band = Picture(900, 100);
        var rock = Picture(268, 494, 134, 247);

        var view = MapSceneLayout.Place(Scene(new SceneLayer(band, 4, 0, 0, 0, 0), new SceneLayer(rock, 0, 0, 114, 0, 0)), 1200, 768);

        Assert.All(view.Pieces.Where(p => p.Image == band), p => Assert.Equal(768 - 100, p.Y));

        // Repeats with room between them don't cover the width either.
        var spaced = MapSceneLayout.Place(Scene(new SceneLayer(band, 1, 0, 0, 0, 0), new SceneLayer(Picture(50, 600), 1, 0, 0, 400, 0)), 1200, 768);
        Assert.All(spaced.Pieces.Where(p => p.Image == band), p => Assert.Equal(768 - 100, p.Y));
    }

    /// <summary>A view of <paramref name="rows"/> rows, 40 wide: row r has blue r and is opaque below <paramref name="solid"/>, open after.</summary>
    private static byte[] View(int rows, int solid)
    {
        var pixels = new byte[40 * 4 * rows];
        for (var r = 0; r < rows; r++)
        for (var x = 0; x < 40; x++)
        {
            pixels[(r * 40 + x) * 4] = (byte)r;
            pixels[(r * 40 + x) * 4 + 3] = r < solid ? (byte)255 : (byte)0;
        }
        return pixels;
    }

    private static byte Blue(byte[] pixels, int row) => pixels[row * 40 * 4];

    [Fact]
    public void Open_rows_at_the_bottom_are_filled_with_the_scenery_above_them_mirrored()
    {
        var pixels = View(10, solid: 7);
        pixels[(3 * 40 + 5) * 4 + 3] = 0; // one see-through pixel doesn't open a row

        Assert.Equal(3, MapSceneLayout.FillBottom(pixels, 40, 10));

        Assert.Equal([6, 5, 4], new[] { Blue(pixels, 7), Blue(pixels, 8), Blue(pixels, 9) });
        Assert.Equal(255, pixels[(9 * 40 + 39) * 4 + 3]);
    }

    [Fact]
    public void A_sky_behind_scenery_that_fades_out_doesnt_count_as_scenery()
    {
        var pixels = View(10, solid: 10); // the sky makes every row opaque
        var cover = View(10, solid: 8);   // without it, the last two rows are open

        Assert.Equal(2, MapSceneLayout.FillBottom(pixels, 40, 10, cover));
        Assert.Equal([7, 6], new[] { Blue(pixels, 8), Blue(pixels, 9) });

        var sky = new SceneLayer(Picture(256, 256), 3, 0, 0, 0, 0);
        var view = MapSceneLayout.Place(Scene(sky, Ground), 1200, 768);
        Assert.All(view.Pieces, p => Assert.Equal(p.Image == sky.Image, p.Backdrop));
    }

    [Fact]
    public void A_full_view_or_one_mostly_open_is_left_as_it_is()
    {
        var full = View(10, solid: 10);
        Assert.Equal(0, MapSceneLayout.FillBottom(full, 40, 10));
        Assert.Equal(View(10, solid: 10), full);

        var mostlyOpen = View(10, solid: 4);
        Assert.Equal(0, MapSceneLayout.FillBottom(mostlyOpen, 40, 10));
        Assert.Equal(View(10, solid: 4), mostlyOpen);
    }

    [Fact]
    public void Pictures_outside_the_view_are_left_out_and_a_tiny_repeat_is_capped()
    {
        var far = MapSceneLayout.Place(Scene(new SceneLayer(Picture(100, 100), 0, 5000, 0, 0, 0)), 1200, 768);
        Assert.Empty(far.Pieces);

        var dots = MapSceneLayout.Place(Scene(new SceneLayer(Picture(1, 1), 3, 0, 0, 0, 0)), 1200, 768);
        Assert.Equal(MapSceneLayout.MaxPieces, dots.Pieces.Count);
    }

    // ── On the picture ─────────────────────────────────────────────────────────────────────────────────────

    private static readonly MapScene Hills = new(40, [new SceneLayer(new SceneImage([], 300, 100, 0, 0), 0, 0, 0, 0, 0)]);

    private static SessionRecord Session() => new()
    {
        Started = new DateTimeOffset(2026, 12, 20, 23, 17, 42, TimeSpan.Zero), PlayMinutes = 30, Map = "Maple Road: Snail Hunting Ground I",
        ExpGained = 1_000, ExpPerHour = 2_000, Level = 8,
        ByMap = [new SessionMapRecord { Map = "Maple Road: Snail Hunting Ground I", Level = 8, PlayMinutes = 12, ExpGained = 900 },
            new SessionMapRecord { Map = "Maple Road: Mushroom Town", Level = 8, PlayMinutes = 18, ExpGained = 100 }],
    };

    private static PictureItems Items(Func<string, MapScene?> scene) => new(new PriceBook(), new ProfitSettings(), _ => null, Scene: scene);

    [Fact]
    public void With_the_map_the_picture_is_drawn_over_the_scenery_of_the_map_with_the_most_exp()
    {
        var asked = new List<string>();
        var c = SessionPictureContent.From(new PictureSession(Session()), Items(m => { asked.Add(m); return Hills; }), new SessionPictureSettings(), TimeZoneInfo.Utc);

        Assert.Equal(["Maple Road: Snail Hunting Ground I"], asked); // not the one played longest
        Assert.Same(Hills, c.Scene);
        Assert.Same(Hills, SessionPictureLayout.Build(c, (t, s, _) => t.Length * s * 0.3).Scene);
    }

    [Fact]
    public void Without_the_map_there_is_no_scenery_and_it_isnt_even_asked_for()
    {
        var asked = 0;
        var items = Items(_ => { asked++; return Hills; });

        var c = SessionPictureContent.From(new PictureSession(Session()), items, new SessionPictureSettings { Map = false }, TimeZoneInfo.Utc);
        SessionPictureContent.Available(new PictureSession(Session()), items);

        Assert.Null(c.Scene);
        Assert.Equal(0, asked);
    }

    [Fact]
    public void Scenery_still_on_its_way_or_without_layers_leaves_the_plain_background()
    {
        var show = new SessionPictureSettings();
        Assert.Null(SessionPictureContent.From(new PictureSession(Session()), Items(_ => null), show, TimeZoneInfo.Utc).Scene);
        Assert.Null(SessionPictureContent.From(new PictureSession(Session()), Items(_ => new MapScene(40, [])), show, TimeZoneInfo.Utc).Scene);
        Assert.Null(SessionPictureContent.From(new PictureSession(Session() with { ByMap = [], Map = null }), Items(_ => Hills), show, TimeZoneInfo.Utc).Scene);
    }
}
