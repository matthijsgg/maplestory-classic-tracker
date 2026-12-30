using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Network;
using MapleTracker.Core.Sharing.Pool;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>Sharing counts with other players, the app's side: docs/shared-data/APP-CLIENT.md and CONTRACT.md, section 1.</summary>
public sealed class PoolSharingTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 30);
    private const string Sid = "9b2f0c6e1d8a4f3b9c7e5a1d2f4b6c8e";
    private static readonly PoolIdentity Identity = new("3f1c9a0e5b7d4c2a8e6f1b3d5c7a9e0f", new string('a', 64));

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mct-pool-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(Now);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    // ── Test data ──────────────────────────────────────────────────────────────────────────────────────────

    private static DropStretch Stretch(int window, string map = "Forest Up North IX", int? level = 37, double multiplier = 1,
        string party = DropStretch.Solo, string? gameData = "3.1", string sid = Sid) => new()
    {
        Id = $"{sid}-{window}-0",
        Day = "2026-12-30",
        Tracker = "0.5.0",
        GameData = gameData,
        Map = map,
        Level = level,
        ExpMultiplier = multiplier,
        Party = party,
        FullLoot = true,
        Kills = new() { ["Curse Eye"] = 52 },
        UnnamedKills = 2,
        MissedKills = 3,
        Drops = [new DropCount("Curse Eye Tail", 20, 20)],
        UnidentifiedDrops = 1,
        MesoDrops = 30,
        Mesos = 1450,
    };

    private static SessionMapRecord MapLine(string map = "Forest Up North IX", int? level = 37) => new()
    {
        Map = map,
        Level = level,
        ExpRequirement = 123_456,
        PlayMinutes = 48.2,
        ExpGained = 152_340,
        MesosPickedUp = 22_410,
        ItemsNpcValue = 18_000,
        ItemsFmValue = 99_999,
        ConsumablesNpcValue = 500,
        PotionCost = 4_200,
        Kills = 640,
    };

    private static SessionRecord Session(DateTimeOffset started, List<DropStretch>? stretches = null, List<SessionMapRecord>? maps = null,
        SessionKills? kills = null) => new()
    {
        Started = started,
        Ended = started.AddMinutes(50),
        PlayMinutes = 48.2,
        Map = "Forest Up North IX",
        DropData = stretches ?? [Stretch(0), Stretch(1)],
        ByMap = maps ?? [MapLine()],
        Kills = kills,
        Character = "secret-character-id",
    };

    private sealed class MemorySecret : IPoolSecret
    {
        public string? Value;
        public string? Read() => Value;
        public void Write(string? secret) => Value = secret;
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, string body = "{\"accepted\":1,\"duplicates\":0,\"rejected\":[]}") =>
        new(status) { Content = new StringContent(body) };

    /// <summary>The 3.1 build's map names the tests' sessions use: the real ones of <see cref="GameMapNamesTests"/> and a made-up one.</summary>
    private static readonly GameMapNames TestMaps = new("3.1", [.. GameMapNamesTests.Maps, new(1, "Forest Up North IX", "Hidden Street")]);

    /// <param name="mapNames">The loaded build's map names; <see cref="TestMaps"/> when not given.</param>
    private (PoolSharing Pool, Core.Settings.AppSettings Settings, MemorySecret Secret) Pool(FakeHandler? handler, bool live = true,
        Func<string?, string?>? jobOf = null, Func<GameMapNames?>? mapNames = null)
    {
        var settings = new Core.Settings.AppSettings();
        var secret = new MemorySecret();
        var client = live ? new PoolClient(new Uri("https://pool.test/"), handler ?? new FakeHandler(), "test-agent") : null;
        return (new PoolSharing(settings.Pool, secret, client, _dir, mapNames ?? (() => TestMaps), _time, jobOf: jobOf), settings, secret);
    }

    private static string? JobIn(byte[] body)
    {
        using var doc = JsonDocument.Parse(body);
        var job = doc.RootElement.GetProperty("job");
        return job.ValueKind == JsonValueKind.Null ? null : job.GetString();
    }

    private static byte[] Gunzip(byte[] gzip)
    {
        using var input = new GZipStream(new MemoryStream(gzip), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>A fake network that keeps each request's body and content headers (the request is disposed after sending).</summary>
    private static FakeHandler Capturing(List<(byte[] Body, string? Encoding, string? Type)> sent, Func<HttpResponseMessage> respond) =>
        new(req =>
        {
            if (req.Content is { } c)
                sent.Add((c.ReadAsByteArrayAsync().Result, c.Headers.ContentEncoding.SingleOrDefault(), c.Headers.ContentType?.MediaType));
            return respond();
        });

    private bool QueueHasFiles() => Directory.Exists(_dir) && Directory.EnumerateFiles(_dir, "*.json").Any();

    // ── Field whitelist ────────────────────────────────────────────────────────────────────────────────────

    private static HashSet<string> Properties(Type t) =>
        t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).ToHashSet();

    [Fact]
    public void Every_field_of_a_stretch_is_on_the_list_of_what_is_sent_or_not()
    {
        // A new property on DropStretch fails here: add it to ContributionBuilder.StretchFields, sent or not, on purpose.
        Assert.Equal(Properties(typeof(DropStretch)).Order(), ContributionBuilder.StretchFields.Keys.Order());
        Assert.Equal(Properties(typeof(DropCount)).Order(), ContributionBuilder.DropFields.Keys.Order());
    }

    [Fact]
    public void Every_field_of_a_map_line_is_on_the_list_of_what_is_sent_or_not()
    {
        // A new property on SessionMapRecord fails here: add it to ContributionBuilder.MapFields, sent or not, on purpose.
        Assert.Equal(Properties(typeof(SessionMapRecord)).Order(), ContributionBuilder.MapFields.Keys.Order());
    }

    [Fact]
    public void A_body_holds_exactly_the_listed_fields_and_nothing_about_the_player()
    {
        var upload = Assert.Single(ContributionBuilder.Build(Session(Now.AddHours(-1)), Identity, Now));
        using var doc = JsonDocument.Parse(upload.Body);
        var stretch = doc.RootElement.GetProperty("stretches")[0];
        Assert.Equal(ContributionBuilder.StretchFields.Values.OfType<string>().ToHashSet(),
            stretch.EnumerateObject().Select(p => p.Name).ToHashSet());
        var map = doc.RootElement.GetProperty("maps")[0];
        Assert.Equal(ContributionBuilder.MapFields.Values.OfType<string>().Concat(["id", "day", "expMultiplier", "party"]).ToHashSet(),
            map.EnumerateObject().Select(p => p.Name).ToHashSet());

        var text = Encoding.UTF8.GetString(upload.Body);
        Assert.DoesNotContain("secret-character-id", text);
        Assert.DoesNotContain("123456", text); // the EXP requirement would give the exact level
        Assert.DoesNotContain("99999", text); // the player's own Free Market prices
        Assert.DoesNotContain("37", text); // the level, only its band
        Assert.Empty(PoolContractCheck.Problems(upload.Body, Today));
    }

    [Fact]
    public void A_body_is_the_contract_example()
    {
        var upload = Assert.Single(ContributionBuilder.Build(Session(Now.AddHours(-1), [Stretch(3)]), Identity, Now));
        using var doc = JsonDocument.Parse(upload.Body);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schema").GetInt32());
        Assert.Equal(Identity.InstallId, root.GetProperty("install").GetString());
        Assert.Equal("0.5.0", root.GetProperty("tracker").GetString());
        Assert.Equal("3.1", root.GetProperty("gameData").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("job").ValueKind);
        var s = root.GetProperty("stretches")[0];
        Assert.Equal($"{Sid}-0", s.GetProperty("id").GetString());
        Assert.Equal(35, s.GetProperty("levelBand").GetInt32());
        Assert.Equal(52, s.GetProperty("kills").GetProperty("Curse Eye").GetInt32());
        Assert.Equal("Curse Eye Tail", s.GetProperty("drops")[0].GetProperty("item").GetString());
        var m = root.GetProperty("maps")[0];
        Assert.Equal($"{Sid}-m0", m.GetProperty("id").GetString());
        Assert.Equal("2026-12-30", m.GetProperty("day").GetString());
        Assert.Equal(152_340, m.GetProperty("exp").GetInt64());
        Assert.Equal(48.2, m.GetProperty("playMinutes").GetDouble());
        Assert.Equal(18_000, m.GetProperty("itemsNpcValue").GetInt64());
        Assert.Equal(4_200, m.GetProperty("potionCost").GetInt64());
        Assert.Equal(1, m.GetProperty("expMultiplier").GetDouble());
    }

    [Fact]
    public void Unknown_values_are_sent_as_null_never_left_out()
    {
        // The server refuses a record with a field missing: null is how "not known" is said.
        var session = Session(Now, [Stretch(0, level: null) with { MissedKills = null }], [MapLine(level: null) with { Map = "Nowhere Else" }]);
        var upload = Assert.Single(ContributionBuilder.Build(session, Identity, Now));
        using var doc = JsonDocument.Parse(upload.Body);
        var root = doc.RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("job").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("stretches")[0].GetProperty("levelBand").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("stretches")[0].GetProperty("missedKills").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("maps")[0].GetProperty("levelBand").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("maps")[0].GetProperty("expMultiplier").ValueKind);
        Assert.Empty(PoolContractCheck.Problems(upload.Body, Today));
    }

    // ── Shaping ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1, 0)]
    [InlineData(4, 0)]
    [InlineData(5, 5)]
    [InlineData(37, 35)]
    [InlineData(39, 35)]
    [InlineData(40, 40)]
    [InlineData(200, 200)]
    [InlineData(204, 200)]
    [InlineData(205, null)]
    [InlineData(0, null)]
    [InlineData(null, null)]
    public void Levels_go_as_bands_of_five(int? level, int? band) => Assert.Equal(band, ContributionBuilder.LevelBand(level));

    private static Dictionary<string, Dictionary<string, long>> Amounts(params (string Map, long Count)[] counts) =>
        counts.ToDictionary(c => c.Map, c => new Dictionary<string, long> { ["37"] = c.Count });

    [Fact]
    public void Party_per_map_follows_the_stretch_rule()
    {
        var kills = new SessionKills
        {
            ExpAmountsByMap = Amounts(("Solo Map", 10), ("Party Map", 10), ("Mixed Map", 10), ("Old Map", 10)),
            SoloAmountsByMap = Amounts(("Solo Map", 5), ("Party Map", 9), ("Mixed Map", 4)),
            PartyAmountsByMap = Amounts(("Party Map", 1)),
        };
        Assert.Equal("solo", ContributionBuilder.PartyOn(kills, "Solo Map")); // half known solo, none shared
        Assert.Equal("party", ContributionBuilder.PartyOn(kills, "Party Map")); // any kill shared
        Assert.Equal("unknown", ContributionBuilder.PartyOn(kills, "Mixed Map")); // fewer than half known solo
        Assert.Equal("unknown", ContributionBuilder.PartyOn(kills, "Old Map")); // a line from before solo/party was known
        Assert.Equal("unknown", ContributionBuilder.PartyOn(kills, "Nowhere"));
        Assert.Equal("unknown", ContributionBuilder.PartyOn(null, "Solo Map"));
    }

    [Fact]
    public void A_map_line_takes_its_party_and_multiplier_from_the_session()
    {
        var kills = new SessionKills
        {
            ExpAmountsByMap = Amounts(("Forest Up North IX", 10), ("Ant Tunnel I", 10)),
            SoloAmountsByMap = Amounts(("Forest Up North IX", 2)),
            PartyAmountsByMap = Amounts(("Forest Up North IX", 8)),
        };
        var session = Session(Now.AddHours(-1),
            [Stretch(0, multiplier: 2), Stretch(1, multiplier: 2), Stretch(2, map: "Ant Tunnel I", multiplier: 1), Stretch(3, map: "Ant Tunnel I", multiplier: 2)],
            [MapLine(), MapLine("Ant Tunnel I"), MapLine("Sleepywood")], kills);
        var upload = Assert.Single(ContributionBuilder.Build(session, Identity, Now));
        using var doc = JsonDocument.Parse(upload.Body);
        var maps = doc.RootElement.GetProperty("maps").EnumerateArray().ToList();
        Assert.Equal("party", maps[0].GetProperty("party").GetString());
        Assert.Equal(2, maps[0].GetProperty("expMultiplier").GetDouble()); // every stretch there had 2
        Assert.Equal("unknown", maps[1].GetProperty("party").GetString());
        Assert.Equal(JsonValueKind.Null, maps[1].GetProperty("expMultiplier").ValueKind); // 1 and 2: can't tell
        Assert.Equal(JsonValueKind.Null, maps[2].GetProperty("expMultiplier").ValueKind); // no stretch there
        Assert.Empty(PoolContractCheck.Problems(upload.Body, Today));
    }

    [Fact]
    public void A_session_without_stretches_gets_an_id_that_never_changes()
    {
        var session = Session(Now.AddHours(-1), stretches: []);
        var withBuild = session with { DropData = [Stretch(0, map: "Elsewhere") with { Id = "not-a-session-id" }] };
        var a = ContributionBuilder.SessionId(session, Identity.SessionKey);
        Assert.Equal(a, ContributionBuilder.SessionId(session, Identity.SessionKey));
        Assert.Matches("^[0-9a-f]{32}$", a);
        Assert.NotEqual(a, ContributionBuilder.SessionId(session with { Started = session.Started.AddSeconds(1) }, Identity.SessionKey));
        Assert.NotEqual(a, ContributionBuilder.SessionId(session, new string('b', 64)));
        Assert.Equal(Sid, ContributionBuilder.SessionId(Session(Now), Identity.SessionKey));

        var upload = Assert.Single(ContributionBuilder.Build(withBuild, Identity, Now));
        using var doc = JsonDocument.Parse(upload.Body);
        Assert.Equal($"{a}-m0", doc.RootElement.GetProperty("maps")[0].GetProperty("id").GetString());
        Assert.Equal($"{a}-0", doc.RootElement.GetProperty("stretches")[0].GetProperty("id").GetString());
    }

    [Fact]
    public void Records_without_a_known_build_approximate_lines_and_impossible_counts_are_left_out()
    {
        var bad = Stretch(2) with { Drops = [new DropCount("Curse Eye Tail", 1000, 1000)] }; // more pickups than kills allow
        var session = Session(Now.AddHours(-1),
            [Stretch(0, gameData: null), Stretch(1), bad, Stretch(3) with { Day = "2026-10-01" }],
            [MapLine() with { Approximate = true }, MapLine("Ant Tunnel I"), MapLine(KillTracker.UnknownMap), MapLine("Fast") with { ExpGained = 100_000_000 }]);
        var upload = Assert.Single(ContributionBuilder.Build(session, Identity, Now));
        using var doc = JsonDocument.Parse(upload.Body);
        Assert.Equal([$"{Sid}-1"], doc.RootElement.GetProperty("stretches").EnumerateArray().Select(s => s.GetProperty("id").GetString()));
        Assert.Equal([$"{Sid}-m1"], doc.RootElement.GetProperty("maps").EnumerateArray().Select(s => s.GetProperty("id").GetString()));
        Assert.Empty(PoolContractCheck.Problems(upload.Body, Today));

        // Without any stretch of a known build, the map lines can't say which build their names are from.
        Assert.Empty(ContributionBuilder.Build(Session(Now, [Stretch(0, gameData: null)]), Identity, Now));
        Assert.Empty(ContributionBuilder.Build(Session(Now, []), Identity, Now));
    }

    [Fact]
    public void A_body_carries_the_job_of_the_sessions_character()
    {
        var uploads = ContributionBuilder.Build(Session(Now, [.. Enumerable.Range(0, 70).Select(i => Stretch(i))]), Identity, Now, "fighter");
        Assert.Equal(2, uploads.Count); // split: every part says the job
        Assert.All(uploads, u => Assert.Equal("fighter", JobIn(u.Body)));
        Assert.All(uploads, u => Assert.Empty(PoolContractCheck.Problems(u.Body, Today)));
    }

    [Fact]
    public void The_job_keys_sent_are_the_contracts()
    {
        Assert.Equal(PoolContractCheck.Jobs.Order(), Characters.JobNames.All.Select(j => j.Key).Order());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("jedi")] // a key this version doesn't know: never sent as a guess
    public void An_unknown_job_goes_as_null(string? job)
    {
        var upload = Assert.Single(ContributionBuilder.Build(Session(Now), Identity, Now, job));
        Assert.Null(JobIn(upload.Body));
        Assert.Contains("\"job\":null", System.Text.Encoding.UTF8.GetString(upload.Body));
    }

    [Fact]
    public void Sessions_of_two_characters_go_in_separate_bodies_each_with_its_job()
    {
        var jobs = new Dictionary<string, string> { ["char-a"] = "fighter", ["char-b"] = "cleric" };
        var asked = new List<string?>();
        var (pool, _, _) = Pool(new FakeHandler(), jobOf: id =>
        {
            asked.Add(id);
            return id is not null && jobs.TryGetValue(id, out var j) ? j : null;
        });
        var first = Session(Now.AddHours(-5), [Stretch(0, sid: "11111111111111111111111111111111")]) with { Character = "char-a" };
        Assert.True(pool.Enable(new PoolPreview(first.Started.AddMinutes(-1), [])));
        var a = first;
        var b = Session(Now.AddHours(-3), [Stretch(0, sid: "22222222222222222222222222222222")]) with { Character = "char-b" };
        var none = Session(Now.AddHours(-1), [Stretch(0, sid: "33333333333333333333333333333333")]) with { Character = null };
        Assert.Equal(3, pool.Enqueue([a, b, none]));
        var bodies = pool.Queue.Items().Select(i => pool.Queue.Body(i.Name)!).ToList();
        string SessionOf(byte[] body) => JsonDocument.Parse(body).RootElement.GetProperty("stretches")[0].GetProperty("id").GetString()![..1];
        Assert.Equal(new Dictionary<string, string?> { ["1"] = "fighter", ["2"] = "cleric", ["3"] = null },
            bodies.ToDictionary(SessionOf, JobIn));
        Assert.Equal(["char-a", "char-b", null], asked);
        Assert.All(bodies, body => Assert.DoesNotContain("char-", System.Text.Encoding.UTF8.GetString(body))); // the id never goes
    }

    [Fact]
    public void A_job_confirmed_later_is_used_until_the_body_is_built_and_never_after()
    {
        string? job = null;
        var (pool, _, _) = Pool(new FakeHandler(), jobOf: _ => job);
        var session = Session(Now.AddHours(-2)) with { Character = "char-a" };
        Assert.Null(JobIn(Assert.Single(pool.Preview([session]).Uploads).Body)); // not read yet
        job = "spearman"; // read twice since
        var preview = pool.Preview([session]);
        Assert.Equal("spearman", JobIn(Assert.Single(preview.Uploads).Body));
        Assert.True(pool.Enable(preview));
        job = "dragon-knight"; // the character moved on: the built body stays as previewed
        Assert.Equal("spearman", JobIn(pool.Queue.Body(Assert.Single(pool.Queue.Items()).Name)!));
        Assert.Equal(0, pool.Enqueue([session]));
    }

    [Fact]
    public void Map_lines_go_with_the_build_the_session_was_saved_with_even_without_stretches()
    {
        var session = Session(Now.AddHours(-1), stretches: []) with { GameData = "3.1" };
        var upload = Assert.Single(ContributionBuilder.Build(session, Identity, Now));
        using var doc = JsonDocument.Parse(upload.Body);
        Assert.Equal("3.1", doc.RootElement.GetProperty("gameData").GetString());
        Assert.Equal(AppInfo.Version, doc.RootElement.GetProperty("tracker").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("maps").GetArrayLength());
        Assert.Empty(PoolContractCheck.Problems(upload.Body, Today, allowDevBuilds: true));

        // A line from an older version has no build of its own: the stretches' build, as before.
        var older = Assert.Single(ContributionBuilder.Build(Session(Now.AddHours(-1), [Stretch(0, gameData: "3.0")]), Identity, Now));
        using var olderDoc = JsonDocument.Parse(older.Body);
        Assert.Equal("3.0", olderDoc.RootElement.GetProperty("gameData").GetString());
        Assert.Equal(1, olderDoc.RootElement.GetProperty("maps").GetArrayLength());

        // Saved with a build and with stretches of it: one body, the stretches' tracker version.
        var both = Assert.Single(ContributionBuilder.Build(Session(Now.AddHours(-1)) with { GameData = "3.1" }, Identity, Now));
        Assert.Equal("0.5.0", JsonDocument.Parse(both.Body).RootElement.GetProperty("tracker").GetString());
    }

    [Fact]
    public void Two_builds_in_one_session_go_in_separate_bodies()
    {
        var uploads = ContributionBuilder.Build(Session(Now, [Stretch(0, gameData: "3.0"), Stretch(1, gameData: "3.1")]), Identity, Now);
        Assert.Equal(2, uploads.Count);
        Assert.Equal(["3.0", "3.1"], uploads.Select(u => JsonDocument.Parse(u.Body).RootElement.GetProperty("gameData").GetString()));
        Assert.All(uploads, u => Assert.Empty(PoolContractCheck.Problems(u.Body, Today)));
    }

    [Fact]
    public void A_long_session_is_split_under_the_item_caps()
    {
        var stretches = Enumerable.Range(0, 150).Select(i => Stretch(i)).ToList();
        var maps = Enumerable.Range(0, 70).Select(i => MapLine($"Map {i}")).ToList();
        var uploads = ContributionBuilder.Build(Session(Now, stretches, maps), Identity, Now);

        Assert.All(uploads, u => Assert.Empty(PoolContractCheck.Problems(u.Body, Today)));
        Assert.All(uploads, u => Assert.True(u.Stretches <= 60 && u.Maps <= 30));
        var ids = uploads.SelectMany(u =>
        {
            var root = JsonDocument.Parse(u.Body).RootElement;
            return root.GetProperty("stretches").EnumerateArray().Concat(root.GetProperty("maps").EnumerateArray()).Select(r => r.GetProperty("id").GetString());
        }).ToList();
        Assert.Equal(220, ids.Distinct().Count());
        Assert.Equal(150, uploads.Sum(u => u.Stretches));
        Assert.Equal(70, uploads.Sum(u => u.Maps));
    }

    [Fact]
    public void A_large_session_is_split_under_the_size_caps()
    {
        var random = new Random(7);
        string Name() => new(Enumerable.Range(0, 78).Select(_ => (char)random.Next('a', 'z' + 1)).ToArray());
        var stretches = Enumerable.Range(0, 120).Select(i => Stretch(i) with
        {
            Kills = Enumerable.Range(0, 40).ToDictionary(_ => Name(), _ => 25L),
            Drops = Enumerable.Range(0, 80).Select(_ => new DropCount(Name(), 1, 1)).ToList(),
        }).ToList();
        var uploads = ContributionBuilder.Build(Session(Now, stretches, []), Identity, Now);

        Assert.True(uploads.Count > 2);
        Assert.Equal(120, uploads.Sum(u => u.Stretches));
        Assert.All(uploads, u => Assert.Empty(PoolContractCheck.Problems(u.Body, Today)));
        Assert.All(uploads, u => Assert.True(u.Body.Length <= PoolClient.MaxBodyBytes && u.GzipLength <= PoolClient.MaxGzipBytes));
    }

    // ── Off, and not live ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Nothing_is_built_queued_or_sent_while_switched_off()
    {
        var handler = new FakeHandler(_ => Answer(HttpStatusCode.OK));
        var (pool, settings, _) = Pool(handler);
        var history = new[] { Session(Now.AddHours(-2)), Session(Now.AddHours(-1)) };

        Assert.Equal(PoolStatus.Off, pool.Status);
        Assert.Equal(0, pool.Enqueue(history)); // start-up, after a reset, at exit
        Assert.Null(await pool.SendAsync());
        Assert.NotNull(pool.QuestionDue(history)); // a preview is shown, not queued
        pool.MarkAsked();
        Assert.Equal(0, pool.Enqueue(history));
        Assert.Null(await pool.SendAsync());

        Assert.False(QueueHasFiles());
        Assert.Equal(0, handler.Count);
        Assert.False(settings.Pool.Enabled);
        Assert.Null(settings.Pool.SentThrough);
    }

    [Fact]
    public async Task Switching_off_stops_at_once_and_deletes_what_was_waiting()
    {
        var handler = new FakeHandler(_ => Answer(HttpStatusCode.OK));
        var (pool, _, _) = Pool(handler);
        Assert.True(pool.Enable(pool.Preview([Session(Now.AddHours(-1))])));
        Assert.True(QueueHasFiles());

        pool.Disable();

        Assert.False(QueueHasFiles());
        Assert.Equal(0, pool.Enqueue([Session(Now)]));
        Assert.Null(await pool.SendAsync());
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task Nothing_can_be_sent_while_there_is_no_host_even_when_switched_on()
    {
        Assert.Null(PoolEndpoint.Host);
        Assert.Null(PoolEndpoint.Resolve(PoolEndpoint.Host, devOverride: null));

        var (pool, settings, _) = Pool(handler: null, live: false);
        settings.Pool.Enabled = true; // a hand-edited settings file
        settings.Pool.SentThrough = Now.AddDays(-1);
        var history = new[] { Session(Now.AddHours(-1)) };

        Assert.Equal(PoolStatus.Unavailable, pool.Status);
        Assert.Empty(pool.Preview(history).Uploads);
        Assert.Null(pool.QuestionDue(history));
        Assert.False(pool.Enable(new PoolPreview(Now, ContributionBuilder.Build(history[0], Identity, Now))));
        Assert.Equal(0, pool.Enqueue(history));
        Assert.Null(await pool.SendAsync());
        Assert.False(await pool.DeleteSharedAsync());
        Assert.False(QueueHasFiles());
        Assert.Null(settings.Pool.InstallId);
    }

    // ── Preview, opt-in, queue ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_bytes_previewed_are_the_bytes_sent()
    {
        var sent = new List<(byte[] Body, string? Encoding, string? Type)>();
        var handler = Capturing(sent, () => Answer(HttpStatusCode.OK));
        var (pool, settings, secret) = Pool(handler);
        var preview = pool.Preview([Session(Now.AddHours(-3)), Session(Now.AddHours(-1))]);
        var upload = Assert.Single(preview.Uploads);

        Assert.True(pool.Enable(preview));
        var result = await pool.SendAsync();

        Assert.Equal(1, result!.Sent);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(upload.Body, Gunzip(Assert.Single(sent).Body));
        // The preview is the same JSON, only indented: written compactly again, it is the body byte for byte.
        var relaxed = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        Assert.Equal(Encoding.UTF8.GetString(upload.Body), JsonSerializer.Serialize(JsonDocument.Parse(upload.Pretty()).RootElement, relaxed));
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("https://pool.test/api/v1/contributions"), request.RequestUri);
        Assert.Equal("gzip", sent[0].Encoding);
        Assert.Equal("application/json", sent[0].Type);
        Assert.Equal(secret.Value, Assert.Single(request.Headers.GetValues("X-Install-Secret")));
        Assert.Matches("^[0-9a-f]{64}$", secret.Value!);
        Assert.Matches("^[0-9a-f]{32}$", settings.Pool.InstallId!);
        Assert.False(request.Headers.Contains("Cookie"));
        Assert.Null(request.Headers.Referrer);
        Assert.False(QueueHasFiles());
    }

    [Fact]
    public void Switching_on_sends_the_previewed_session_and_every_later_one_once()
    {
        var (pool, settings, _) = Pool(new FakeHandler());
        var older = Session(Now.AddHours(-5));
        var previewed = Session(Now.AddHours(-3));
        Assert.True(pool.Enable(pool.Preview([older, previewed])));
        Assert.Single(pool.Queue.Items());
        Assert.Equal(previewed.Started, settings.Pool.SentThrough);

        var next = Session(Now.AddHours(-1), [Stretch(0, sid: "11111111111111111111111111111111")]);
        Assert.Equal(1, pool.Enqueue([older, previewed, next]));
        Assert.Equal(0, pool.Enqueue([older, previewed, next])); // built once, never again
        Assert.Equal(2, pool.Queue.Items().Count);
        Assert.Equal(next.Started, settings.Pool.SentThrough);
        Assert.Empty(pool.Preview([older, previewed, next]).Uploads); // already done
    }

    [Fact]
    public void Sessions_too_old_for_the_server_are_skipped()
    {
        var (pool, settings, _) = Pool(new FakeHandler());
        Assert.True(pool.Enable(new PoolPreview(Now.AddDays(-60), [])));
        Assert.Equal(0, pool.Enqueue([Session(Now.AddDays(-40))]));
        Assert.Equal(Now.AddDays(-40), settings.Pool.SentThrough);
    }

    [Fact]
    public void The_question_comes_once_and_only_with_something_to_send()
    {
        var (pool, settings, _) = Pool(new FakeHandler());
        Assert.Null(pool.QuestionDue([]));
        Assert.Null(pool.QuestionDue([Session(Now, [])])); // nothing to send
        var preview = pool.QuestionDue([Session(Now)]);
        Assert.NotNull(preview);
        Assert.Single(preview.Uploads);
        Assert.False(settings.Pool.Asked);

        pool.MarkAsked();

        Assert.True(settings.Pool.Asked);
        Assert.Null(pool.QuestionDue([Session(Now)]));
        Assert.False(settings.Pool.Enabled);
    }

    [Fact]
    public async Task A_failed_send_waits_longer_each_time()
    {
        var handler = new FakeHandler(_ => Answer(HttpStatusCode.ServiceUnavailable, ""));
        var (pool, _, _) = Pool(handler);
        pool.Enable(pool.Preview([Session(Now)]));

        var first = await pool.SendAsync();
        Assert.Equal(1, first!.Waiting);
        Assert.NotNull(pool.Problem);
        var item = Assert.Single(pool.Queue.Items());
        Assert.Equal(1, item.Attempts);
        Assert.Equal(Now + TimeSpan.FromMinutes(15), item.NextAttempt);

        await pool.SendAsync(); // not due yet
        Assert.Equal(1, handler.Count);

        _time.Advance(TimeSpan.FromMinutes(15));
        await pool.SendAsync();
        Assert.Equal(2, handler.Count);
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromMinutes(30), Assert.Single(pool.Queue.Items()).NextAttempt);

        Assert.Equal(TimeSpan.FromHours(24), PoolQueue.Backoff(30));
    }

    [Fact]
    public async Task A_busy_server_is_asked_again_when_it_says()
    {
        var handler = new FakeHandler(_ =>
        {
            var r = Answer(HttpStatusCode.TooManyRequests, "");
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return r;
        });
        var (pool, _, _) = Pool(handler);
        pool.Enable(pool.Preview([Session(Now)]));
        await pool.SendAsync();
        Assert.Equal(Now + TimeSpan.FromMinutes(2), Assert.Single(pool.Queue.Items()).NextAttempt);
    }

    [Fact]
    public async Task No_connection_is_tried_again_later()
    {
        var handler = new FakeHandler(_ => throw new HttpRequestException("no route"));
        var (pool, _, _) = Pool(handler);
        pool.Enable(pool.Preview([Session(Now)]));
        var result = await pool.SendAsync();
        Assert.Equal(1, result!.Waiting);
        Assert.Equal(1, Assert.Single(pool.Queue.Items()).Attempts);
    }

    [Fact]
    public async Task Waiting_bodies_are_given_up_after_30_days()
    {
        var handler = new FakeHandler(_ => Answer(HttpStatusCode.ServiceUnavailable, ""));
        var (pool, _, _) = Pool(handler);
        pool.Enable(pool.Preview([Session(Now)]));
        await pool.SendAsync();
        _time.Advance(TimeSpan.FromDays(31));

        var result = await pool.SendAsync();

        Assert.Equal(1, handler.Count);
        Assert.Equal(1, result!.Dropped);
        Assert.Empty(pool.Queue.Items());
        Assert.Contains("given up", File.ReadAllText(pool.Queue.LogPath));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "unknown field")]
    [InlineData(HttpStatusCode.Forbidden, "install banned")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "")]
    public async Task A_refused_body_is_dropped_and_why_is_logged_without_the_secret(HttpStatusCode status, string error)
    {
        var handler = new FakeHandler(_ => Answer(status, JsonSerializer.Serialize(new { error })));
        var (pool, _, secret) = Pool(handler);
        pool.Enable(pool.Preview([Session(Now.AddHours(-1))]));
        pool.Enqueue([Session(Now.AddHours(-1)), Session(Now, [Stretch(0, sid: "22222222222222222222222222222222")])]);
        Assert.Equal(2, pool.Queue.Items().Count);

        var result = await pool.SendAsync();

        Assert.Equal(2, result!.Dropped);
        Assert.Empty(pool.Queue.Items());
        Assert.NotNull(pool.Problem);
        var log = File.ReadAllText(pool.Queue.LogPath);
        Assert.Contains(((int)status).ToString(), log);
        Assert.Contains(error, log);
        Assert.DoesNotContain(secret.Value!, log);
    }

    [Fact]
    public async Task Records_the_server_left_out_are_logged()
    {
        var handler = new FakeHandler(_ => Answer(HttpStatusCode.OK,
            "{\"accepted\":1,\"duplicates\":0,\"rejected\":[{\"id\":\"x-1\",\"reason\":\"drops exceed kills\"}]}"));
        var (pool, _, _) = Pool(handler);
        pool.Enable(pool.Preview([Session(Now)]));
        var result = await pool.SendAsync();
        Assert.Equal(1, result!.Sent);
        Assert.Contains("x-1: drops exceed kills", File.ReadAllText(pool.Queue.LogPath));
    }

    [Fact]
    public async Task Delete_asks_the_server_and_starts_again_with_a_new_id()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var (pool, settings, secret) = Pool(handler);
        pool.Enable(pool.Preview([Session(Now)]));
        var id = settings.Pool.InstallId;
        var key = secret.Value;

        Assert.True(await pool.DeleteSharedAsync());

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal(new Uri($"https://pool.test/api/v1/installs/{id}"), request.RequestUri);
        Assert.Equal(key, Assert.Single(request.Headers.GetValues("X-Install-Secret")));
        Assert.Null(request.Content);
        Assert.False(settings.Pool.Enabled);
        Assert.Null(settings.Pool.InstallId);
        Assert.Null(secret.Value);
        Assert.False(QueueHasFiles());

        pool.Preview([Session(Now)]);
        Assert.NotEqual(id, settings.Pool.InstallId);
    }

    // ── The client and its endpoint ────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("http://pool.test/")]
    [InlineData("https://pool.test:8443/")]
    [InlineData("https://user@pool.test/")]
    [InlineData("https://pool.test/somewhere/")]
    [InlineData("https://10.0.0.1/")]
    [InlineData("http://localhost/")] // a local Worker only with its port
    [InlineData("http://example.com:8787/")]
    public void The_client_refuses_any_other_kind_of_address(string url)
    {
        var handler = new FakeHandler();
        Assert.Throws<NetworkPolicyException>(() => new PoolClient(new Uri(url), handler, "ua"));
    }

    [Fact]
    public async Task The_client_refuses_bodies_over_the_caps_and_never_follows_a_redirect()
    {
        var handler = new FakeHandler(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Found);
            r.Headers.Location = new Uri("https://elsewhere.example/");
            return r;
        });
        using var client = new PoolClient(new Uri("https://pool.test/"), handler, "ua");
        var secret = new string('c', 64);

        await Assert.ThrowsAsync<NetworkPolicyException>(() => client.SendAsync(secret, new byte[PoolClient.MaxBodyBytes + 1]));
        await Assert.ThrowsAsync<NetworkPolicyException>(() => client.SendAsync("short", "{}"u8.ToArray()));
        await Assert.ThrowsAsync<NetworkPolicyException>(() => client.DeleteInstallAsync("../admin", secret));
        Assert.Equal(0, handler.Count);

        var answer = await client.SendAsync(secret, "{}"u8.ToArray());
        Assert.Equal(HttpStatusCode.Found, answer.Status);
        Assert.Equal(1, handler.Count);
    }

    [Theory]
    [InlineData("http://localhost:8787", "http://localhost:8787/")]
    [InlineData("http://127.0.0.1:8787/", "http://127.0.0.1:8787/")]
    [InlineData("http://[::1]:8787", "http://[::1]:8787/")]
    [InlineData("https://example.com", null)]
    [InlineData("http://localhost.example.com:8787", null)]
    [InlineData("http://user@localhost:8787", null)]
    [InlineData("http://localhost:8787/api", null)]
    [InlineData("ftp://localhost:21", null)]
    [InlineData("http://192.168.1.10:8787", null)]
    [InlineData("localhost:8787", null)]
    [InlineData("", null)]
    public void The_development_override_points_only_at_this_pc(string value, string? expected)
    {
#if DEBUG
        Assert.Equal(expected, PoolEndpoint.ParseDev(value)?.ToString());
        Assert.Equal(expected, PoolEndpoint.Resolve(null, value)?.ToString());
        if (expected is not null) _ = new PoolClient(new Uri(expected), new FakeHandler(), "ua");
#else
        Assert.Null(PoolEndpoint.Resolve(null, value));
#endif
    }

    [Fact]
    public void Release_builds_never_read_the_development_override()
    {
        var file = Path.Combine(RepoRoot(), "src", "MapleTracker.Core", "Network", "PoolEndpoint.cs");
        var depth = 0;
        var outside = new List<string>();
        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.StartsWith("#if DEBUG")) depth++;
            else if (line.StartsWith("#else") && depth > 0) depth = -depth; // the release side
            else if (line.StartsWith("#endif")) depth = 0;
            else if (depth <= 0 && !line.StartsWith("//") && !line.StartsWith("///") &&
                     (line.Contains("Environment.") || line.Contains("ParseDev(") || line.Contains("IsLocal(")))
                outside.Add(line);
        }
        Assert.True(outside.Count == 0, "Outside #if DEBUG:\n" + string.Join("\n", outside));
    }

    [Fact]
    public void A_host_comes_only_with_the_allowlist_and_a_new_promise()
    {
        var readme = File.ReadAllText(Path.Combine(RepoRoot(), "README.md"));
        if (PoolEndpoint.Host is null)
        {
            // Not live: the promise stays, and the host is nowhere.
            Assert.Contains("It never uploads anything", readme);
            Assert.Null(PoolEndpoint.Resolve(PoolEndpoint.Host, null));
        }
        else
        {
            Assert.Contains(PoolEndpoint.Host, AllowedHosts.All);
            Assert.DoesNotContain("It never uploads anything", readme);
        }
    }

    // ── Map names ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A session saved with real minimap readings (CONTRACT section 0: maps go by the game data's name).</summary>
    private static SessionRecord RawNamesSession() => Session(Now.AddHours(-1),
        [
            Stretch(0, map: "Dungeon: Ant Tunnel I", multiplier: 2),
            Stretch(1, map: "Hidden Street: Lujj'"),
            Stretch(2, map: "Unknown map"),
            Stretch(3, map: "Victoria Road: The Rain-Forest East of He"),
        ],
        [MapLine("D unoeon: Ant Tunnel I"), MapLine("Hidden Street: Lilli'"), MapLine("Unknown map"), MapLine("Victoria Road: Henesys")],
        new SessionKills
        {
            ExpAmountsByMap = Amounts(("Dungeon: Ant Tunnel I", 10)),
            PartyAmountsByMap = Amounts(("Dunoeon: Ant Tunnel I", 1)),
        }) with { GameData = "3.1" };

    private static List<string?> MapsIn(IEnumerable<PoolUpload> uploads, string list) =>
        uploads.SelectMany(u => JsonDocument.Parse(u.Body).RootElement.GetProperty(list).EnumerateArray()
            .Select(r => r.GetProperty("map").GetString())).ToList();

    [Fact]
    public void Maps_go_by_the_game_datas_name_and_those_not_recognised_are_left_out_and_counted()
    {
        var built = ContributionBuilder.Contribute(RawNamesSession(), Identity, Now, mapNames: build => build == "3.1" ? TestMaps : null);
        var upload = Assert.Single(built.Uploads);
        Assert.Equal(["Ant Tunnel I", "The Rain-Forest East of Henesys"], MapsIn(built.Uploads, "stretches"));
        Assert.Equal(["Ant Tunnel I", "Henesys"], MapsIn(built.Uploads, "maps"));
        Assert.Equal(2, built.StretchesLeftOut); // Lujj', Unknown map
        Assert.Equal(2, built.MapsLeftOut); // Lilli', Unknown map
        Assert.Empty(PoolContractCheck.Problems(upload.Body, Today));

        // The line's party and EXP event come from the session's records on that map, however each reading was spelled.
        var line = JsonDocument.Parse(upload.Body).RootElement.GetProperty("maps")[0];
        Assert.Equal("party", line.GetProperty("party").GetString());
        Assert.Equal(2, line.GetProperty("expMultiplier").GetDouble());
    }

    [Fact]
    public void Records_of_a_build_whose_names_are_not_at_hand_are_left_out()
    {
        var session = Session(Now, [Stretch(0, gameData: "3.0"), Stretch(1, gameData: "3.1")], []);
        var built = ContributionBuilder.Contribute(session, Identity, Now, mapNames: build => build == "3.1" ? TestMaps : null);
        Assert.Equal(["3.1"], built.Uploads.Select(u => JsonDocument.Parse(u.Body).RootElement.GetProperty("gameData").GetString()));
        Assert.Equal(1, built.StretchesLeftOut);
        // Names of another build than asked for are never used.
        Assert.Empty(ContributionBuilder.Build(Session(Now, [Stretch(0, gameData: "3.0")], []), Identity, Now, mapNames: _ => TestMaps));
    }

    [Fact]
    public void The_preview_counts_what_is_left_out_for_its_map()
    {
        var (pool, _, _) = Pool(new FakeHandler());
        var preview = pool.Preview([RawNamesSession()]);
        Assert.Equal(2, preview.StretchesLeftOut);
        Assert.Equal(2, preview.MapsLeftOut);
        Assert.Equal(["Ant Tunnel I", "The Rain-Forest East of Henesys"], MapsIn(preview.Uploads, "stretches"));
        Assert.Equal("2 stretches and 2 map lines left out: map not recognised", PoolSharing.LeftOut(2, 2));
        Assert.Equal("1 stretch left out: map not recognised", PoolSharing.LeftOut(1, 0));
        Assert.Equal("", PoolSharing.LeftOut(0, 0));
    }

    [Fact]
    public void Until_the_game_data_is_loaded_nothing_is_built_and_sessions_wait()
    {
        GameMapNames? loaded = null;
        var (pool, settings, _) = Pool(new FakeHandler(), mapNames: () => loaded);
        var session = RawNamesSession();
        var preview = pool.Preview([session]);
        Assert.True(preview.WaitingForGameData);
        Assert.Empty(preview.Uploads);
        Assert.Null(pool.QuestionDue([session])); // asked once there is something to show

        // Switched on meanwhile: the previewed session isn't done, it is built once the names are there.
        Assert.True(pool.Enable(preview));
        Assert.Equal(0, pool.Enqueue([session]));
        Assert.True(settings.Pool.SentThrough < session.Started);
        loaded = TestMaps;
        Assert.Equal(1, pool.Enqueue([session]));
        Assert.Equal(session.Started, settings.Pool.SentThrough);
        Assert.Contains("left out: map not recognised", File.ReadAllText(pool.Queue.LogPath));
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root (MapleTracker.slnx) not found.");
    }
}
