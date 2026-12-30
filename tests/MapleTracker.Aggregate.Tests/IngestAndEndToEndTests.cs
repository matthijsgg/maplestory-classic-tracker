using System.Text.Json;
using System.Text.Json.Nodes;

namespace MapleTracker.Aggregate.Tests;

public sealed class IngestTests
{
    private static readonly string Secret = new('a', 64);

    private static JsonObject Upload(string install = "0123456789abcdef0123456789abcdef", string? secret = null, params JsonObject[] stretches) => new()
    {
        ["schema"] = 1, ["install"] = install, ["tracker"] = "0.5.0", ["gameData"] = "3.1", ["job"] = null,
        ["stretches"] = new JsonArray(stretches.Select(s => (JsonNode)s).ToArray()), ["maps"] = new JsonArray(), ["_secret"] = secret ?? Secret,
    };

    private static JsonObject Stretch(string id, string day = "2026-12-20", int kills = 10, int times = 3) =>
        JsonNode.Parse(Json.Write(new StretchRecord
        {
            Id = $"{new string('b', 32)}-{id}", Day = day, Map = "Pig Beach", LevelBand = 5, Party = "solo", FullLoot = true,
            Kills = new() { ["Pig"] = kills }, MissedKills = 0, Drops = [new DropEntry("Pig's Head", times, times)],
        }))!.AsObject();

    private static IngestResult Ingest(params JsonObject[] uploads) =>
        Aggregate.Ingest.FromContributions(uploads.Select(u => u.ToJsonString()));

    [Fact]
    public void An_unknown_field_anywhere_refuses_the_whole_upload()
    {
        var extra = Stretch("1");
        extra["lootFilter"] = true;
        var r = Ingest(Upload(stretches: [Stretch("0"), extra]));
        Assert.Equal(0, r.Accepted);
        var refused = Assert.Single(r.RefusedUploads);
        Assert.Equal(400, refused.Status);
        Assert.Contains("lootFilter", refused.Error);
    }

    [Fact]
    public void Pickups_beyond_what_the_kills_allow_refuse_only_that_record()
    {
        var r = Ingest(Upload(stretches: [Stretch("0"), Stretch("1", kills: 2, times: 12)]));
        Assert.Equal(1, r.Accepted);
        Assert.Equal("drops exceed kills", Assert.Single(r.Rejected).Reason);
    }

    [Fact]
    public void A_nullable_field_left_out_refuses_the_record()
    {
        var s = Stretch("0");
        s.Remove("missedKills");
        var r = Ingest(Upload(stretches: [s]));
        Assert.Equal("missedKills", Assert.Single(r.Rejected).Reason);
    }

    [Fact]
    public void Duplicates_count_once_and_upload_days_are_counted_per_install()
    {
        var first = Upload(stretches: [Stretch("0", day: "2026-12-20")]);
        var r = Ingest(first, first, Upload(stretches: [Stretch("1", day: "2026-12-21")]));
        Assert.Equal(2, r.Accepted);
        Assert.Equal(1, r.Duplicates);
        Assert.All(r.Lines, l => Assert.Equal(2, l.InstallDays));
        Assert.Equal([1L, 2L], r.Lines.Select(l => l.Seq).ToArray());
        Assert.False(r.Lines[0].Record.TryGetProperty("_secret", out _));
    }

    [Fact]
    public void Another_secret_for_a_known_install_is_refused()
    {
        var r = Ingest(Upload(stretches: [Stretch("0")]), Upload(secret: new string('c', 64), stretches: [Stretch("1")]));
        Assert.Equal(403, Assert.Single(r.RefusedUploads).Status);
    }

    [Fact]
    public void Jobs_are_the_ones_the_app_reads_with_the_same_names_groups_and_tiers()
    {
        // The app stamps uploads with MapleTracker.Core's JobNames keys (the class reader); the totals must use the same.
        Assert.Equal(
            MapleTracker.Core.Characters.JobNames.All.Select(j => (j.Key, j.Name, j.Group, j.Tier)),
            Jobs.All.Select(j => (j.Key, j.Name, j.Group, j.Tier)));
        Assert.Equal(MapleTracker.Core.Characters.JobNames.Groups.Select(g => (g.Key, g.Name)), Jobs.Groups.Select(g => (g.Key, g.Name)));
    }

