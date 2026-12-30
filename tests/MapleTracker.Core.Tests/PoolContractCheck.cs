using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MapleTracker.Core.Tests;

/// <summary>
/// docs/shared-data/CONTRACT.md, section 1, written out again on its own (not with the builder's code): every check the
/// server makes that can be made without the server's state. An upload body the app builds must pass all of them.
/// </summary>
internal static class PoolContractCheck
{
    private static readonly string[] Envelope = ["schema", "install", "tracker", "gameData", "job", "stretches", "maps"];

    private static readonly string[] StretchKeys =
    [
        "id", "version", "day", "map", "levelBand", "expMultiplier", "party", "fullLoot", "kills", "unnamedKills", "missedKills",
        "drops", "unidentifiedDrops", "mesoDrops", "mesos",
    ];

    private static readonly string[] MapKeys =
    [
        "id", "day", "map", "levelBand", "expMultiplier", "party", "playMinutes", "exp", "expApproximate", "kills", "mesos",
        "itemsNpcValue", "potionCost",
    ];

    /// <summary>CONTRACT section 7, written out here on purpose (not taken from <see cref="Characters.JobNames"/>).</summary>
    public static readonly string[] Jobs =
    [
        "beginner", "swordsman", "fighter", "page", "spearman", "crusader", "white-knight", "dragon-knight", "magician", "fp-wizard",
        "il-wizard", "cleric", "fp-mage", "il-mage", "priest", "archer", "hunter", "crossbowman", "ranger", "sniper", "rogue",
        "assassin", "bandit", "hermit", "chief-bandit", "pirate", "brawler", "gunslinger", "marauder", "outlaw",
    ];

