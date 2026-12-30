using System.Text.Json;
using System.Text.Json.Nodes;
using static MapleTracker.Aggregate.Tests.Fixture;

namespace MapleTracker.Aggregate.Tests;

/// <summary>
/// Map names in uploads (CONTRACT section 1): the app sends the game data's bare name; the aggregator also takes "Street: Name"
/// and names equal but for spaces, case and l/I/1, from older or other clients. Anything else is unknown, never guessed.
/// </summary>
public sealed class MapNameTests : IDisposable
{
    private readonly Fixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private AggregateOutput Run(IEnumerable<ExportLine> lines) =>
        new Aggregator(_fixture.Game(), new AggregateOptions { GeneratedAt = new DateTimeOffset(2026, 12, 30, 4, 0, 0, TimeSpan.Zero) }).Run(lines);

    private static JsonNode File(AggregateOutput o, string path) => JsonSerializer.SerializeToNode(o.Files[path], Json.Options)!;

    private static string P(int n) => Hex32(2000 + n);

    [Theory]
    [InlineData("Victoria Road: Pig Beach", "Pig Beach")]
    [InlineData("Victoria Raod: Pig Beach", "Pig Beach")] // the street doesn't name the map
    [InlineData("Victoria Road:PigBeach", "Pig Beach")]
    [InlineData("pig beach", "Pig Beach")]
    [InlineData("Pig Beach", "Pig Beach")]
    [InlineData("Maple Road: Mushroom Town", "Mushroom Town")] // a name of two maps: one name
    [InlineData("Victoria Road: Pig Beac", null)] // a guess: the app's to make
    [InlineData("Unknown map", null)]
    public void The_game_index_names_a_map_only_when_sure(string name, string? expected) =>
        Assert.Equal(expected, _fixture.Game().CanonicalMap(name));

    [Fact]
    public void Street_and_name_counts_as_the_map_and_a_misread_name_stays_unknown()
    {
        var spellings = new[] { "Pig Beach", "Victoria Road: Pig Beach", "Victoria Road: pig beach", "Pig Beach" };
        var lines = new List<ExportLine>();
        for (var i = 0; i < 4; i++)
        {
            lines.Add(Stretch(P(i), spellings[i], new() { ["Pig"] = 100 }, [new("Pig's Head", 40, 40)], day: $"2026-12-2{i}"));
            lines.Add(Stat(P(i), spellings[i], 5, 60, 10000, day: $"2026-12-2{i}"));
        }
        lines.Add(Stat(P(1), "Victoria Road: Pig Beac", 5, 60, 10000));
        var o = Run(lines);

        var row = File(o, "training.json")["rows"]!.AsArray().Single(r => (string)r!["map"]! == "pig-beach" && (string)r["job"]! == "all")!;
        Assert.Equal(4, (int)row["players"]!);
        Assert.Equal(400, (long)File(o, "drop-rates.json")["monsters"]!["Pig"]!["kills"]!);
        Assert.Equal("Pig Beach", (string)File(o, "maps/pig-beach.json")["name"]!);
        var report = JsonSerializer.SerializeToNode(o.Report, Json.Options)!;
        var unknown = Assert.Single(report["unknownNames"]!.AsArray())!;
        Assert.Equal("Victoria Road: Pig Beac", (string)unknown["name"]!); // as sent
    }

    [Fact]
    public void Dummy_data_with_raw_map_names_gives_the_same_totals()
    {
        var game = _fixture.Game();
        var dummy = new DummyGenerator(game, new DummyOptions { Installs = 40, Days = 20, Seed = 7, EndDay = new DateOnly(2026, 12, 29) }).Generate();
        var raw = RawMapNames.Apply(dummy.Contributions, game, share: 0.3, seed: 7);
        Assert.Equal(raw, RawMapNames.Apply(dummy.Contributions, game, share: 0.3, seed: 7)); // deterministic

        var maps = raw.SelectMany(line =>
        {
            var upload = JsonNode.Parse(line)!;
            return new[] { upload["stretches"], upload["maps"] }.OfType<JsonArray>().SelectMany(a => a).Select(r => (string)r!["map"]!);
        }).ToList();
        var rawShare = maps.Count(m => m.Contains(':')) / (double)maps.Count;
        Assert.InRange(rawShare, 0.15, 0.4);

        var clean = new Aggregator(game, new AggregateOptions { GeneratedAt = DateTimeOffset.UnixEpoch }).Run(Ingest.FromContributions(dummy.Contributions).Lines);
        var mixed = new Aggregator(game, new AggregateOptions { GeneratedAt = DateTimeOffset.UnixEpoch }).Run(Ingest.FromContributions(raw).Lines);
        foreach (var file in new[] { "training.json", "drop-rates.json" })
            Assert.Equal(File(clean, file).ToJsonString(), File(mixed, file).ToJsonString());
        var unknownMaps = JsonSerializer.SerializeToNode(mixed.Report, Json.Options)!["unknownNames"]!.AsArray().Where(u => (string)u!["kind"]! == "map");
        Assert.Empty(unknownMaps);
    }
}