    [Fact]
    public void Seeding_says_the_newest_record_day_and_private_lists_stay_out_of_public()
    {
        var body = """{"stretches":[{"day":"2026-12-20"},{"day":"2026-12-22"}],"maps":[{"day":"2026-12-21"},{"day":"bad"}]}""";
        Assert.Equal("2026-12-22", Cli.ReceivedDay(body));
        Assert.Null(Cli.ReceivedDay("""{"stretches":[],"maps":[]}"""));
        var web = Path.Combine(Path.GetTempPath(), "w", "web");
        Assert.Equal(Path.Combine(web, "public"), Cli.DefaultBeside(Path.Combine(web, "public", "data", "v1")));
        Assert.Equal(Path.Combine(web, "aggregate-private"), Cli.DefaultPrivate(Path.Combine(web, "public", "data", "v1")));
        var other = Path.Combine(Path.GetTempPath(), "w", "out");
        Assert.Equal(other, Cli.DefaultPrivate(Path.Combine(other, "data", "v1")));
    }

    [Fact]
    public void Seeding_refuses_other_hosts_than_this_pc()
    {
        Assert.True(Cli.IsLocal(new Uri("http://localhost:8787")));
        Assert.True(Cli.IsLocal(new Uri("http://127.0.0.1:8787")));
        Assert.False(Cli.IsLocal(new Uri("https://pool.example.workers.dev")));
        var (body, secret) = Cli.SplitSecret(Upload(stretches: [Stretch("0")]).ToJsonString());
        Assert.Equal(Secret, secret);
        Assert.DoesNotContain("_secret", body);
    }
}

public sealed class EndToEndTests : IDisposable
{
    private readonly Fixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private DummyResult Dummy() => new DummyGenerator(_fixture.Game(), new DummyOptions
    {
        Installs = 40, Days = 20, Seed = 7, EndDay = new DateOnly(2026, 12, 29),
    }).Generate();

    [Fact]
    public void The_same_seed_gives_the_same_data()
    {
        var a = Dummy();
        var b = Dummy();
        Assert.Equal(a.Contributions, b.Contributions);
        Assert.Equal(a.Truth.ToJsonString(), b.Truth.ToJsonString());
    }

    [Fact]
    public void Dummy_data_through_the_server_rules_and_the_aggregator_finds_the_true_rates_and_holds_the_cheats()
    {
        var dummy = Dummy();
        var truth = dummy.Truth;
        var cases = truth["cases"]!;
        var ingest = Ingest.FromContributions(dummy.Contributions);
        Assert.Contains(ingest.Rejected, r => r.Reason == "drops exceed kills" && r.Id == (string)cases["refused"]![0]!["id"]!);
        Assert.Contains(ingest.RefusedUploads, r => r.Status == 400 && r.Error.Contains("lootFilter"));
        Assert.True(ingest.Duplicates >= (int)cases["duplicates"]!["uploads"]!);

        var output = new Aggregator(_fixture.Game()).Run(ingest.Lines);
        var held = output.Held.Select(h => h.Install).ToList();
        Assert.Contains((string)cases["cheater"]!["install"]!, held);
        Assert.Contains((string)cases["expCheater"]!["install"]!, held);
        Assert.True(held.Count <= 3, $"Held: {string.Join("; ", output.Held.Select(h => h.Reasons[0]))}");

        var report = JsonSerializer.SerializeToNode(output.Report, Json.Options)!;
        Assert.True((int)report["excluded"]!["install with one upload day"]! > 0);
        Assert.Equal((string)cases["unknownMonster"]!["name"]!, (string)report["unknownNames"]![0]!["name"]!);

        // Every published rate whose true rate is known, and that rests on enough drops, should have it in its 95% range.
        var rates = JsonSerializer.SerializeToNode(output.Files["drop-rates.json"], Json.Options)!["monsters"]!.AsObject();
        int checkedRates = 0, covered = 0;
        foreach (var (mob, entry) in rates)
            foreach (var d in entry!["drops"]!.AsArray())
            {
                var item = (string)d![0]!;
                if (truth["drops"]![mob]?[item] is not { } t) continue;
                var trueRate = (double)t;
                if ((double)entry["kills"]! * trueRate < 20) continue;
                checkedRates++;
                if ((double)d[2]! <= trueRate && trueRate <= (double)d[3]!) covered++;
            }
        Assert.True(checkedRates >= 15, $"only {checkedRates} rates to check");
        Assert.True(covered >= 0.9 * checkedRates, $"{covered} of {checkedRates} ranges cover the true rate");

        // EXP/h: the medians are near the true rate of a typical player.
        var rows = JsonSerializer.SerializeToNode(output.Files["training.json"], Json.Options)!["rows"]!.AsArray();
        var ratios = rows.Where(r => (string)r!["party"]! == "solo" && r["expPerHour"] is not null)
            .Select(r => (Row: r!, Key: $"{r!["map"]}|{r["levelBand"]}|{r["job"]}"))
            .Where(x => truth["expPerHour"]![x.Key] is not null)
            .Select(x => (double)x.Row["expPerHour"]!["median"]! / (double)truth["expPerHour"]![x.Key]!).ToList();
        Assert.NotEmpty(ratios);
        Assert.InRange(Stats.Median(ratios), 0.85, 1.15);
    }
}