    /// <summary>Every rule the body breaks; empty when it follows the contract.</summary>
    /// <param name="allowDevBuilds">The Worker's ALLOW_DEV_BUILDS: tracker "0.0.0" (development builds) is fine.</param>
    public static List<string> Problems(byte[] body, DateOnly today, bool allowDevBuilds = false)
    {
        var problems = new List<string>();
        void Check(bool ok, string what)
        {
            if (!ok) problems.Add(what);
        }

        Check(body.Length <= 256 * 1024, "over 256 KB");
        Check(Network.PoolClient.Gzip(body).Length <= 64 * 1024, "over 64 KB gzipped");
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Check(Keys(root).SetEquals(Envelope), "envelope fields: " + string.Join(",", Keys(root)));
        Check(Int(root, "schema") == 1, "schema");
        Check(Str(root, "install") is { } install && Regex.IsMatch(install, "^[0-9a-f]{32}$"), "install");
        Check(Str(root, "tracker") is { Length: <= 16 } tracker && Regex.IsMatch(tracker, @"^\d+\.\d+\.\d+$")
              && (allowDevBuilds || tracker != "0.0.0"), "tracker");
        Check(Str(root, "gameData") is { } gameData && Regex.IsMatch(gameData, @"^\d+(\.\d+){0,3}$"), "gameData");
        var job = root.GetProperty("job");
        Check(job.ValueKind == JsonValueKind.Null || (job.ValueKind == JsonValueKind.String && Jobs.Contains(job.GetString())), "job");
        var stretches = root.GetProperty("stretches");
        var maps = root.GetProperty("maps");
        Check(stretches.ValueKind == JsonValueKind.Array && stretches.GetArrayLength() <= 60, "stretches: 0-60");
        Check(maps.ValueKind == JsonValueKind.Array && maps.GetArrayLength() <= 30, "maps: 0-30");
        Check(stretches.GetArrayLength() + maps.GetArrayLength() > 0, "both empty");

        foreach (var s in stretches.EnumerateArray())
        {
            var id = Str(s, "id") ?? "?";
            void C(bool ok, string what) => Check(ok, $"stretch {id}: {what}");
            C(Keys(s).SetEquals(StretchKeys), "fields: " + string.Join(",", Keys(s)));
            C(Regex.IsMatch(id, @"^[0-9a-f]{32}-\d{1,4}$"), "id");
            C(Int(s, "version") == 1, "version");
            C(DayOk(Str(s, "day"), today), "day");
            C(MapOk(Str(s, "map")), "map");
            C(BandOk(s.GetProperty("levelBand")), "levelBand");
            C(s.GetProperty("expMultiplier").ValueKind == JsonValueKind.Number && s.GetProperty("expMultiplier").GetDouble() is >= 1 and <= 5, "expMultiplier");
            C(Str(s, "party") is "solo" or "party" or "unknown", "party");
            C(s.GetProperty("fullLoot").ValueKind is JsonValueKind.True or JsonValueKind.False, "fullLoot");
            var kills = s.GetProperty("kills");
            var entries = kills.EnumerateObject().ToList();
            C(entries.Count is >= 1 and <= 40, "kills: 1-40 entries");
            C(entries.All(k => k.Name.Length is >= 1 and <= 80 && k.Value.TryGetInt64(out var n) && n >= 1), "kills: names and counts");
            var named = entries.Sum(k => k.Value.GetInt64());
            C(named <= 1200, "kills: sum");
            var unnamed = Int(s, "unnamedKills");
            C(unnamed is >= 0 && unnamed <= named * 4, "unnamedKills");
            var missedElement = s.GetProperty("missedKills");
            long missed = 0;
            if (missedElement.ValueKind != JsonValueKind.Null)
            {
                missed = missedElement.GetInt64();
                C(missed is >= 0 and <= 1200, "missedKills");
            }
            var allowed = (named + (unnamed ?? 0) + missed) * 3 + 5;
            var drops = s.GetProperty("drops").EnumerateArray().ToList();
            C(drops.Count <= 80, "drops: at most 80");
            C(drops.All(d => Keys(d).SetEquals(["item", "times", "quantity"])), "drops: fields");
            C(drops.Select(d => Str(d, "item")).Distinct().Count() == drops.Count, "drops: unique items");
            C(drops.All(d => Int(d, "times") >= 1 && Int(d, "quantity") >= Int(d, "times") && Int(d, "quantity") <= Int(d, "times") * 300), "drops: times and quantity");
            C(drops.Sum(d => Int(d, "times") ?? 0) <= allowed, "drops exceed kills");
            C(Int(s, "unidentifiedDrops") is { } u && u >= 0 && u <= allowed, "unidentifiedDrops");
            var mesoDrops = Int(s, "mesoDrops");
            C(mesoDrops is { } md && md >= 0 && md <= named + (unnamed ?? 0) + missed + 5, "mesoDrops");
            C(Int(s, "mesos") is { } mesos && mesos >= 0 && mesos <= (mesoDrops ?? 0) * 50_000, "mesos");
        }

        foreach (var m in maps.EnumerateArray())
        {
            var id = Str(m, "id") ?? "?";
            void C(bool ok, string what) => Check(ok, $"map {id}: {what}");
            C(Keys(m).SetEquals(MapKeys), "fields: " + string.Join(",", Keys(m)));
            C(Regex.IsMatch(id, @"^[0-9a-f]{32}-m\d{1,3}$"), "id");
            C(DayOk(Str(m, "day"), today), "day");
            C(MapOk(Str(m, "map")), "map");
            C(BandOk(m.GetProperty("levelBand")), "levelBand");
            var x = m.GetProperty("expMultiplier");
            C(x.ValueKind == JsonValueKind.Null || (x.ValueKind == JsonValueKind.Number && x.GetDouble() is >= 1 and <= 5), "expMultiplier");
            C(Str(m, "party") is "solo" or "party" or "unknown", "party");
            var minutes = m.GetProperty("playMinutes").GetDouble();
            C(minutes is > 0 and <= 1440, "playMinutes");
            C(Int(m, "exp") is { } exp && exp >= 0 && exp / minutes <= 200_000, "exp");
            C(m.GetProperty("expApproximate").ValueKind is JsonValueKind.True or JsonValueKind.False, "expApproximate");
            C(Int(m, "kills") is { } k && k >= 0 && k <= minutes * 120, "kills");
            C(Int(m, "mesos") is { } me && me >= 0 && me <= minutes * 100_000, "mesos");
            C(Int(m, "itemsNpcValue") >= 0, "itemsNpcValue");
            C(Int(m, "potionCost") >= 0, "potionCost");
        }
        return problems;
    }

    private static HashSet<string> Keys(JsonElement e) => e.EnumerateObject().Select(p => p.Name).ToHashSet();

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    private static bool DayOk(string? day, DateOnly today) =>
        DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
        && d >= today.AddDays(-30) && d <= today.AddDays(1);

    private static bool MapOk(string? map) => map is { Length: >= 1 and <= 60 } && !map.Any(char.IsControl);

    private static bool BandOk(JsonElement band) =>
        band.ValueKind == JsonValueKind.Null || (band.TryGetInt32(out var b) && b % 5 == 0 && b is >= 0 and <= 200);
}
