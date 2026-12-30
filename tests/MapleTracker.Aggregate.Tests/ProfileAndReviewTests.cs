using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static MapleTracker.Aggregate.Tests.Fixture;

namespace MapleTracker.Aggregate.Tests;

/// <summary>The rule profiles (CONTRACT §4.9): standard by default, small for a few friends, single values on top.</summary>
public sealed class ProfileTests : IDisposable
{
    private readonly Fixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static readonly DateTimeOffset At = new(2026, 12, 30, 4, 0, 0, TimeSpan.Zero);

    private AggregateOutput Run(IEnumerable<ExportLine> lines, AggregateOptions? rules = null) =>
        new Aggregator(_fixture.Game(), (rules ?? AggregateOptions.Standard) with { GeneratedAt = At }).Run(lines);

    private static JsonNode File(AggregateOutput o, string path) => JsonSerializer.SerializeToNode(o.Files[path], Json.Options)!;

    private static JsonArray Rows(AggregateOutput o) => File(o, "training.json")["rows"]!.AsArray();

    private static string P(int n) => Hex32(2000 + n);

    private static AggregateOptions Parse(params string[] args) => Cli.Rules(Options.Parse(args));

    [Fact]
    public void The_defaults_are_the_standard_rules_and_meta_says_so()
    {
        var r = Parse();
        Assert.Same(AggregateOptions.Standard, r);
        Assert.Equal((3, 2, 5, 2, true, true), (r.MinPlayers, r.MinDays, r.ThinPlayers, r.NewInstallDays, r.HoldOutliers, r.Cap));
        var meta = File(Run([Stat(P(1), "Pig Beach", 5, 60, 10_000)]), "meta.json");
        Assert.Equal("standard", (string)meta["profile"]!);
        Assert.Equal(3, (int)meta["minPlayers"]!);
        Assert.Equal(2, (int)meta["minDays"]!);
        Assert.Equal(5, (int)meta["thinPlayers"]!);
        Assert.Equal(2, (int)meta["newInstallDays"]!);
        Assert.True((bool)meta["holdOutliers"]!);
        Assert.Equal(0.25, (double)meta["maxShare"]!);
    }

    [Fact]
    public void The_small_profile_shows_one_players_numbers_from_their_first_day()
    {
        // One player, one day, one upload day: nothing under the standard rules, a row under the small ones.
        ExportLine[] lines = [Stat(P(1), "Pig Beach", 5, 90, 30_000, installDays: 1)];
        Assert.Empty(Rows(Run(lines)));

        var o = Run(lines, Parse("--profile", "small"));
        var row = Assert.Single(Rows(o), r => (string)r!["job"]! == "all")!;
        Assert.Equal(1, (int)row["players"]!);
        Assert.Equal(1.5, (double)row["hours"]!);
        Assert.Equal(20_000, (double)row["expPerHour"]!["median"]!);
        Assert.True(o.Files.ContainsKey("maps/pig-beach.json"));
        var meta = File(o, "meta.json");
        Assert.Equal("small", (string)meta["profile"]!);
        Assert.Equal((1, 1, 2, 1), ((int)meta["minPlayers"]!, (int)meta["minDays"]!, (int)meta["thinPlayers"]!, (int)meta["newInstallDays"]!));
        Assert.False((bool)meta["holdOutliers"]!);
        Assert.Null(meta["maxShare"]);
    }

    [Fact]
    public void Without_holding_an_outlier_is_listed_as_a_warning_and_still_counted()
    {
        var lines = new List<ExportLine>();
        for (var i = 0; i < 5; i++) lines.Add(Stat(P(i), "Pig Beach", 5, 60, 100_000 + i * 5_000, day: $"2026-12-2{i}"));
        lines.Add(Stat(P(9), "Pig Beach", 5, 60, 400_000));

        var held = Assert.Single(Run(lines).Held);
        Assert.True(held.LeftOut);

        var o = Run(lines, Parse("--outliers", "off"));
        var warned = Assert.Single(o.Held);
        Assert.Equal(P(9), warned.Install);
        Assert.False(warned.LeftOut);
        Assert.Equal(6, (int)Rows(o).First(r => (string)r!["job"]! == "all")!["players"]!);
        Assert.Equal("custom", (string)File(o, "meta.json")["profile"]!);
    }

