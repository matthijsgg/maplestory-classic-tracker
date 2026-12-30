using System.Text.Json;
using System.Text.Json.Nodes;
using MapleTracker.Core.Network;

namespace MapleTracker.Aggregate.Tests;

/// <summary>
/// A small made-up game data build ("1.0") on disk, in maplestory.io's shapes, so no test needs the network or
/// maplestory.io's own data. Network access is off: <see cref="GameIndex"/> reads the cache only.
/// </summary>
public sealed class Fixture : IDisposable
{
    public const string Version = "1.0";
    public readonly string Root = Path.Combine(Path.GetTempPath(), "mt-aggregate-" + Guid.NewGuid().ToString("N"));
    private readonly GatedHttpClient _http = new();

    // id, name, level, exp, hp
    private static readonly (int Id, string Name, int Level, long Exp, long Hp)[] Mobs =
    [
        (1, "Snail", 1, 3, 15), (2, "Blue Snail", 2, 4, 25), (3, "Slime", 6, 10, 60), (4, "Stump", 4, 7, 40),
        (5, "Pig", 7, 12, 80), (6, "Wild Boar", 25, 42, 500), (7, "Fire Boar", 32, 60, 900), (8, "Lupin", 37, 70, 1100),
    ];

    // id, name, category, group, subgroup, required level, price
    private static readonly (int Id, string Name, string Cat, string Group, string Sub, int Req, long Price)[] Items =
    [
        (4000001, "Snail Shell", "Etc", "Other", "Monster Drop", 0, 1),
        (4000002, "Blue Snail Shell", "Etc", "Other", "Monster Drop", 0, 2),
        (4000003, "Slime Bubble", "Etc", "Other", "Monster Drop", 0, 3),
        (4000004, "Stump Bark", "Etc", "Other", "Monster Drop", 0, 3),
        (4000005, "Pig's Head", "Etc", "Other", "Monster Drop", 0, 5),
        (4000006, "Wild Boar Tooth", "Etc", "Other", "Monster Drop", 0, 25),
        (4000007, "Fire Boar Nose", "Etc", "Other", "Monster Drop", 0, 30),
        (4000008, "Lupin Banana", "Etc", "Other", "Monster Drop", 0, 35),
        (4010000, "Bronze Ore", "Etc", "Other", "Mineral Ore", 0, 30),
        (2000000, "Red Potion", "Use", "Consumable", "Potion", 0, 5),
        (2000001, "Orange Potion", "Use", "Consumable", "Potion", 0, 15),
        (2000002, "White Potion", "Use", "Consumable", "Potion", 0, 35),
        (2000003, "Blue Potion", "Use", "Consumable", "Potion", 0, 22),
        (2000006, "Mana Elixir", "Use", "Consumable", "Potion", 0, 1000),
        (1002001, "Leather Cap", "Equip", "Armor", "Hat", 5, 100),
        (1002002, "Iron Helm", "Equip", "Armor", "Hat", 20, 400),
        (1402001, "Wooden Sword", "Equip", "One-Handed Weapon", "One-Handed Sword", 30, 900),
    ];

    // id, name, street, spawns
    private static readonly (int Id, string Name, string Street, int[] Spawns)[] Maps =
    [
        (100, "Snail Field", "Maple Road", [1, 1, 1, 1, 1, 1, 2, 2, 2, 2]),
        (101, "Slime Hill", "Victoria Road", [3, 3, 3, 3, 3, 4, 4, 4, 4, 4]),
        (102, "Pig Beach", "Victoria Road", [5, 5, 5, 5, 5, 5, 5, 5]),
        (103, "Boar Land", "Victoria Road", [6, 6, 6, 6, 6, 6, 6, 6, 6, 6]),
        (104, "Burnt Land", "Warning Street", [7, 7, 7, 7, 7, 7, 6, 6, 6]),
        (105, "Monkey Forest", "Victoria Road", [8, 8, 8, 8, 8, 8, 8, 8, 8, 8]),
        (106, "Mushroom Town", "Maple Road", []),
        (107, "Mushroom Town", "Rainbow Street", []),
    ];

