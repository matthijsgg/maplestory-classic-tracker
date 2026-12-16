using System.Net;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Network;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Tests;

/// <summary>A fake maplestory.io: answers by path, counts requests. Shapes as the real API gave them on 2026-12-04.</summary>
internal sealed class FakeMapleIo : IDisposable
{
    public readonly Dictionary<string, (HttpStatusCode Code, string Body)> Answers = new()
    {
        ["/api/wz"] = (HttpStatusCode.OK, """
            [{"isReady":true,"hasImages":true,"mapleVersionId":"27","region":"EMS"},
             {"isReady":true,"hasImages":true,"mapleVersionId":"1","region":"MCW"},
             {"isReady":true,"hasImages":true,"mapleVersionId":"CBT2","region":"MCW"},
             {"isReady":true,"hasImages":true,"mapleVersionId":"1.2","region":"MCW"}]
            """),
        ["/api/MCW/1.2/mob"] = (HttpStatusCode.OK, """
            [{"id":2,"name":"Snail","level":1,"isBoss":false,"names":{"en":"Snail"}},
             {"id":3,"name":"Blue Snail","level":2,"isBoss":false},
             {"id":5,"name":"Shroom","level":2,"isBoss":false}]
            """),
        ["/api/MCW/1.2/item"] = (HttpStatusCode.OK, """
            [{"id":2000000,"name":"Red Potion","isCash":false,"typeInfo":{"overallCategory":"Use","category":"Consumable","subCategory":"Potion"}},
             {"id":2000007,"name":"Red Potion","isCash":false,"typeInfo":{"overallCategory":"Use","category":"Consumable","subCategory":"Potion"}},
             {"id":2022000,"name":"Pure Water","isCash":false,"typeInfo":{"overallCategory":"Use","category":"Consumable","subCategory":"Consumable"}},
             {"id":2060000,"name":"Arrow for Bow","isCash":false,"typeInfo":{"overallCategory":"Use","category":"Projectile","subCategory":"Arrow"}},
             {"id":4000001,"name":"Snail Shell","isCash":false,"typeInfo":{"overallCategory":"Etc","category":"Other","subCategory":"Monster Drop"}},
             {"id":4000002,"name":"Blue Snail Shell","isCash":false,"typeInfo":{"overallCategory":"Etc","category":"Other","subCategory":"Monster Drop"}},
             {"id":1017000,"name":"Battle Scar","isCash":true,"typeInfo":{"overallCategory":"Equip","category":"Accessory","subCategory":"Face Accessory"}}]
            """),
        ["/api/MCW/1.2/map"] = (HttpStatusCode.OK, """
            [{"name":"Snail Hunting Ground I","streetName":"Maple Road","id":40},
             {"name":"Mushroom Town","streetName":"Maple Road","id":10},
             {"name":"Mushroom Town","streetName":"Maple Road","id":20},
             {"name":"Mushroom Town","streetName":"Rainbow Street","id":30}]
            """),
        ["/api/MCW/1.2/map/40"] = (HttpStatusCode.OK, """
            {"name":"Snail Hunting Ground I","streetName":"Maple Road","id":40,"isTown":false,
             "mobs":[{"id":2,"name":"Snail","link":"/mob/2"},{"id":2,"name":"Snail"},{"id":3,"name":"Blue Snail"}],
             "npcs":[{"id":8,"name":"Robin"}]}
            """),
        ["/api/MCW/1.2/map/10"] = (HttpStatusCode.OK, """{"name":"Mushroom Town","streetName":"Maple Road","id":10,"mobs":[{"id":2,"name":"Snail"}]}"""),
        ["/api/MCW/1.2/map/20"] = (HttpStatusCode.OK, """{"name":"Mushroom Town","streetName":"Maple Road","id":20,"mobs":[{"id":5,"name":"Shroom"},{"id":2,"name":"Snail"}]}"""),
        ["/api/MCW/1.2/map/30"] = (HttpStatusCode.OK, """{"name":"Mushroom Town","streetName":"Rainbow Street","id":30,"mobs":[{"id":3,"name":"Blue Snail"}]}"""),
        ["/api/MCW/1.2/mob/5"] = (HttpStatusCode.OK, """{"id":5,"meta":{"level":2,"maxHP":80,"exp":5},"name":"Shroom","foundAt":[]}"""),
        ["/api/MCW/1.2/mob/2"] = (HttpStatusCode.OK, """{"id":2,"meta":{"level":1,"maxHP":45,"exp":2},"name":"Snail","foundAt":[]}"""),
        ["/api/MCW/1.2/mob/3"] = (HttpStatusCode.OK, """{"id":3,"meta":{"level":2,"maxHP":65,"exp":4},"name":"Blue Snail","foundAt":[]}"""),
        ["/api/MCW/1.2/item/2000000"] = (HttpStatusCode.OK, """
            {"id":2000000,"description":{"id":2000000,"name":"Red Potion"},
             "metaInfo":{"only":false,"cash":false,"icon":"iVBORw0KGgo=","price":5,"consumeSpec":{"hp":100}},
             "typeInfo":{"overallCategory":"Use","category":"Consumable","subCategory":"Potion"}}
            """),
        ["/api/MCW/1.2/item/4000001"] = (HttpStatusCode.OK, """
            {"id":4000001,"description":{"name":"Snail Shell"},"metaInfo":{"price":1,"slotMax":200}}
            """),
    };