    [Fact]
    public void The_exp_outlier_test_still_needs_three_others_with_a_lower_threshold()
    {
        // One other player only: under min-players 1 the test must not judge (a 2-player pool would hold one of them).
        var o = Run([Stat(P(1), "Pig Beach", 5, 60, 100_000), Stat(P(2), "Pig Beach", 5, 60, 900_000)], Parse("--profile", "small"));
        Assert.Empty(o.Held);
    }

    [Fact]
    public void Without_the_cap_one_install_counts_in_full()
    {
        var records = new List<Aggregator.M>();
        for (var i = 0; i < 10; i++)
            records.Add(new Aggregator.M("a", null, new MapleTracker.Aggregate.MapStatRecord { Id = $"a{i}", Day = $"2026-12-1{i}", PlayMinutes = 60 }));
        foreach (var p in new[] { "b", "c", "d" })
            records.Add(new Aggregator.M(p, null, new MapleTracker.Aggregate.MapStatRecord { Id = p, Day = "2026-12-20", PlayMinutes = 60 }));
        var capped = new Aggregator(_fixture.Game()).HourWeights(records);
        Assert.Contains(capped.Values, w => w < 1);
        var free = new Aggregator(_fixture.Game(), Parse("--cap", "off")).HourWeights(records);
        Assert.All(free.Values, w => Assert.Equal(1, w));
    }

    [Fact]
    public void Single_values_go_on_top_of_a_profile_and_make_it_custom()
    {
        var r = Parse("--profile", "small", "--min-players", "2", "--thin-players", "3");
        Assert.Equal(("custom", 2, 1, 3, 1, false, false), (r.Profile, r.MinPlayers, r.MinDays, r.ThinPlayers, r.NewInstallDays, r.HoldOutliers, r.Cap));
        Assert.Equal("small", Parse("--profile", "SMALL", "--min-players", "1").Profile); // the same values: still small
        Assert.Equal(1, Parse("--new-install-days", "1").NewInstallDays);
    }

    [Theory]
    [InlineData("--profile", "large")]
    [InlineData("--min-players", "0")]
    [InlineData("--min-days", "x")]
    [InlineData("--outliers", "maybe")]
    [InlineData("--cap")]
    public void Bad_rule_options_are_refused(params string[] args) => Assert.Throws<ArgumentException>(() => Parse(args));

    [Fact]
    public void The_token_comes_from_the_environment_unless_given_for_a_local_worker()
    {
        Assert.Equal("from-env", Cli.Token(Options.Parse([]), " from-env "));
        Assert.Equal("dev-admin-token", Cli.Token(Options.Parse(["--token", "dev-admin-token"]), "from-env"));
        var ex = Assert.Throws<ArgumentException>(() => Cli.Token(Options.Parse([]), null));
        Assert.Contains(Cli.TokenVariable, ex.Message);
    }
}

