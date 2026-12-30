using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MapleTracker.App;
using MapleTracker.Core.Characters;
using MapleTracker.Core.CozyMarkets;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Network;
using MapleTracker.Core.Party;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Sharing.Pool;
using MapleTracker.Core.Sharing.Totals;
using MapleTracker.Core.Tracking;
using MapleTracker.Core.Updates;
using MapleTracker.Vision.Readers;

namespace MapleTracker.UiShots;

/// <summary>How sharing stands in a scenario.</summary>
internal enum Sharing
{
    /// <summary>No host: every Release build until the server is live.</summary>
    Unavailable,
    Off,
    On,
}

/// <summary>
/// Everything the main window needs, made up: invented characters ("Testchar", a Fighter, and "Altchar", job not read), sessions
/// with drop stretches and map lines, everyone's totals answered by a fake network, and a sharing queue. Lives in its own folder
/// under the harness's scratch folder; never the player's data.
/// </summary>
internal sealed class FakeWorld
{
    public const string Host = "mapletracker.example.workers.dev";
    public const string Build = "3.1";
    public const string Map = "Ant Tunnel I";
    private const string Lost = "Hidden Street: Lujj'"; // a misread no map has: left out of uploads

    public static readonly DateTimeOffset Now = DateTimeOffset.Now;

    public AppSettings Settings { get; } = new();
    public CharacterBook Characters { get; }
    public CharacterLevel Level { get; }
    public PoolSharing Pool { get; }
    public SharedTotals Shared { get; }
    public TrackerSession Session { get; }
    public IReadOnlyList<SessionRecord> Sessions { get; }
    public GameMapNames MapNames { get; } = new(Build, [new(105070001, Map, "Dungeon"), new(105040300, "Excavation Site I", "Dungeon")]);
    public SettingsHost Host_ { get; }

    public FakeWorld(string folder, Sharing sharing)
    {
        Directory.CreateDirectory(folder);
        Characters = new CharacterBook(StatusName.Same, Path.Combine(folder, "characters"));
        var alt = Characters.Seen("fp-altchar", "Altchar", Now.AddDays(-2));
        var me = Characters.Seen("fp-testchar", "Testchar", Now.AddMinutes(-5));
        Characters.JobRead("fp-testchar", "fighter");
        Characters.JobRead("fp-testchar", "fighter"); // twice: taken
        _ = alt;

        Level = new CharacterLevel(Settings.Character);
        Level.Set(42);
        var prices = new PriceBook();
        Session = new TrackerSession(prices, level: Level);
        Session.FeedMapName(Map);
        Sessions = MakeSessions(me.Id);

        var live = sharing != Sharing.Unavailable;
        Pool = new PoolSharing(Settings.Pool, new MemorySecret(), live ? Client() : null, Path.Combine(folder, "pool-queue"),
            () => MapNames, jobOf: id => Characters.Get(id)?.Job);
        Shared = new SharedTotals(live ? Client() : null, Path.Combine(folder, "shared"));
        if (live) Shared.RefreshAsync().GetAwaiter().GetResult();
        if (sharing == Sharing.On) Pool.Enable(Pool.Preview(Sessions));

        var http = new GatedHttpClient();
        var actions = new AppActions(
            ToggleEdit: () => { }, EditMode: () => false, Display: () => Settings.Overlay.Display, SetDisplay: _ => { },
            OpenStatsWindow: () => { }, IsVisible: _ => true, SetVisible: (_, _) => { }, Timers: () => [], ToggleTimer: _ => { },
            ResetTimer: _ => { }, ResetSession: () => { }, OpenMainWindow: _ => { }, OpenDataFolder: () => { },
            AutoPause: () => false, SetAutoPause: _ => { }, FullLoot: () => false, SetFullLoot: _ => { }, Hud: () => true, SetHud: _ => { },
            Compact: () => false, SetCompact: _ => { }, RateWindow: () => Settings.Overlay.RateWindow, SetRateWindow: _ => { },
            OpenStreamFolder: () => { }, Diagnostics: () => false, SetDiagnostics: _ => { }, Recording: () => false, SetRecording: _ => { },
            HotkeyText: _ => null, Exit: () => { });
        var history = new SessionHistory.Result(Sessions, 0);
        Host_ = new SettingsHost(
            Actions: actions,
            Prices: prices,
            GameData: () => null,
            Icons: _ => null,
            GameDataClient: new GameDataClient(Settings.GameData, http, Path.Combine(folder, "game-data")),
            LoadGameData: () => { },
            CozyMarkets: new CozyMarketsClient(Settings.CozyMarkets, () => null, http, Path.Combine(folder, "cozy")),
            SetCozyKey: _ => { },
            RefreshFreeMarket: _ => { },
            Session: () => Session,
            Save: () => { },
            Refresh: () => { },
            ApplyDisplay: () => { },
            ArrangeTimers: _ => { },
            Level: Level,
            ApplyHotkeys: () => { },
            HotkeysInUse: () => new HashSet<string>(),
            SuspendHotkeys: _ => { },
            Goals: GoalBook.Load(Path.Combine(folder, "goals.json")),
            Party: new PartyRoster(PartyNameReader.Match),
            GoalsChanged: () => { },
            History: () => history,
            Updates: new UpdateClient(Settings.Updates, http, "0.0.0"),
            CheckForUpdates: () => { },
            OfferUpdate: () => { },
            Characters: Characters,
            CharacterImage: _ => null,
            DescribeCharacter: _ => null,
            RetakeCharacter: _ => { },
            ForgetCharacter: _ => { },
            MapScene: _ => null,
            MapSceneLoading: _ => false,
            Pool: Pool,
            ShareNow: () => { },
            Shared: Shared);
    }

