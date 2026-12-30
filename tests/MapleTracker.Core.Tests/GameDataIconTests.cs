using System.Net;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Network;

namespace MapleTracker.Core.Tests;

/// <summary>Monster and item icons (for the shared-data website): fetched once, paced like the rest, cached on disk.</summary>
public sealed class GameDataIconTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "mt-icons-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _paths = [];
    private readonly Dictionary<string, (HttpStatusCode Code, byte[] Body)> _answers = new();
    private readonly GatedHttpClient _http;

    public GameDataIconTests()
    {
        _http = new GatedHttpClient(new FakeHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            lock (_paths) _paths.Add(path);
            return _answers.TryGetValue(path, out var a)
                ? new HttpResponseMessage(a.Code) { Content = new ByteArrayContent(a.Body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
        }));
    }

    public void Dispose()
    {
        _http.Dispose();
        if (Directory.Exists(_cache)) Directory.Delete(_cache, recursive: true);
    }

    private GameDataClient Client(bool enabled = true) =>
        new(new GameDataSettings { Enabled = enabled }, _http, _cache, gap: TimeSpan.Zero);

    [Fact]
    public async Task An_icon_is_fetched_once_and_then_read_from_the_cache()
    {
        _answers["/api/MCW/1.2/mob/2/icon"] = (HttpStatusCode.OK, Png);
        Assert.Equal(Png, await Client().GetIconAsync("1.2", "mob", 2));
        Assert.Equal(Png, await Client(enabled: false).GetIconAsync("1.2", "mob", 2));
        Assert.Equal(Png, await Client().GetIconAsync("1.2", "mob", 2));
        Assert.Single(_paths);
        Assert.True(File.Exists(Path.Combine(_cache, "MCW", "1.2", "mob", "icon", "2.png")));
    }

    [Fact]
    public async Task No_icon_or_not_a_png_gives_null_and_caches_nothing()
    {
        _answers["/api/MCW/1.2/item/4000001/icon"] = (HttpStatusCode.OK, "{\"error\":1}"u8.ToArray());
        var client = Client();
        Assert.Null(await client.GetIconAsync("1.2", "item", 4000001));
        Assert.Null(await client.GetIconAsync("1.2", "item", 4000002)); // 404
        Assert.Null(await client.GetIconAsync("1.2", "item", 4000002)); // remembered as missing
        Assert.Equal(2, _paths.Count);
        Assert.False(Directory.Exists(Path.Combine(_cache, "MCW", "1.2", "item", "icon")) &&
                     Directory.EnumerateFiles(Path.Combine(_cache, "MCW", "1.2", "item", "icon")).Any());
    }

    [Fact]
    public async Task Switched_off_it_asks_nothing_and_only_known_kinds_are_allowed()
    {
        Assert.Null(await Client(enabled: false).GetIconAsync("1.2", "mob", 3));
        Assert.Empty(_paths);
        await Assert.ThrowsAsync<ArgumentException>(() => Client().GetIconAsync("1.2", "map", 3));
        await Assert.ThrowsAsync<ArgumentException>(() => Client().GetIconAsync("CBT2", "mob", 3));
    }
}