    public Fixture()
    {
        var dir = Path.Combine(Root, "MCW", Version);
        Directory.CreateDirectory(Path.Combine(dir, "mob"));
        Directory.CreateDirectory(Path.Combine(dir, "map"));
        Directory.CreateDirectory(Path.Combine(dir, "item"));
        File.WriteAllText(Path.Combine(dir, "mob.json"), new JsonArray(Mobs.Select(m => (JsonNode)new JsonObject
        {
            ["id"] = m.Id, ["name"] = m.Name, ["level"] = m.Level, ["isBoss"] = false,
        }).ToArray()).ToJsonString());
        foreach (var m in Mobs)
            File.WriteAllText(Path.Combine(dir, "mob", $"{m.Id}.json"), new JsonObject
            {
                ["id"] = m.Id, ["name"] = m.Name, ["meta"] = new JsonObject { ["level"] = m.Level, ["maxHP"] = m.Hp, ["exp"] = m.Exp },
            }.ToJsonString());
        File.WriteAllText(Path.Combine(dir, "item.json"), new JsonArray(Items.Select(i => (JsonNode)new JsonObject
        {
            ["id"] = i.Id, ["name"] = i.Name, ["isCash"] = false, ["requiredLevel"] = i.Req,
            ["typeInfo"] = new JsonObject { ["overallCategory"] = i.Cat, ["category"] = i.Group, ["subCategory"] = i.Sub },
        }).ToArray()).ToJsonString());
        foreach (var i in Items)
            File.WriteAllText(Path.Combine(dir, "item", $"{i.Id}.json"), new JsonObject
            {
                ["id"] = i.Id, ["description"] = new JsonObject { ["name"] = i.Name }, ["metaInfo"] = new JsonObject { ["price"] = i.Price },
            }.ToJsonString());
        File.WriteAllText(Path.Combine(dir, "map.json"), new JsonArray(Maps.Select(m => (JsonNode)new JsonObject
        {
            ["id"] = m.Id, ["name"] = m.Name, ["streetName"] = m.Street,
        }).ToArray()).ToJsonString());
        foreach (var m in Maps)
            File.WriteAllText(Path.Combine(dir, "map", $"{m.Id}.json"), new JsonObject
            {
                ["id"] = m.Id, ["name"] = m.Name, ["streetName"] = m.Street,
                ["mobs"] = new JsonArray(m.Spawns.Select(id => (JsonNode)new JsonObject { ["id"] = id }).ToArray()),
            }.ToJsonString());
    }

    public GameIndex Game() =>
        GameIndex.LoadAsync(Root, Version, fetch: false, maxRequests: 0, _http).GetAwaiter().GetResult()
        ?? throw new InvalidOperationException("Fixture didn't load");

    public void Dispose()
    {
        _http.Dispose();
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }

    // ── Records ──

    private static int _next;

    public static string Hex32(int n) => n.ToString("x32");

    public static ExportLine Line(string install, object record, string kind, string? job = null, int installDays = 5, string status = "ok") => new()
    {
        Seq = Interlocked.Increment(ref _next), Kind = kind, Install = install, InstallDays = installDays, InstallStatus = status,
        ReceivedDay = "2026-12-29", GameData = Version, Tracker = "0.5.0", Job = job,
        Record = JsonSerializer.SerializeToElement(record, Json.Options),
    };

    public static ExportLine Stat(string install, string map, int band, double minutes, long exp, string day = "2026-12-20",
        string party = "solo", double? mult = 1, string? job = null, long kills = 0, long mesos = 0, int installDays = 5,
        bool approximate = false, string status = "ok", long potionCost = 0) =>
        Line(install, new MapStatRecord
        {
            Id = $"{Hex32(Interlocked.Increment(ref _next))}-m0", Day = day, Map = map, LevelBand = band, ExpMultiplier = mult, Party = party,
            PlayMinutes = minutes, Exp = exp, ExpApproximate = approximate, Kills = kills, Mesos = mesos, PotionCost = potionCost,
        }, ExportLine.MapStat, job, installDays, status);

    public static ExportLine Stretch(string install, string map, Dictionary<string, long> kills, List<DropEntry> drops,
        string day = "2026-12-20", string party = "solo", double mult = 1, bool fullLoot = true, long mesoDrops = 0, long mesos = 0,
        string? job = null, int installDays = 5) =>
        Line(install, new StretchRecord
        {
            Id = $"{Hex32(Interlocked.Increment(ref _next))}-0", Day = day, Map = map, LevelBand = 20, ExpMultiplier = mult, Party = party,
            FullLoot = fullLoot, Kills = kills, MissedKills = 0, Drops = drops, MesoDrops = mesoDrops, Mesos = mesos,
        }, ExportLine.Stretch, job, installDays);
}