    /// <summary>The live view the main window gets once a second, of the running session.</summary>
    public LiveView Live()
    {
        var snapshot = Session.Snapshot();
        return new LiveView(snapshot, Session.StartedAt, [], null, new LevelEta(null, null, null, 0), new RateHistory(), []);
    }

    // ── Sessions ───────────────────────────────────────────────────────────────────────────────────────────

    private static IReadOnlyList<SessionRecord> MakeSessions(string character)
    {
        var day = Now.UtcDateTime.ToString("yyyy-MM-dd");
        DropStretch Stretch(string sid, int window, string map, long horny, long zombie, params DropCount[] drops) => new()
        {
            Id = $"{sid}-{window}-0", Day = day, Tracker = "0.6.0", GameData = Build, Map = map, Level = 42, Party = DropStretch.Solo,
            FullLoot = true, Kills = new Dictionary<string, long> { ["Horny Mushroom"] = horny, ["Zombie Mushroom"] = zombie }.Where(k => k.Value > 0).ToDictionary(),
            UnnamedKills = 1, MissedKills = 2,
            Drops = drops.ToList(), MesoDrops = horny / 2, Mesos = horny * 31,
        };
        const string a = "0c3f6a9e1b7d4f2a8c5e9b1d3f7a2c4e", b = "5d8e2b4f6a1c9e3d7b0f2a4c6e8d1b3f";
        var latest = Now.AddHours(-3);
        var stretches = new List<DropStretch>();
        for (var w = 0; w < 6; w++)
            stretches.Add(Stretch(a, w, Map, 48 + w * 3, 12 + (w % 3) * 6,
                new DropCount("Horny Mushroom Cap", 14 + w, 14 + w),
                new DropCount("Zombie Mushroom Cap", 3 + w % 2, 3 + w % 2),
                new DropCount("Orange Potion", 2 + w % 2, 4),
                new DropCount("Scroll for Bottomwear for DEF", w == 4 ? 1 : 0, w == 4 ? 1 : 0)));
        stretches.Add(Stretch(a, 6, Lost, 30, 0, new DropCount("Horny Mushroom Cap", 8, 8)));
        stretches.Add(Stretch(a, 7, Lost, 22, 0, new DropCount("Horny Mushroom Cap", 6, 6)));
        foreach (var s in stretches) s.Drops.RemoveAll(d => d.Times == 0);

        return
        [
            new SessionRecord
            {
                Started = Now.AddDays(-2), Ended = Now.AddDays(-2).AddMinutes(48), PlayMinutes = 46, Map = "Excavation Site I",
                ExpGained = 80_500, ExpPerHour = 105_000, Level = 41, Character = character,
                ByMap = [MapLine("Excavation Site I", 41, 46, 80_500)],
                DropData = [Stretch(b, 0, "Excavation Site I", 40, 10, new DropCount("Horny Mushroom Cap", 11, 11))],
            },
            new SessionRecord
            {
                Started = latest, Ended = latest.AddMinutes(84), PlayMinutes = 82, Map = Map, ExpGained = 160_000, ExpPerHour = 117_000,
                Level = 42, Character = character, GameData = Build,
                ByMap = [MapLine(Map, 42, 62, 124_000), MapLine(Lost, 42, 20, 36_000)],
                DropData = stretches,
            },
        ];
    }