    public readonly List<string> Requests = [];
    private readonly FakeHandler _handler;

    public FakeMapleIo()
    {
        _handler = new FakeHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            lock (Requests) Requests.Add(path);
            return Answers.TryGetValue(path, out var a)
                ? new HttpResponseMessage(a.Code) { Content = new StringContent(a.Body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":"Nothing was found"}""") };
        });
        Http = new GatedHttpClient(_handler);
    }

    public GatedHttpClient Http { get; }
    public HttpRequestMessage LastRequest => _handler.Requests[^1];

    public int Count(string path)
    {
        lock (Requests) return Requests.Count(r => r == path);
    }

    public void Dispose() => Http.Dispose();
}

public sealed class GameDataTests : IDisposable
{
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "mt-gamedata-" + Guid.NewGuid().ToString("N"));
    private readonly FakeMapleIo _io = new();
    private readonly GameDataSettings _settings = new();

    public void Dispose()
    {
        _io.Dispose();
        if (Directory.Exists(_cache)) Directory.Delete(_cache, recursive: true);
    }

    private GameDataClient Client() => new(_settings, _io.Http, _cache, gap: TimeSpan.Zero);

    // ── Step 1: network access ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Maplestory_io_is_allowed_over_https_only_and_its_subdomains_are_not()
    {
        Assert.True(AllowedHosts.IsAllowed(new Uri("https://maplestory.io/api/wz")));
        Assert.False(AllowedHosts.IsAllowed(new Uri("http://maplestory.io/api/wz")));
        Assert.False(AllowedHosts.IsAllowed(new Uri("https://api.maplestory.io/api/wz")));
        Assert.False(AllowedHosts.IsAllowed(new Uri("https://maplestory.io.evil.example/api/wz")));
    }

    [Fact]
    public async Task Requests_ask_for_json_and_carry_no_email_address()
    {
        var client = Client();
        await client.PickVersionAsync();
        var request = _io.LastRequest;
        Assert.Equal("application/json", request.Headers.Accept.Single().MediaType);
        var agent = string.Join(" ", request.Headers.GetValues("User-Agent"));
        Assert.Equal($"{AppInfo.Name}/{AppInfo.Version} (+{AppInfo.ProjectUrl})", agent);
        Assert.DoesNotContain("@", agent);
    }

    [Fact]
    public async Task Switched_off_it_sends_nothing_but_still_uses_the_cache()
    {
        await Client().GetAsync("1.2", "mob");
        _settings.Enabled = false;
        var client = Client();
        Assert.NotNull(await client.GetAsync("1.2", "mob"));
        Assert.Null(await client.GetAsync("1.2", "item"));
        Assert.Equal(GameDataStatus.Off, client.Status);
        Assert.Single(_io.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_429_or_403_stops_every_request_and_the_cache_is_still_served(HttpStatusCode code)
    {
        var client = Client();
        await client.GetAsync("1.2", "mob");
        _io.Answers["/api/MCW/1.2/item"] = (code, "");
        Assert.Null(await client.GetAsync("1.2", "item"));
        Assert.Equal(GameDataStatus.Blocked, client.Status);
        Assert.Equal((int)code, client.BlockedStatusCode);

        Assert.Null(await client.GetAsync("1.2", "map"));
        Assert.NotNull(await client.GetAsync("1.2", "mob"));
        Assert.Equal(2, _io.Requests.Count);
    }

    // ── Step 2: the build ──────────────────────────────────────────────────────────────────────────────────

    private static WzVersion V(string id, bool ready = true, string region = "MCW") => new(region, id, ready, true);

    [Fact]
    public void Picks_the_newest_ready_release_build_of_classic_world()
    {
        Assert.Equal("1.2", GameDataVersion.Pick([V("1"), V("CBT2"), V("1.2"), V("95", region: "GMS")]));
        Assert.Equal("1.10", GameDataVersion.Pick([V("1"), V("CBT2"), V("1.2"), V("1.10"), V("1.9")]));
        Assert.Equal("1.2", GameDataVersion.Pick([V("1"), V("1.2"), V("1.3", ready: false)]));
        Assert.Null(GameDataVersion.Pick([V("CBT2"), V("CBT3")]));
        Assert.False(GameDataVersion.IsRelease("../1.2"));
    }

    [Fact]
    public async Task The_build_is_saved_and_used_when_the_list_cannot_be_had()
    {
        var (version, changed) = await Client().PickVersionAsync();
        Assert.Equal("1.2", version);
        Assert.False(changed);
        Assert.Equal("1.2", _settings.Version);
        Assert.NotNull(_settings.VersionCheckedAt);

        _io.Answers["/api/wz"] = (HttpStatusCode.InternalServerError, "");
        Assert.Equal("1.2", (await Client().PickVersionAsync()).Version);

        _settings.Enabled = false;
        Assert.Equal("1.2", (await Client().PickVersionAsync()).Version);
    }

    [Fact]
    public async Task Nothing_saved_and_no_list_means_no_game_data()
    {
        _io.Answers["/api/wz"] = (HttpStatusCode.InternalServerError, "");
        Assert.Null((await Client().PickVersionAsync()).Version);
    }

    [Fact]
    public async Task A_new_build_is_reported_as_a_change()
    {
        _settings.Version = "1";
        var (version, changed) = await Client().PickVersionAsync();
        Assert.Equal("1.2", version);
        Assert.True(changed);
    }

    // ── Step 3: client and cache ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Lists_load_once_and_come_from_the_disk_cache_after()
    {
        var store = await GameDataStore.LoadAsync(Client(), "1.2");
        Assert.NotNull(store);
        Assert.Equal(3, store.Mobs.Count);
        Assert.Equal(7, store.Items.Count);
        Assert.Equal(4, store.Maps.Count);
        Assert.True(File.Exists(Path.Combine(_cache, "MCW", "1.2", "item.json")));

        var again = await GameDataStore.LoadAsync(Client(), "1.2");
        Assert.Equal(7, again!.Items.Count);
        Assert.Equal(1, _io.Count("/api/MCW/1.2/item"));
    }

    [Fact]
    public async Task Details_are_fetched_once_in_the_background_and_cached_on_disk()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;
        var updated = 0;
        store.Updated += () => Interlocked.Increment(ref updated);
        Assert.Null(store.NpcSellPrice("Snail Shell")); // asked for now
        await store.IdleAsync();
        Assert.Equal(1, store.NpcSellPrice("Snail Shell"));
        Assert.Equal(1, updated);

        var fresh = (await GameDataStore.LoadAsync(Client(), "1.2"))!;
        Assert.Equal(1, fresh.NpcSellPrice("Snail Shell")); // from disk, right away
        Assert.Equal(1, _io.Count("/api/MCW/1.2/item/4000001"));
    }

    [Fact]
    public async Task A_new_build_gets_its_own_folder_and_the_old_one_goes()
    {
        foreach (var path in new[] { "mob", "item", "map" })
            _io.Answers[$"/api/MCW/1.3/{path}"] = _io.Answers[$"/api/MCW/1.2/{path}"];
        await GameDataStore.LoadAsync(Client(), "1.2");
        await GameDataStore.LoadAsync(Client(), "1.3");
        Assert.True(Directory.Exists(Path.Combine(_cache, "MCW", "1.3")));
        Assert.False(Directory.Exists(Path.Combine(_cache, "MCW", "1.2")));
    }

    [Fact]
    public async Task Item_names_categories_and_details_are_read()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;
        Assert.Equal(2000000, store.Item("red potion")!.Id); // two Red Potions: the lowest id
        Assert.True(store.IsConsumable("Red Potion"));
        Assert.True(store.IsConsumable("Pure Water"));
        Assert.False(store.IsConsumable("Arrow for Bow"));
        Assert.False(store.IsConsumable("Snail Shell"));
        Assert.DoesNotContain("Battle Scar", store.DropNames); // cash
        Assert.Contains("Snail Shell", store.DropNames);

        store.ItemDetail(2000000);
        await store.IdleAsync();
        var potion = store.ItemDetail(2000000)!;
        Assert.Equal(5, potion.NpcSellPrice);
        Assert.Equal(100, potion.Consume!.Hp);
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }, potion.Icon);
    }

    [Fact]
    public void Consume_specs_map_percentages_stats_and_buff_time()
    {
        var elixir = GameDataJson.Item("""{"id":2000004,"metaInfo":{"price":500,"consumeSpec":{"hpR":35,"mpR":35}}}""")!;
        Assert.Equal((35, 35), (elixir.Consume!.HpPercent, elixir.Consume.MpPercent));
        var blood = GameDataJson.Item("""{"id":2022008,"metaInfo":{"price":300,"consumeSpec":{"pad":12,"time":300000}}}""")!;
        Assert.Equal(12, blood.Consume!.Stats["pad"]);
        Assert.Equal(300000, blood.Consume.TimeMs);
        Assert.Null(GameDataJson.Item("not json"));
    }

    // ── Step 4: monsters on the map ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_map_gives_its_monsters_with_their_exp()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;
        const string map = "Maple Road: Snail Hunting Ground I";
        Assert.Null(store.MobsOnMap(map)); // map details asked for
        await store.IdleAsync();
        Assert.Null(store.MobsOnMap(map)); // its monsters asked for
        await store.IdleAsync();
        Assert.Equal([new MobInfo("Snail", 2), new MobInfo("Blue Snail", 4)], store.MobsOnMap(map));
        Assert.Equal(store.MobsOnMap(map), store.MobsOnMap("Snail Hunting Groundl")); // OCR reading, no region, unique name
    }

    [Fact]
    public async Task Repeated_map_names_need_the_region()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;
        Assert.Empty(store.FindMaps("Mushroom Town"));
        Assert.Equal([10, 20], store.FindMaps("Maple Road: Mushroom Town").Select(m => m.Id));
        Assert.Equal([30], store.FindMaps("Rainbow Street: Mushroom Town").Select(m => m.Id));
        Assert.Empty(store.FindMaps("Victoria Road: Henesys"));
    }

    [Fact]
    public async Task A_name_of_several_maps_gives_all_their_monsters_each_with_its_maps()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;
        Assert.Equal([10, 20, 30], store.CandidateMaps("Mushroom Town").Select(m => m.Id)); // no region: the kills tell which
        Assert.Null(store.MobsOnMap("Mushroom Town"));
        await store.IdleAsync();
        Assert.Null(store.MobsOnMap("Mushroom Town"));
        await store.IdleAsync();
        var mobs = store.MobsOnMap("Mushroom Town")!;
        Assert.Equal([new MobInfo("Snail", 2), new MobInfo("Blue Snail", 4), new MobInfo("Shroom", 5)], mobs);
        Assert.Equal([[10, 20], [30], [20]], mobs.Select(m => m.Maps.ToArray()));
        // With the region, only that region's maps.
        Assert.Equal([new MobInfo("Snail", 2), new MobInfo("Shroom", 5)], store.MobsOnMap("Maple Road: Mushroom Town"));
    }

    [Fact]
    public async Task A_reading_too_garbled_to_look_up_finds_its_monsters_by_its_corrected_name()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;
        Assert.Equal([40], store.CandidateMaps("M aple Rnad: Snail Huntinq Groundl").Select(m => m.Id));
    }

    [Fact]
    public async Task Misread_map_names_get_the_game_datas_spelling()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;
        Assert.Equal("Maple Road: Snail Hunting Ground I", store.CorrectMapName("M aple Rnad: Snail Hunting Groundl"));
        Assert.Equal("Snail Hunting Ground I", store.CorrectMapName("Snail Huntinq Ground I")); // no region read: none added
        Assert.Equal("Rainbow Street: Mushroom Town", store.CorrectMapName("Rainbovv Stret: Mushroom Town"));
        Assert.Equal("Mushroom Town", store.CorrectMapName("Mushroom Tovn")); // two regions, one spelling
        Assert.Equal("Maple Road: Snail Hunting Ground I", store.CorrectMapName("Xqzzy: Snail Hunting Ground I")); // one region has it
        Assert.Null(store.CorrectMapName("Xqzzy: Mushroom Town")); // two regions have it
        Assert.Null(store.CorrectMapName("Victoria Road: Henesys"));
        Assert.Null(store.CorrectMapName("Maple Road: Mushroom Village")); // too far off
    }

    [Fact]
    public async Task The_session_keeps_the_corrected_map_name_and_its_monsters()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;
        var s = new TrackerSession(new Pricing.PriceBook());
        s.FeedMapName("Maple Rnad: Snail Hunting Groundl"); // read before the game data was there
        Assert.Equal("Maple Rnad: Snail Hunting Groundl", s.MapName);
        s.CorrectMapName = store.CorrectMapName;
        s.FeedMapName("Maple Rnad: Snail Hunting Groundl");
        Assert.Equal("Maple Road: Snail Hunting Ground I", s.MapName);
        s.FeedMapName("Mapie Road: Snail Hunting Ground I");
        Assert.Equal("Maple Road: Snail Hunting Ground I", s.MapName);
    }

    [Fact]
    public async Task A_kill_of_one_monsters_exact_exp_gets_its_name()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Snapshots.T0);
        var s = new TrackerSession(new Pricing.PriceBook(), time: time) { MobsForMap = store.MobsOnMap };
        s.FeedMapName("Maple Road: Snail Hunting Ground I");
        s.FeedPickupLog(["You received EXP (+4)"]);
        s.Snapshot();
        await store.IdleAsync();
        s.Snapshot();
        await store.IdleAsync();
        var line = Assert.Single(s.Snapshot().Kills!.Lines);
        Assert.Equal("Blue Snail", line.Mob);
    }

    // ── Step 5: NPC prices and item names ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_unpriced_item_gets_the_game_datas_npc_price_and_a_typed_price_wins()
    {
        var store = (await GameDataStore.LoadAsync(Client(), "1.2"))!;
        var prices = new Pricing.PriceBook { GameData = store };
        prices.Get("Snail Shell");
        await store.IdleAsync();
        var price = prices.Get("Snail Shell")!;
        Assert.Equal(1, price.NpcSellPrice);
        Assert.Equal(Pricing.PriceSource.GameData, price.Source);

        prices.Set(new Pricing.ItemPrice("Snail Shell", 3, null, null, Pricing.PriceSource.Manual));
        Assert.Equal(3, prices.Get("Snail Shell")!.NpcSellPrice);
        prices.Set(new Pricing.ItemPrice("Snail Shell", null, 7, null, Pricing.PriceSource.Manual));
        Assert.Equal((1L, 7L), (prices.Get("Snail Shell")!.NpcSellPrice!.Value, prices.Get("Snail Shell")!.NpcBuyPrice!.Value));
    }

    [Fact]
    public void Misread_and_cut_off_names_snap_to_items_that_can_drop()
    {
        GameItem Etc(int id, string name) => new(id, name, "Etc", "Other", "Monster Drop", false);
        var store = GameDataStore.For(Client(), "1.2", [],
        [
            Etc(4000006, "Squishy Liquid"), Etc(4000013, "Green Mushroom Cap"), Etc(4000001, "Snail Shell"),
            new GameItem(1072128, "Squishy Shoes", "Equip", "Armor", "Shoes", false),
            new GameItem(1007499, "Green Mushroom Hat", "Equip", "Accessory", "Face Accessory", true),
        ], []);
        var prices = new Pricing.PriceBook { GameData = store };
        Assert.Equal("Squishy Liquid", Parsing.ItemNameMatcher.Snap("Sguis?y Liquid", prices.Names));
        Assert.Equal("Green Mushroom Cap", Parsing.ItemNameMatcher.Snap("Green Mushroo...", prices.Names));
    }
}
