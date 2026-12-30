using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MapleTracker.Aggregate;

/// <summary>A record the server refused, and why.</summary>
public sealed record Refused(string Id, string Reason);

/// <summary>An upload refused as a whole.</summary>
public sealed record RefusedUpload(int Line, string Install, int Status, string Error);

public sealed record IngestResult(
    IReadOnlyList<ExportLine> Lines,
    int Uploads,
    int Accepted,
    int Duplicates,
    IReadOnlyList<Refused> Rejected,
    IReadOnlyList<RefusedUpload> RefusedUploads);

/// <summary>
/// What the Worker does with uploads (CONTRACT §1, §2), done locally so the aggregator runs without a server
/// (<c>run --from-contributions</c>): every field check, the first secret per install, the daily upload limit per
/// install, duplicates ignored by record id, and the export lines (§3) with the install's final upload-day count.
/// <para>
/// The server's day of an upload is taken as the newest record day in it (the dummy data uploads right after the
/// session). The limit per IP hash isn't simulated: there is no IP here.
/// </para>
/// </summary>
public static partial class Ingest
{
    public const int MaxBodyBytes = 256 * 1024;
    public const int MaxUploadsPerDay = 24;

    private static readonly HashSet<string> EnvelopeFields = ["schema", "install", "tracker", "gameData", "job", "stretches", "maps"];

    private static readonly HashSet<string> StretchFields =
    [
        "id", "version", "day", "map", "levelBand", "expMultiplier", "party", "fullLoot", "kills", "unnamedKills", "missedKills",
        "drops", "unidentifiedDrops", "mesoDrops", "mesos",
    ];

    private static readonly HashSet<string> DropFields = ["item", "times", "quantity"];

    private static readonly HashSet<string> MapStatFields =
    [
        "id", "day", "map", "levelBand", "expMultiplier", "party", "playMinutes", "exp", "expApproximate", "kills", "mesos",
        "itemsNpcValue", "potionCost",
    ];