    private static SessionMapRecord MapLine(string map, int level, double minutes, long exp) => new()
    {
        Map = map, Level = level, ExpRequirement = 185_428, PlayMinutes = minutes, ExpGained = exp,
        MesosPickedUp = (long)(minutes * 380), ItemsNpcValue = (long)(minutes * 210), PotionCost = (long)(minutes * 90), Kills = (long)(minutes * 9.5),
    };

    // ── Everyone's totals, from a fake network ─────────────────────────────────────────────────────────────

    private static readonly string Generated = Now.UtcDateTime.Date.AddHours(4).ToString("yyyy-MM-ddTHH:mm:ssZ");

    private static string DropRatesJson => $$$"""
        {"generatedAt":"{{{Generated}}}","gameData":"{{{Build}}}","monsters":{
          "Horny Mushroom":{"kills":48210,"players":23,"fullLoot":true,"drops":[
            ["Horny Mushroom Cap",0.278,0.271,0.285],["Mesos",0.61,0.6,0.62],["Orange Potion",0.031,0.029,0.033],
            ["Steel Ore",0.0042,0.0037,0.0048],["Scroll for Bottomwear for DEF",0.0011,0.0008,0.0015]]},
          "Zombie Mushroom":{"kills":9120,"players":11,"fullLoot":false,"drops":[
            ["Zombie Mushroom Cap",0.21,0.2,0.22],["Orange Potion",0.028,0.024,0.032],["Blue Potion",0.019,0.016,0.023]]} } }
        """;

    private static string TrainingJson => $$$"""
        {"generatedAt":"{{{Generated}}}","gameData":"{{{Build}}}",
         "maps":{"ant-tunnel-i":{"name":"Ant Tunnel I","street":"Dungeon","monsters":["horny-mushroom","zombie-mushroom"]}},
         "rows":[
          {"map":"ant-tunnel-i","levelBand":40,"job":"fighter","party":"solo","players":6,"days":9,"hours":21.5,
           "expPerHour":{"median":142000,"low":118000,"high":171000}},
          {"map":"ant-tunnel-i","levelBand":40,"job":"all","party":"solo","players":31,"days":20,"hours":140,
           "expPerHour":{"median":131000,"low":102000,"high":160000}}]}
        """;

    private static PoolClient Client() => new(new Uri($"https://{Host}/"), new FakeNetwork(), "MapleTracker.UiShots");

    /// <summary>Answers the totals' GETs; anything else (an upload) gets a 503, which the harness never triggers.</summary>
    private sealed class FakeNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.RequestUri?.AbsolutePath switch
            {
                "/data/v1/drop-rates.json" => DropRatesJson,
                "/data/v1/training.json" => TrainingJson,
                _ => null,
            };
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class MemorySecret : IPoolSecret
    {
        private string? _value;
        public string? Read() => _value;
        public void Write(string? secret) => _value = secret;
    }
}
