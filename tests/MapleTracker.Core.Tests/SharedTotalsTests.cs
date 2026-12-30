using System.Net;
using System.Text.RegularExpressions;
using MapleTracker.Core.Network;
using MapleTracker.Core.Sharing.Totals;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>Everyone's totals, downloaded by the app: docs/shared-data/APP-CLIENT.md, "Downloading the totals".</summary>
public sealed class SharedTotalsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mct-shared-tests", Guid.NewGuid().ToString("N"));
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

    private const string DropsJson =
        """{"generatedAt":"2026-12-30T04:00:00Z","gameData":"3.1","monsters":{"Curse Eye":{"kills":41200,"players":12,"fullLoot":false,"drops":[["Curse Eye Tail",0.278,0.256,0.294],["Mesos",0.62,0.61,0.63]]},"Old":{"kills":10,"drops":[["Thing",0.5,0.1,0.9]]}}}""";

    private const string TrainingJson =
        """
        {"generatedAt":"2026-12-30T04:00:00Z","gameData":"3.1",
         "maps":{"forest-up-north-ix":{"name":"Forest Up North IX","street":"Victoria Road","monsters":["curse-eye"]},
                 "pig-beach":{"name":"Pig Beach","street":"Victoria Road","monsters":["ribbon-pig"]}},
         "rows":[
          {"map":"forest-up-north-ix","levelBand":35,"job":"all","party":"solo","players":7,"days":12,"hours":31.2,
           "expPerHour":{"median":152000,"low":120000,"high":180000},"expApproximate":false},
          {"map":"forest-up-north-ix","levelBand":35,"job":"all","party":"party","players":5,"days":4,"hours":9,
           "expPerHour":{"median":99000,"low":90000,"high":110000},"expApproximate":false},
          {"map":"forest-up-north-ix","levelBand":35,"job":"warriors","party":"solo","players":4,"days":5,"hours":12,
           "expPerHour":{"median":140000,"low":130000,"high":150000},"expApproximate":false},
          {"map":"forest-up-north-ix","levelBand":35,"job":"fighter","party":"solo","players":3,"days":3,"hours":8,
           "expPerHour":{"median":160000,"low":150000,"high":170000},"expApproximate":true},
          {"map":"forest-up-north-ix","levelBand":40,"job":"fighter","party":"solo","players":3,"days":3,"hours":8,
           "expPerHour":null,"expApproximate":false},
          {"map":"forest-up-north-ix","levelBand":40,"job":"all","party":"solo","players":3,"days":3,"hours":8,
           "expPerHour":{"median":170000,"low":160000,"high":180000},"expApproximate":false}
         ]}
        """;

    /// <summary>A fake host: answers each data file with its body and an ETag, and 304 when asked with that ETag.</summary>
    private static FakeHandler Host(Func<HttpRequestMessage, HttpResponseMessage?>? before = null, string etag = "\"v1\"") =>
        new(req =>
        {
            if (before?.Invoke(req) is { } answer) return answer;
            if (req.Headers.IfNoneMatch.Any(t => t.Tag == etag)) return new HttpResponseMessage(HttpStatusCode.NotModified);
            var body = req.RequestUri!.AbsolutePath switch
            {
                "/data/v1/drop-rates.json" => DropsJson,
                "/data/v1/training.json" => TrainingJson,
                _ => null,
            };
            if (body is null) return new HttpResponseMessage(HttpStatusCode.NotFound);
            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
            r.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(etag);
            return r;
        });

    private SharedTotals Totals(FakeHandler handler, string host = "https://pool.test/") =>
        new(new PoolClient(new Uri(host), handler, "test-agent"), _dir, _time);

    // ── Download ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Both_files_are_fetched_kept_and_asked_again_only_after_a_day_with_their_etag()
    {
        var handler = Host();
        var totals = Totals(handler);
        Assert.Equal(SharedRefresh.Fetched, await totals.RefreshAsync());
        Assert.Equal(["/data/v1/drop-rates.json", "/data/v1/training.json"], handler.Requests.Select(r => r.RequestUri!.AbsolutePath));
        Assert.All(handler.Requests, r => Assert.Empty(r.Headers.IfNoneMatch));
        Assert.Equal(41200, totals.DropRates!.Get("Curse Eye")!.Kills);
        Assert.NotNull(totals.Training);

        _time.Advance(TimeSpan.FromHours(23));
        Assert.Equal(SharedRefresh.NotNeeded, await totals.RefreshAsync());
        Assert.Equal(2, handler.Count);

        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(SharedRefresh.Unchanged, await totals.RefreshAsync());
        Assert.Equal(4, handler.Count);
        Assert.All(handler.Requests.Skip(2), r => Assert.Equal("\"v1\"", r.Headers.IfNoneMatch.Single().Tag));
        Assert.Equal(41200, totals.DropRates!.Get("Curse Eye")!.Kills); // a 304 keeps the copy
        Assert.Equal(Now.AddDays(1), totals.CheckedAt);
    }

    [Fact]
    public async Task The_copy_on_disk_is_used_at_the_next_start_without_asking()
    {
        await Totals(Host()).RefreshAsync();
        var handler = Host();
        var again = Totals(handler);
        Assert.NotNull(again.DropRates);
        Assert.NotNull(again.Training);
        Assert.Equal(SharedRefresh.NotNeeded, await again.RefreshAsync());
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task A_copy_from_another_host_is_never_used()
    {
        await Totals(Host()).RefreshAsync();
        var handler = Host();
        var other = Totals(handler, "https://other.test/");
        Assert.Null(other.DropRates);
        await other.RefreshAsync();
        Assert.All(handler.Requests, r => Assert.Empty(r.Headers.IfNoneMatch)); // not the other host's ETag either
    }

    [Fact]
    public async Task Without_a_host_nothing_is_asked_and_nothing_is_read_from_disk()
    {
        await Totals(Host()).RefreshAsync();
        var none = new SharedTotals(null, _dir, _time);
        Assert.False(none.Available);
        Assert.Equal(SharedRefresh.Unavailable, await none.RefreshAsync());
        Assert.Null(none.DropRates);
        Assert.Null(none.Training);
    }

    [Fact]
    public void Release_builds_without_a_host_have_no_client()
    {
        Assert.Null(PoolEndpoint.Host);
#if !DEBUG
        Assert.Null(PoolEndpoint.Current);
        Assert.Null(PoolClient.Create("ua"));
#endif
        Assert.Null(PoolEndpoint.Resolve(PoolEndpoint.Host, devOverride: null));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Found)] // a redirect is not followed
    public async Task A_failure_is_tried_again_after_an_hour_and_keeps_the_copy(HttpStatusCode status)
    {
        await Totals(Host()).RefreshAsync();
        _time.Advance(TimeSpan.FromDays(1));
        var failing = true;
        var handler = Host(_ => failing ? new HttpResponseMessage(status) { Headers = { Location = new Uri("https://elsewhere.test/") } } : null);
        var totals = Totals(handler);
        Assert.Equal(SharedRefresh.Failed, await totals.RefreshAsync());
        Assert.NotNull(totals.Problem);
        Assert.NotNull(totals.DropRates);
        Assert.Equal(2, handler.Count);
        Assert.DoesNotContain(handler.Requests, r => r.RequestUri!.Host != "pool.test");

        _time.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(SharedRefresh.NotNeeded, await totals.RefreshAsync());
        Assert.Equal(2, handler.Count);
        failing = false;
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(SharedRefresh.Unchanged, await totals.RefreshAsync());
        Assert.Null(totals.Problem);
    }

    [Fact]
    public async Task An_answer_that_isnt_a_totals_file_is_a_failure_not_an_empty_table()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>hi</html>") });
        var totals = Totals(handler);
        Assert.Equal(SharedRefresh.Failed, await totals.RefreshAsync());
        Assert.Null(totals.DropRates);
        Assert.False(Directory.Exists(_dir) && Directory.EnumerateFiles(_dir).Any());
    }

    [Fact]
    public async Task No_connection_is_a_failure()
    {
        var totals = Totals(new FakeHandler(_ => throw new HttpRequestException("down")));
        Assert.Equal(SharedRefresh.Failed, await totals.RefreshAsync());
        Assert.Contains("Couldn't reach", totals.Problem);
    }

    // ── The client: exactly these GETs ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_get_asks_only_for_the_two_files_and_sends_no_secret_and_no_body()
    {
        Assert.Equal(["drop-rates.json", "training.json"], PoolClient.DataFiles);
        var handler = Host();
        using var client = new PoolClient(new Uri("https://pool.test/"), handler, "ua");
        foreach (var bad in new[] { "meta.json", "../api/v1/admin/export", "maps/pig-beach.json", "drop-rates.json?x=1", "" })
            await Assert.ThrowsAsync<NetworkPolicyException>(() => client.GetDataAsync(bad, null));
        Assert.Equal(0, handler.Count);

        var answer = await client.GetDataAsync("training.json", null);
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://pool.test/data/v1/training.json", request.RequestUri!.AbsoluteUri);
        Assert.Null(request.Content);
        Assert.False(request.Headers.Contains("X-Install-Secret"));
        Assert.Equal(["Accept", "User-Agent"], request.Headers.Select(h => h.Key).Order());
    }

    [Fact]
    public async Task A_file_over_the_cap_is_refused()
    {
        var big = new string('x', PoolClient.MaxDataBytes + 1);
        using var client = new PoolClient(new Uri("https://pool.test/"), new FakeHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(big) }), "ua");
        await Assert.ThrowsAsync<NetworkPolicyException>(() => client.GetDataAsync("training.json", null));
        var totals = new SharedTotals(new PoolClient(new Uri("https://pool.test/"), new FakeHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(big) }), "ua"), _dir, _time);
        Assert.Equal(SharedRefresh.Failed, await totals.RefreshAsync());
    }

    [Fact]
    public void The_pool_client_has_one_get_one_post_and_one_delete_and_only_the_totals_read_them()
    {
        var root = PoolSharingTests.RepoRoot();
        var client = File.ReadAllText(Path.Combine(root, "src", "MapleTracker.Core", "Network", "PoolClient.cs"));
        Assert.Equal(["HttpMethod.Delete", "HttpMethod.Get", "HttpMethod.Post"],
            Regex.Matches(client, @"HttpMethod\.\w+").Select(m => m.Value).Order());
        // The GET's path is DataPath and a name from DataFiles, nothing else.
        Assert.Matches(@"new Uri\(_base, DataPath \+ file\)", client);
        Assert.Matches(@"if \(!DataFiles\.Contains\(file", client);
        var callers = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && File.ReadAllText(f).Contains("GetDataAsync("))
            .Select(f => Path.GetFileName(f)).Order().ToList();
        Assert.Equal(["PoolClient.cs", "SharedTotals.cs"], callers);
    }

    // ── What the files say ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Drop_rates_carry_players_and_full_loot_when_the_file_has_them()
    {
        var rates = SharedDropRates.Parse(DropsJson)!;
        Assert.Equal("3.1", rates.GameData);
        var eye = rates.Get("curse eye")!;
        Assert.Equal((12, false), (eye.Players, eye.FullLoot));
        Assert.Equal(0.278, eye.Drop("Curse Eye Tail")!.Rate);
        var old = rates.Get("Old")!;
        Assert.Equal((null, null), (old.Players, old.FullLoot));
        Assert.Null(SharedDropRates.Parse("<html/>"));
        Assert.Null(SharedDropRates.Parse("""{"gameData":"3.1"}"""));
    }

    [Theory]
    [InlineData(37, "fighter", "fighter", "Fighter", 160000)] // the character's own job
    [InlineData(35, "spearman", "warriors", "Warriors", 140000)] // no row for the job: its group
    [InlineData(39, "cleric", "all", "all classes", 152000)] // no row for job or group: all classes
    [InlineData(36, null, "all", "all classes", 152000)] // job not read yet
    [InlineData(42, "fighter", "all", "all classes", 170000)] // the job's row has no EXP/h
    public void The_comparison_takes_the_band_and_the_closest_class_with_a_row(int level, string? job, string rowJob, string who, double median)
    {
        var c = SharedTraining.Parse(TrainingJson)!.Compare("Forest Up North IX", level, job)!;
        Assert.Equal((rowJob, who, median), (c.Job, c.Who, c.Exp.Median));
        Assert.Equal(SharedTraining.BandOf(level), c.LevelBand);
        Assert.Equal("solo", c.Row.Party);
    }

    [Fact]
    public void The_comparison_reads_as_one_line_with_the_range_on_hover()
    {
        var t = SharedTraining.Parse(TrainingJson)!;
        Assert.Equal("Everyone at level 35–39 as Warriors: 140K EXP/h (typical), you: 120K", t.Compare("Forest Up North IX", 37, "page")!.Line(120000));
        Assert.Equal("Everyone at level 35–39 (all classes): 152K EXP/h (typical)", t.Compare("Forest Up North IX", 37, null)!.Line(null));
        Assert.Equal("Everyone at level 35–39 as Fighter: ≈ 160K EXP/h (typical)", t.Compare("Forest Up North IX", 37, "fighter")!.Line(0));
        Assert.Contains("between 120K and 180K", t.Compare("Forest Up North IX", 37, null)!.Details);
        Assert.Contains("7 players, 31.2 h", t.Compare("Forest Up North IX", 37, null)!.Details);
    }

    [Fact]
    public void No_comparison_without_a_row_the_map_or_the_level()
    {
        var t = SharedTraining.Parse(TrainingJson)!;
        Assert.Null(t.Compare("Forest Up North IX", 50, "fighter")); // no row at that band
        Assert.Null(t.Compare("Pig Beach", 12, null)); // the map, but no rows
        Assert.Null(t.Compare("Somewhere Else", 37, null));
        Assert.Null(t.Compare("Forest Up North IX", null, null));
        Assert.Null(t.Compare(null, 37, null));
        Assert.NotNull(t.Compare("forest up north ix", 37, null)); // spelled as the minimap reads it
        Assert.Equal("Forest Up North IX", t.Compare("Victoria Road: Forest Up North IX", 37, null)!.MapName); // with its region
        Assert.Equal("1–4", SharedTraining.BandText(0));
        Assert.Equal("35–39", SharedTraining.BandText(35));
    }
}