    /// <param name="allowDevBuilds">The Worker's ALLOW_DEV_BUILDS: accept tracker "0.0.0".</param>
    public static IngestResult FromContributions(IEnumerable<string> ndjsonLines, bool allowDevBuilds = false)
    {
        var installs = new Dictionary<string, (string SecretHash, HashSet<string> Days)>(StringComparer.Ordinal);
        var perDay = new Dictionary<string, int>(StringComparer.Ordinal);
        var stored = new HashSet<string>(StringComparer.Ordinal);
        var records = new List<(string Kind, string Install, string ReceivedDay, string GameData, string Tracker, string? Job, string Body)>();
        var rejected = new List<Refused>();
        var refusedUploads = new List<RefusedUpload>();
        int uploads = 0, accepted = 0, duplicates = 0, lineNo = 0;

        foreach (var raw in ndjsonLines)
        {
            lineNo++;
            if (string.IsNullOrWhiteSpace(raw)) continue;
            uploads++;
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(raw);
            }
            catch (JsonException)
            {
                refusedUploads.Add(new RefusedUpload(lineNo, "", 400, "bad JSON"));
                continue;
            }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    refusedUploads.Add(new RefusedUpload(lineNo, "", 400, "bad JSON"));
                    continue;
                }
                // The dummy data's secret travels in the body; the seeder moves it to X-Install-Secret.
                var secret = root.TryGetProperty("_secret", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : "";
                var body = WithoutSecret(root);
                using var sent = JsonDocument.Parse(body);
                root = sent.RootElement;
                var install = root.TryGetProperty("install", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString()! : "";
                if (Encoding.UTF8.GetByteCount(body) > MaxBodyBytes)
                {
                    refusedUploads.Add(new RefusedUpload(lineNo, install, 413, "too large"));
                    continue;
                }
                if (CheckEnvelope(root, allowDevBuilds) is { } envelopeError)
                {
                    refusedUploads.Add(new RefusedUpload(lineNo, install, 400, envelopeError));
                    continue;
                }
                if (!SecretPattern().IsMatch(secret))
                {
                    refusedUploads.Add(new RefusedUpload(lineNo, install, 403, "bad secret"));
                    continue;
                }
                var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
                if (installs.TryGetValue(install, out var known) && known.SecretHash != hash)
                {
                    refusedUploads.Add(new RefusedUpload(lineNo, install, 403, "secret doesn't match"));
                    continue;
                }

                var stretches = root.GetProperty("stretches").EnumerateArray().ToList();
                var maps = root.GetProperty("maps").EnumerateArray().ToList();
                var received = stretches.Concat(maps).Select(r => r.TryGetProperty("day", out var d) ? d.GetString() : null)
                    .Where(d => Days.TryParse(d, out _)).Max(StringComparer.Ordinal) ?? "";
                if (received.Length == 0)
                {
                    refusedUploads.Add(new RefusedUpload(lineNo, install, 400, "no valid day"));
                    continue;
                }
                var limitKey = $"i:{install}:{received}";
                if (perDay.GetValueOrDefault(limitKey) >= MaxUploadsPerDay)
                {
                    refusedUploads.Add(new RefusedUpload(lineNo, install, 429, "over the daily limit"));
                    continue;
                }
                perDay[limitKey] = perDay.GetValueOrDefault(limitKey) + 1;
                if (!installs.ContainsKey(install)) installs[install] = (hash, new HashSet<string>(StringComparer.Ordinal));
                installs[install].Days.Add(received);

                var gameData = root.GetProperty("gameData").GetString()!;
                var tracker = root.GetProperty("tracker").GetString()!;
                var job = root.GetProperty("job").ValueKind == JsonValueKind.String ? root.GetProperty("job").GetString() : null;
                var serverDay = Days.Parse(received);
                foreach (var (kind, list) in new[] { (ExportLine.Stretch, stretches), (ExportLine.MapStat, maps) })
                    foreach (var record in list)
                    {
                        var id = record.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString()! : "";
                        var error = kind == ExportLine.Stretch ? CheckStretch(record, serverDay) : CheckMapStat(record, serverDay);
                        if (error is not null)
                        {
                            rejected.Add(new Refused(id, error));
                            continue;
                        }
                        if (!stored.Add(id))
                        {
                            duplicates++;
                            continue;
                        }
                        accepted++;
                        records.Add((kind, install, received, gameData, tracker, job, record.GetRawText()));
                    }
            }
        }

