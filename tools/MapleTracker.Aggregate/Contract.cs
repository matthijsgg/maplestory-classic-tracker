using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Aggregate;

// The shapes of docs/shared-data/CONTRACT.md that this tool reads and writes. Field order follows the contract.

/// <summary>An upload body (CONTRACT §1), with the dummy data's <c>_secret</c> (§5), which the seeder moves to the header.</summary>
public sealed record Upload
{
    public int Schema { get; init; } = 1;
    public string Install { get; init; } = "";
    public string Tracker { get; init; } = "";
    public string GameData { get; init; } = "";
    public string? Job { get; init; }
    public List<StretchRecord> Stretches { get; init; } = [];
    public List<MapStatRecord> Maps { get; init; } = [];

    [JsonPropertyName("_secret")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Secret { get; init; }
}

/// <summary>A <see cref="DropStretch"/> as uploaded (CONTRACT §1, "stretch").</summary>
public sealed record StretchRecord
{
    public string Id { get; init; } = "";
    public int Version { get; init; } = DropStretch.CurrentVersion;
    public string Day { get; init; } = "";
    public string Map { get; init; } = "";
    public int? LevelBand { get; init; }
    public double ExpMultiplier { get; init; } = 1;
    public string Party { get; init; } = DropStretch.Unknown;
    public bool FullLoot { get; init; }
    public Dictionary<string, long> Kills { get; init; } = new();
    public long UnnamedKills { get; init; }
    public long? MissedKills { get; init; }
    public List<DropEntry> Drops { get; init; } = [];
    public long UnidentifiedDrops { get; init; }
    public long MesoDrops { get; init; }
    public long Mesos { get; init; }

    [JsonIgnore]
    public long KillsRead => Kills.Values.Sum() + UnnamedKills;

    public DropStretch ToDropStretch(string tracker, string gameData) => new()
    {
        Version = Version,
        Id = Id,
        Day = Day,
        Tracker = tracker,
        GameData = gameData,
        Map = Map,
        Level = LevelBand,
        ExpMultiplier = ExpMultiplier,
        Party = Party,
        FullLoot = FullLoot,
        Kills = new Dictionary<string, long>(Kills),
        UnnamedKills = UnnamedKills,
        MissedKills = MissedKills,
        Drops = Drops.Select(d => new DropCount(d.Item, d.Times, d.Quantity)).ToList(),
        UnidentifiedDrops = UnidentifiedDrops,
        MesoDrops = MesoDrops,
        Mesos = Mesos,
    };
}

public sealed record DropEntry(string Item, long Times, long Quantity);

/// <summary>A <see cref="SessionMapRecord"/>, cut down (CONTRACT §1, "mapStat").</summary>
public sealed record MapStatRecord
{
    public string Id { get; init; } = "";
    public string Day { get; init; } = "";
    public string Map { get; init; } = "";
    public int? LevelBand { get; init; }
    public double? ExpMultiplier { get; init; } = 1;
    public string Party { get; init; } = DropStretch.Unknown;
    public double PlayMinutes { get; init; }
    public long Exp { get; init; }
    public bool ExpApproximate { get; init; }
    public long Kills { get; init; }
    public long Mesos { get; init; }
    public long ItemsNpcValue { get; init; }
    public long PotionCost { get; init; }
}

/// <summary>One line of the admin export (CONTRACT §3).</summary>
public sealed record ExportLine
{
    public long Seq { get; init; }
    public string Kind { get; init; } = "";
    public string Install { get; init; } = "";
    public int InstallDays { get; init; }
    public string InstallStatus { get; init; } = "ok";
    public string ReceivedDay { get; init; } = "";
    public string GameData { get; init; } = "";
    public string Tracker { get; init; } = "";
    public string? Job { get; init; }
    public JsonElement Record { get; init; }

    public const string Stretch = "stretch", MapStat = "mapStat";
}

public static class Json
{
    /// <summary>Compact camelCase, nulls written (they mean "not known" in the contract), no escaping of plain text.</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null,
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)
                                            ?? throw new JsonException($"Empty {typeof(T).Name}");

    public static T Read<T>(JsonElement json) => json.Deserialize<T>(Options) ?? throw new JsonException($"Empty {typeof(T).Name}");
}

/// <summary>A job (CONTRACT §7).</summary>
/// <param name="Group">Null for the beginner.</param>
/// <param name="Tier">0 beginner, 1 first job, 2 second, 3 third.</param>
public sealed record Job(string Key, string Name, string? Group, int Tier);

public sealed record JobGroup(string Key, string Name);

public static class Jobs
{
    public static readonly IReadOnlyList<JobGroup> Groups =
    [
        new("warriors", "Warriors"), new("magicians", "Magicians"), new("bowmen", "Bowmen"), new("thieves", "Thieves"),
        new("pirates", "Pirates"),
    ];

    public static readonly IReadOnlyList<Job> All =
    [
        new("beginner", "Beginner", null, 0),
        new("swordsman", "Swordsman", "warriors", 1),
        new("fighter", "Fighter", "warriors", 2),
        new("page", "Page", "warriors", 2),
        new("spearman", "Spearman", "warriors", 2),
        new("crusader", "Crusader", "warriors", 3),
        new("white-knight", "White Knight", "warriors", 3),
        new("dragon-knight", "Dragon Knight", "warriors", 3),
        new("magician", "Magician", "magicians", 1),
        new("fp-wizard", "Wizard (Fire,Poison)", "magicians", 2),
        new("il-wizard", "Wizard (Ice,Lightning)", "magicians", 2),
        new("cleric", "Cleric", "magicians", 2),
        new("fp-mage", "Mage (Fire,Poison)", "magicians", 3),
        new("il-mage", "Mage (Ice,Lightning)", "magicians", 3),
        new("priest", "Priest", "magicians", 3),
        new("archer", "Archer", "bowmen", 1),
        new("hunter", "Hunter", "bowmen", 2),
        new("crossbowman", "Crossbowman", "bowmen", 2),
        new("ranger", "Ranger", "bowmen", 3),
        new("sniper", "Sniper", "bowmen", 3),
        new("rogue", "Rogue", "thieves", 1),
        new("assassin", "Assassin", "thieves", 2),
        new("bandit", "Bandit", "thieves", 2),
        new("hermit", "Hermit", "thieves", 3),
        new("chief-bandit", "Chief Bandit", "thieves", 3),
        new("pirate", "Pirate", "pirates", 1),
        new("brawler", "Brawler", "pirates", 2),
        new("gunslinger", "Gunslinger", "pirates", 2),
        new("marauder", "Marauder", "pirates", 3),
        new("outlaw", "Outlaw", "pirates", 3),
    ];

    private static readonly Dictionary<string, Job> ByKey = All.ToDictionary(j => j.Key, StringComparer.Ordinal);

    public static Job? Find(string? key) => key is null ? null : ByKey.GetValueOrDefault(key);

    public static bool IsKey(string key) => ByKey.ContainsKey(key);
}

/// <summary>Days as the contract writes them: a UTC date, "2026-12-29".</summary>
public static class Days
{
    public static string Format(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static bool TryParse(string? s, out DateOnly day) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out day);

    public static DateOnly Parse(string s) => TryParse(s, out var d) ? d : throw new FormatException($"Not a day: '{s}'");

    /// <summary>CONTRACT §0: floor(level / 5) * 5.</summary>
    public static int Band(int level) => level / 5 * 5;
}