/// <summary>The review command, against a fake Worker.</summary>
public sealed class ReviewTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mct-review-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string Url = "https://pool.example";
    private const string Token = "secret-admin-token-for-tests";
    private static readonly string Cheater = Hex32(77);
    private static readonly string Other = Hex32(78);

    private string HeldFile(bool leftOut = true)
    {
        var path = Path.Combine(_dir, "held.json");
        System.IO.File.WriteAllText(path, $$"""
            {"generatedAt":"2026-12-30T03:31:00Z","gameData":"3.1","held":[
              {"install":"{{Cheater}}","reasons":["picked up Pig's Ribbon 120 times where everyone's rates expect 12"],"leftOut":{{(leftOut ? "true" : "false")}}}]}
            """);
        return path;
    }

    private sealed class FakeWorker : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Auth, string? Body)> Requests { get; } = [];
        public HttpStatusCode StatusAnswer { get; init; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(), body));
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/api/v1/admin/installs")
                return Json(HttpStatusCode.OK, $$"""
                    [{"id":"{{Cheater}}","firstDay":"2026-12-01","lastDay":"2026-12-29","days":12,"uploads":30,"status":"ok"},
                     {"id":"{{Other}}","firstDay":"2026-12-02","lastDay":"2026-12-03","days":2,"uploads":2,"status":"held"}]
                    """);
            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/status", StringComparison.Ordinal))
                return StatusAnswer == HttpStatusCode.OK
                    ? Json(HttpStatusCode.OK, $$"""{"id":"{{Cheater}}","status":"banned"}""")
                    : Json(StatusAnswer, """{"error":"no such install"}""");
            return Json(HttpStatusCode.NotFound, """{"error":"not found"}""");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static async Task<(int Code, string Text)> Run(FakeWorker? worker, string? token, params string[] args)
    {
        var output = new StringWriter();
        var code = await Review.RunAsync(Options.Parse(args), output, token, worker);
        return (code, output.ToString());
    }

    [Fact]
    public async Task Lists_held_installs_with_their_reasons_in_plain_lines_without_a_server()
    {
        var (code, text) = await Run(null, null, "--held", HeldFile());
        Assert.Equal(0, code);
        Assert.Contains("Held by the aggregator", text);
        Assert.Contains($"{Cheater}  left out", text);
        Assert.Contains("picked up Pig's Ribbon 120 times", text);

        (_, text) = await Run(null, null, "--held", HeldFile(leftOut: false));
        Assert.Contains("warning only, still counted", text);
    }

    [Fact]
    public async Task With_the_server_it_shows_each_installs_status_using_the_token_from_the_environment()
    {
        var worker = new FakeWorker();
        var (code, text) = await Run(worker, Token, "--held", HeldFile(), "--from", Url);
        Assert.Equal(0, code);
        var request = Assert.Single(worker.Requests);
        Assert.Equal((HttpMethod.Get, "/api/v1/admin/installs", $"Bearer {Token}"), (request.Method, request.Path, request.Auth));
        Assert.Contains($"{Other}  held", text);
        Assert.Contains($"{Cheater}  in held.json; on the server: ok, 12 day(s), 30 upload(s)", text);
        Assert.DoesNotContain(Token, text);
    }

    [Theory]
    [InlineData("--ban", "banned")]
    [InlineData("--release", "ok")]
    [InlineData("--hold", "held")]
    public async Task An_action_posts_the_status(string flag, string status)
    {
        var worker = new FakeWorker();
        var (code, text) = await Run(worker, Token, "--from", Url + "/ignored/path", flag, Cheater);
        Assert.Equal(0, code);
        var request = Assert.Single(worker.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"/api/v1/admin/installs/{Cheater}/status", request.Path);
        Assert.Equal($"Bearer {Token}", request.Auth);
        Assert.Equal($$"""{"status":"{{status}}"}""", request.Body);
        Assert.Contains($"{Cheater} is now {status}", text);
    }

    [Fact]
    public async Task A_refused_action_says_why_and_fails()
    {
        var worker = new FakeWorker { StatusAnswer = HttpStatusCode.NotFound };
        var (code, text) = await Run(worker, Token, "--from", Url, "--ban", Cheater);
        Assert.Equal(1, code);
        Assert.Contains("404 no such install", text);
    }

    [Fact]
    public async Task The_token_never_comes_from_the_command_line()
    {
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => Run(new FakeWorker(), null, "--from", Url, "--token", Token));
        Assert.Contains(Cli.TokenVariable, ex.Message);
        ex = await Assert.ThrowsAsync<ArgumentException>(() => Run(new FakeWorker(), null, "--from", Url, "--held", HeldFile()));
        Assert.Contains(Cli.TokenVariable, ex.Message);
    }

    [Theory]
    [InlineData("--from", "http://pool.example", "--ban", "00000000000000000000000000000077")] // the token would go in the clear
    [InlineData("--ban", "00000000000000000000000000000077")] // no server
    [InlineData("--from", "https://pool.example", "--ban", "not-an-install")]
    [InlineData("--from", "https://pool.example", "--ban", "00000000000000000000000000000077", "--release", "00000000000000000000000000000078")]
    public async Task Bad_requests_are_refused_before_sending_anything(params string[] args)
    {
        var worker = new FakeWorker();
        await Assert.ThrowsAsync<ArgumentException>(() => Run(worker, Token, args));
        Assert.Empty(worker.Requests);
    }

    [Fact]
    public void Plain_http_is_only_for_this_pc()
    {
        Assert.Equal("http://127.0.0.1:8788/", Review.Base("http://127.0.0.1:8788").ToString());
        Assert.Equal("https://pool.example/", Review.Base("https://pool.example/api").ToString());
    }
}