        var lines = new List<ExportLine>(records.Count);
        long seq = 0;
        foreach (var r in records)
        {
            using var doc = JsonDocument.Parse(r.Body);
            lines.Add(new ExportLine
            {
                Seq = ++seq,
                Kind = r.Kind,
                Install = r.Install,
                InstallDays = installs[r.Install].Days.Count,
                InstallStatus = "ok",
                ReceivedDay = r.ReceivedDay,
                GameData = r.GameData,
                Tracker = r.Tracker,
                Job = r.Job,
                Record = doc.RootElement.Clone(),
            });
        }
        return new IngestResult(lines, uploads, accepted, duplicates, rejected, refusedUploads);
    }

    /// <summary>The body as sent: the line without its <c>_secret</c>.</summary>
    public static string WithoutSecret(JsonElement root)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            foreach (var p in root.EnumerateObject())
                if (p.Name != "_secret") p.WriteTo(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // ── Checks (CONTRACT §1, "Fields and server checks") ────────────────────────────────────────────────────

    /// <summary>The envelope's error, which refuses the whole upload (400); unknown fields anywhere are one.</summary>
    public static string? CheckEnvelope(JsonElement root, bool allowDevBuilds = false)
    {
        if (Unknown(root, EnvelopeFields) is { } u) return $"unknown field '{u}'";
        if (!Int(root, "schema", out var schema) || schema != 1) return "schema";
        if (!Str(root, "install", out var install) || !InstallPattern().IsMatch(install)) return "install";
        if (!Str(root, "tracker", out var tracker) || tracker.Length > 16 || !TrackerPattern().IsMatch(tracker)) return "tracker";
        if (tracker == "0.0.0" && !allowDevBuilds) return "development build";
        if (!Str(root, "gameData", out var gameData) || !GameDataPattern().IsMatch(gameData)) return "gameData";
        if (!root.TryGetProperty("job", out var job)) return "job";
        if (job.ValueKind != JsonValueKind.Null && (job.ValueKind != JsonValueKind.String || !Jobs.IsKey(job.GetString()!))) return "job";
        if (!root.TryGetProperty("stretches", out var st) || st.ValueKind != JsonValueKind.Array || st.GetArrayLength() > 60) return "stretches";
        if (!root.TryGetProperty("maps", out var mp) || mp.ValueKind != JsonValueKind.Array || mp.GetArrayLength() > 30) return "maps";
        if (st.GetArrayLength() == 0 && mp.GetArrayLength() == 0) return "nothing to store";
        foreach (var r in st.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) return "stretches";
            if (Unknown(r, StretchFields) is { } f) return $"unknown field '{f}'";
            if (r.TryGetProperty("drops", out var drops) && drops.ValueKind == JsonValueKind.Array)
                foreach (var d in drops.EnumerateArray())
                    if (d.ValueKind == JsonValueKind.Object && Unknown(d, DropFields) is { } df) return $"unknown field '{df}'";
        }
        foreach (var r in mp.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) return "maps";
            if (Unknown(r, MapStatFields) is { } f) return $"unknown field '{f}'";
        }
        return null;
    }

    public static string? CheckStretch(JsonElement r, DateOnly serverDay)
    {
        if (!Str(r, "id", out var id) || !StretchId().IsMatch(id)) return "id";
        if (!Int(r, "version", out var version) || version != 1) return "version";
        if (CheckCommon(r, serverDay) is { } common) return common;
        if (!Num(r, "expMultiplier", out var mult) || mult is < 1 or > 5) return "expMultiplier";
        if (!r.TryGetProperty("fullLoot", out var fl) || fl.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return "fullLoot";
        if (!r.TryGetProperty("kills", out var kills) || kills.ValueKind != JsonValueKind.Object) return "kills";
        var entries = kills.EnumerateObject().ToList();
        if (entries.Count is < 1 or > 40) return "kills";
        long named = 0;
        foreach (var k in entries)
        {
            if (k.Name.Length is < 1 or > 80 || k.Value.ValueKind != JsonValueKind.Number || !k.Value.TryGetInt64(out var n) || n < 1)
                return "kills";
            named += n;
        }
        if (named > 1200) return "too many kills";
        if (!Int(r, "unnamedKills", out var unnamed) || unnamed < 0 || unnamed > named * 4) return "unnamedKills";
        long missed = 0;
        if (!r.TryGetProperty("missedKills", out var m)) return "missedKills";
        if (m.ValueKind != JsonValueKind.Null)
        {
            if (m.ValueKind != JsonValueKind.Number || !m.TryGetInt64(out missed) || missed is < 0 or > 1200) return "missedKills";
        }
        var bound = (named + unnamed + missed) * 3 + 5;
        if (!r.TryGetProperty("drops", out var drops) || drops.ValueKind != JsonValueKind.Array || drops.GetArrayLength() > 80) return "drops";
        var items = new HashSet<string>(StringComparer.Ordinal);
        long times = 0;
        foreach (var d in drops.EnumerateArray())
        {
            if (d.ValueKind != JsonValueKind.Object || !Str(d, "item", out var item) || item.Length is < 1 or > 80 || !items.Add(item)) return "drops";
            if (!Int(d, "times", out var t) || t < 1 || !Int(d, "quantity", out var q) || q < t || q > t * 300) return "drops";
            times += t;
        }
        if (times > bound) return "drops exceed kills";
        if (!Int(r, "unidentifiedDrops", out var unid) || unid < 0 || unid > bound) return "unidentifiedDrops";
        if (!Int(r, "mesoDrops", out var mesoDrops) || mesoDrops < 0 || mesoDrops > named + unnamed + missed + 5) return "mesoDrops";
        if (!Int(r, "mesos", out var mesos) || mesos < 0 || mesos > mesoDrops * 50_000) return "mesos";
        return null;
    }

    public static string? CheckMapStat(JsonElement r, DateOnly serverDay)
    {
        if (!Str(r, "id", out var id) || !MapStatId().IsMatch(id)) return "id";
        if (CheckCommon(r, serverDay) is { } common) return common;
        if (!r.TryGetProperty("expMultiplier", out var em)) return "expMultiplier";
        if (em.ValueKind != JsonValueKind.Null && (em.ValueKind != JsonValueKind.Number || em.GetDouble() is < 1 or > 5)) return "expMultiplier";
        if (!Num(r, "playMinutes", out var minutes) || minutes <= 0 || minutes > 1440) return "playMinutes";
        if (!Int(r, "exp", out var exp) || exp < 0 || exp / minutes > 200_000) return "exp";
        if (!r.TryGetProperty("expApproximate", out var ea) || ea.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return "expApproximate";
        if (!Int(r, "kills", out var kills) || kills < 0 || kills > minutes * 120) return "kills";
        if (!Int(r, "mesos", out var mesos) || mesos < 0 || mesos > minutes * 100_000) return "mesos";
        if (!Int(r, "itemsNpcValue", out var v) || v < 0) return "itemsNpcValue";
        if (!Int(r, "potionCost", out var p) || p < 0) return "potionCost";
        return null;
    }

    private static string? CheckCommon(JsonElement r, DateOnly serverDay)
    {
        if (!Str(r, "day", out var dayText) || !Days.TryParse(dayText, out var day) ||
            day < serverDay.AddDays(-30) || day > serverDay.AddDays(1)) return "day";
        if (!Str(r, "map", out var map) || map.Length is < 1 or > 60 || map.Any(char.IsControl)) return "map";
        if (!r.TryGetProperty("levelBand", out var lb)) return "levelBand";
        if (lb.ValueKind != JsonValueKind.Null &&
            (lb.ValueKind != JsonValueKind.Number || !lb.TryGetInt32(out var band) || band % 5 != 0 || band is < 0 or > 200)) return "levelBand";
        if (!Str(r, "party", out var party) || party is not ("solo" or "party" or "unknown")) return "party";
        return null;
    }

    private static string? Unknown(JsonElement o, HashSet<string> allowed) =>
        o.EnumerateObject().Select(p => p.Name).FirstOrDefault(n => !allowed.Contains(n));

    private static bool Str(JsonElement o, string name, out string value)
    {
        value = "";
        if (!o.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.String) return false;
        value = e.GetString()!;
        return true;
    }

    private static bool Int(JsonElement o, string name, out long value)
    {
        value = 0;
        return o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out value);
    }

    private static bool Num(JsonElement o, string name, out double value)
    {
        value = 0;
        if (!o.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.Number) return false;
        value = e.GetDouble();
        return true;
    }

    [GeneratedRegex("^[0-9a-f]{32}$")] private static partial Regex InstallPattern();
    [GeneratedRegex("^[0-9a-f]{64}$")] private static partial Regex SecretPattern();
    [GeneratedRegex(@"^\d+\.\d+\.\d+$")] private static partial Regex TrackerPattern();
    [GeneratedRegex(@"^\d+(\.\d+){0,3}$")] private static partial Regex GameDataPattern();
    [GeneratedRegex(@"^[0-9a-f]{32}-\d{1,4}$")] private static partial Regex StretchId();
    [GeneratedRegex(@"^[0-9a-f]{32}-m\d{1,3}$")] private static partial Regex MapStatId();
}
