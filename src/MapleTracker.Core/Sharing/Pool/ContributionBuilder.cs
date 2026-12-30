using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using MapleTracker.Core.Parsing;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Sharing.Pool;

/// <param name="InstallId">32 hex, random (<see cref="PoolSettings.InstallId"/>).</param>
/// <param name="SessionKey">64 hex (<see cref="PoolSettings.SessionKey"/>): never sent.</param>
public sealed record PoolIdentity(string InstallId, string SessionKey);

/// <summary>
/// Turns a saved session (<see cref="SessionRecord"/>, as <see cref="SessionHistory"/> reads it) into upload bodies
/// (docs/shared-data/CONTRACT.md, section 1). Every field sent is written here by hand from the lists
/// <see cref="StretchFields"/> and <see cref="MapFields"/>; a test fails when <see cref="DropStretch"/> or
/// <see cref="SessionMapRecord"/> gets a property these lists don't mention, so nothing new goes out by accident.
/// <para>
/// A record the server would refuse (a check of section 1 that can be made here) is left out rather than changed. So are
/// records without a known game data build, and lines from older versions worked out from the last map
/// (<see cref="SessionMapRecord.Approximate"/>).
/// </para>
/// </summary>
public static partial class ContributionBuilder
{
    public const int Schema = 1;
    public const int MaxStretches = 60, MaxMaps = 30;

    /// <summary>Days the server accepts: from this many days before its UTC day (one day of slack left here) to one after.</summary>
    public const int MaxAgeDays = 29;

    /// <summary>Each <see cref="DropStretch"/> property: its name in the body, or null when it isn't sent as a stretch field.</summary>
    public static readonly IReadOnlyDictionary<string, string?> StretchFields = new Dictionary<string, string?>
    {
        [nameof(DropStretch.Id)] = "id", // as <session>-<index>, the contract's form
        [nameof(DropStretch.Version)] = "version",
        [nameof(DropStretch.Day)] = "day",
        [nameof(DropStretch.Map)] = "map",
        [nameof(DropStretch.Level)] = "levelBand", // a band of 5, never the level
        [nameof(DropStretch.ExpMultiplier)] = "expMultiplier",
        [nameof(DropStretch.Party)] = "party",
        [nameof(DropStretch.FullLoot)] = "fullLoot",
        [nameof(DropStretch.Kills)] = "kills",
        [nameof(DropStretch.UnnamedKills)] = "unnamedKills",
        [nameof(DropStretch.MissedKills)] = "missedKills",
        [nameof(DropStretch.Drops)] = "drops",
        [nameof(DropStretch.UnidentifiedDrops)] = "unidentifiedDrops",
        [nameof(DropStretch.MesoDrops)] = "mesoDrops",
        [nameof(DropStretch.Mesos)] = "mesos",
        [nameof(DropStretch.Tracker)] = null, // the envelope's "tracker"
        [nameof(DropStretch.GameData)] = null, // the envelope's "gameData"
        [nameof(DropStretch.KillsRead)] = null, // worked out from kills
    };

    /// <summary>Each <see cref="DropCount"/> property: its name in a stretch's drops.</summary>
    public static readonly IReadOnlyDictionary<string, string?> DropFields = new Dictionary<string, string?>
    {
        [nameof(DropCount.Item)] = "item",
        [nameof(DropCount.Times)] = "times",
        [nameof(DropCount.Quantity)] = "quantity",
    };

    /// <summary>Each <see cref="SessionMapRecord"/> property: its name in a mapStat, or null when it isn't sent.</summary>
    public static readonly IReadOnlyDictionary<string, string?> MapFields = new Dictionary<string, string?>
    {
        [nameof(SessionMapRecord.Map)] = "map",
        [nameof(SessionMapRecord.Level)] = "levelBand", // a band of 5, never the level
        [nameof(SessionMapRecord.PlayMinutes)] = "playMinutes",
        [nameof(SessionMapRecord.ExpGained)] = "exp",
        [nameof(SessionMapRecord.ExpApproximate)] = "expApproximate",
        [nameof(SessionMapRecord.Kills)] = "kills",
        [nameof(SessionMapRecord.MesosPickedUp)] = "mesos",
        [nameof(SessionMapRecord.ItemsNpcValue)] = "itemsNpcValue",
        [nameof(SessionMapRecord.PotionCost)] = "potionCost",
        [nameof(SessionMapRecord.ExpRequirement)] = null, // would give the exact level
        [nameof(SessionMapRecord.ItemsFmValue)] = null, // the player's own Free Market prices
        [nameof(SessionMapRecord.ConsumablesNpcValue)] = null, // part of itemsNpcValue
        [nameof(SessionMapRecord.ConsumablesFmValue)] = null,
        [nameof(SessionMapRecord.ItemsValue)] = null, // the player's own choice of NPC or FM
        [nameof(SessionMapRecord.ConsumablesValue)] = null,
        [nameof(SessionMapRecord.Approximate)] = null, // such lines aren't sent at all
    };

    private static readonly JsonWriterOptions Writer = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The bodies for one session: none when nothing in it can be sent. Built once; the bytes are final.</summary>
    /// <param name="now">For the contract's day window.</param>
    /// <param name="job">
    /// The job of the character who played it (a <see cref="Characters.JobNames"/> key, CONTRACT section 7); null when not known.
    /// Every body of the session carries it: a session is one character's, so sessions of other characters are other bodies.
    /// </param>
    public static IReadOnlyList<PoolUpload> Build(SessionRecord session, PoolIdentity identity, DateTimeOffset now, string? job = null)
    {
        job = Characters.JobNames.Get(job)?.Key; // a key this version doesn't know goes as null, never as a guess
        if (!Hex32().IsMatch(identity.InstallId) || !Hex64().IsMatch(identity.SessionKey))
            throw new ArgumentException("Not a pool identity.", nameof(identity));

        var dropData = session.DropData ?? [];
        var sessionId = SessionId(session, identity.SessionKey);
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        // Records go up with the build their names are from; one session has one, unless the game data changed mid-way.
        var groups = new List<(string Tracker, string GameData, List<byte[]> Stretches, List<byte[]> Maps)>();
        List<byte[]>? GroupOf(string tracker, string gameData, bool maps)
        {
            var g = groups.FirstOrDefault(x => x.Tracker == tracker && x.GameData == gameData);
            if (g.Stretches is null)
            {
                g = (tracker, gameData, [], []);
                groups.Add(g);
            }
            return maps ? g.Maps : g.Stretches;
        }

        (string Tracker, string GameData)? sessionBuild = null;
        for (var i = 0; i < dropData.Count; i++)
        {
            var s = dropData[i];
            if (s.GameData is not { } gameData || !GameDataPattern().IsMatch(gameData) || !TrackerOk(s.Tracker)) continue;
            sessionBuild = (s.Tracker, gameData);
            if (Stretch(s, StretchId(s, sessionId, i), today) is { } fragment) GroupOf(s.Tracker, gameData, maps: false)!.Add(fragment);
        }

        // A mapStat names a map as the game data does: it goes with the build the session was saved with (lines from older
        // versions don't have it: then the stretches' build), and without one it isn't sent.
        if (session.GameData is { } saved && GameDataPattern().IsMatch(saved))
        {
            var tracker = sessionBuild?.Tracker ?? AppInfo.Version; // a line with GameData was written by this version or later
            sessionBuild = TrackerOk(tracker) ? (tracker, saved) : sessionBuild;
        }
        if (sessionBuild is { } build && session.ByMap is { } byMap)
        {
            var day = DayOf(session.Started);
            for (var i = 0; i < byMap.Count; i++)
                if (MapStat(session, byMap[i], $"{sessionId}-m{i}", day, today) is { } fragment)
                    GroupOf(build.Tracker, build.GameData, maps: true)!.Add(fragment);
        }

        var uploads = new List<PoolUpload>();
        foreach (var g in groups)
            uploads.AddRange(Bodies(identity.InstallId, g.Tracker, g.GameData, job, session.Started, g.Stretches, g.Maps));
        return uploads;
    }

    /// <summary>
    /// The session's random id: the one its stretches already have, or else one made from its start with the install's
    /// own key, so it is the same however often it is worked out and says nothing about the time.
    /// </summary>
    internal static string SessionId(SessionRecord session, string sessionKey)
    {
        foreach (var s in session.DropData ?? [])
            if (StretchPrefix().Match(s.Id) is { Success: true } m) return m.Groups[1].Value;
        var mac = HMACSHA256.HashData(Convert.FromHexString(sessionKey),
            Encoding.UTF8.GetBytes("session:" + session.Started.UtcTicks.ToString(CultureInfo.InvariantCulture)));
        return Convert.ToHexStringLower(mac.AsSpan(0, 16));
    }

    /// <summary>"&lt;session&gt;-&lt;index in the session's stretches&gt;": fixed once the session is saved.</summary>
    private static string StretchId(DropStretch s, string sessionId, int index) =>
        (StretchPrefix().Match(s.Id) is { Success: true } m ? m.Groups[1].Value : sessionId) + "-" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary><c>floor(level / 5) * 5</c>; null when not known or out of the contract's range.</summary>
    public static int? LevelBand(int? level) => level is >= 1 and <= 204 ? level / 5 * 5 : null;

    /// <summary>
    /// Solo or party on a map, from the session's kills there, by the rule <see cref="DropStretch.Party"/> uses: any kill
    /// shared makes it a party; solo when at least half were known to be solo; otherwise unknown.
    /// </summary>
    public static string PartyOn(SessionKills? kills, string map)
    {
        static long Count(Dictionary<string, Dictionary<string, long>>? amounts, string map) =>
            amounts?.Where(m => MapNames.Same(m.Key, map)).Sum(m => m.Value.Values.Sum()) ?? 0;
        var total = Count(kills?.ExpAmountsByMap, map);
        if (Count(kills?.PartyAmountsByMap, map) > 0) return DropStretch.InParty;
        return total > 0 && Count(kills?.SoloAmountsByMap, map) * 2 >= total ? DropStretch.Solo : DropStretch.Unknown;
    }

    /// <summary>The EXP event's multiplier on a map: the one all the session's stretches there had; null when none or several.</summary>
    public static double? ExpMultiplierOn(SessionRecord session, string map)
    {
        var seen = (session.DropData ?? []).Where(s => MapNames.Same(s.Map, map)).Select(s => s.ExpMultiplier).Distinct().ToList();
        return seen.Count == 1 ? seen[0] : null;
    }

    private static byte[]? Stretch(DropStretch s, string id, DateOnly today)
    {
        if (s.Version != DropStretch.CurrentVersion || !DayOk(s.Day, today) || !MapOk(s.Map) || !MultiplierOk(s.ExpMultiplier)) return null;
        if (s.Party is not (DropStretch.Solo or DropStretch.InParty or DropStretch.Unknown)) return null;
        if (s.Kills.Count is < 1 or > 40 || s.Kills.Any(k => !NameOk(k.Key, 80) || k.Value < 1)) return null;
        var named = s.Kills.Values.Sum();
        if (named > 1200 || s.UnnamedKills < 0 || s.UnnamedKills > named * 4) return null;
        if (s.MissedKills is < 0 or > 1200) return null;
        var kills = named + s.UnnamedKills + (s.MissedKills ?? 0);
        var pickups = kills * 3 + 5;
        if (s.Drops.Count > 80 || s.Drops.Select(d => d.Item).Distinct(StringComparer.Ordinal).Count() != s.Drops.Count) return null;
        if (s.Drops.Any(d => !NameOk(d.Item, 80) || d.Times < 1 || d.Quantity < d.Times || d.Quantity > d.Times * 300)) return null;
        if (s.Drops.Sum(d => d.Times) > pickups || s.UnidentifiedDrops < 0 || s.UnidentifiedDrops > pickups) return null;
        if (s.MesoDrops < 0 || s.MesoDrops > kills + 5 || s.Mesos < 0 || s.Mesos > s.MesoDrops * 50_000) return null;

        return Fragment(w =>
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteNumber("version", s.Version);
            w.WriteString("day", s.Day);
            w.WriteString("map", s.Map);
            WriteNullable(w, "levelBand", LevelBand(s.Level));
            w.WriteNumber("expMultiplier", s.ExpMultiplier);
            w.WriteString("party", s.Party);
            w.WriteBoolean("fullLoot", s.FullLoot);
            w.WriteStartObject("kills");
            foreach (var (mob, count) in s.Kills.OrderBy(k => k.Key, StringComparer.Ordinal)) w.WriteNumber(mob, count);
            w.WriteEndObject();
            w.WriteNumber("unnamedKills", s.UnnamedKills);
            WriteNullable(w, "missedKills", s.MissedKills);
            w.WriteStartArray("drops");
            foreach (var d in s.Drops.OrderBy(d => d.Item, StringComparer.Ordinal))
            {
                w.WriteStartObject();
                w.WriteString("item", d.Item);
                w.WriteNumber("times", d.Times);
                w.WriteNumber("quantity", d.Quantity);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteNumber("unidentifiedDrops", s.UnidentifiedDrops);
            w.WriteNumber("mesoDrops", s.MesoDrops);
            w.WriteNumber("mesos", s.Mesos);
            w.WriteEndObject();
        });
    }

    private static byte[]? MapStat(SessionRecord session, SessionMapRecord m, string id, string day, DateOnly today)
    {
        if (m.Approximate || m.Map == KillTracker.UnknownMap || !MapOk(m.Map) || !DayOk(day, today)) return null;
        if (m.PlayMinutes is not (> 0 and <= 1440) || double.IsNaN(m.PlayMinutes)) return null;
        if (m.ExpGained < 0 || m.ExpGained / m.PlayMinutes > 200_000) return null;
        if (m.Kills < 0 || m.Kills > m.PlayMinutes * 120 || m.MesosPickedUp < 0 || m.MesosPickedUp > m.PlayMinutes * 100_000) return null;
        if (m.ItemsNpcValue < 0 || m.PotionCost < 0) return null;
        var multiplier = ExpMultiplierOn(session, m.Map);
        if (multiplier is { } x && !MultiplierOk(x)) multiplier = null;

        return Fragment(w =>
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteString("day", day);
            w.WriteString("map", m.Map);
            WriteNullable(w, "levelBand", LevelBand(m.Level));
            if (multiplier is { } value) w.WriteNumber("expMultiplier", value);
            else w.WriteNull("expMultiplier");
            w.WriteString("party", PartyOn(session.Kills, m.Map));
            w.WriteNumber("playMinutes", Math.Round(m.PlayMinutes, 2));
            w.WriteNumber("exp", m.ExpGained);
            w.WriteBoolean("expApproximate", m.ExpApproximate);
            w.WriteNumber("kills", m.Kills);
            w.WriteNumber("mesos", m.MesosPickedUp);
            w.WriteNumber("itemsNpcValue", m.ItemsNpcValue);
            w.WriteNumber("potionCost", m.PotionCost);
            w.WriteEndObject();
        });
    }

    /// <summary>
    /// Puts records into bodies of at most <see cref="MaxStretches"/> stretches and <see cref="MaxMaps"/> maps, and the
    /// contract's sizes (<see cref="Network.PoolClient.MaxBodyBytes"/>, <see cref="Network.PoolClient.MaxGzipBytes"/>).
    /// </summary>
    private static IEnumerable<PoolUpload> Bodies(string install, string tracker, string gameData, string? job, DateTimeOffset session,
        List<byte[]> stretches, List<byte[]> maps)
    {
        var items = stretches.Select(f => (Map: false, Fragment: f)).Concat(maps.Select(f => (Map: true, Fragment: f))).ToList();
        var chunk = new List<(bool Map, byte[] Fragment)>();
        var size = 0;
        foreach (var item in items)
        {
            var full = item.Map ? chunk.Count(c => c.Map) >= MaxMaps : chunk.Count(c => !c.Map) >= MaxStretches;
            if (chunk.Count > 0 && (full || size + item.Fragment.Length + 512 > Network.PoolClient.MaxBodyBytes))
            {
                foreach (var u in Fit(install, tracker, gameData, job, session, chunk)) yield return u;
                chunk = [];
                size = 0;
            }
            chunk.Add(item);
            size += item.Fragment.Length + 1;
        }
        if (chunk.Count > 0)
            foreach (var u in Fit(install, tracker, gameData, job, session, chunk)) yield return u;
    }

    /// <summary>One body, or two halves (and so on) when it is too large gzipped.</summary>
    private static IEnumerable<PoolUpload> Fit(string install, string tracker, string gameData, string? job, DateTimeOffset session,
        List<(bool Map, byte[] Fragment)> chunk)
    {
        var upload = Body(install, tracker, gameData, job, session, chunk);
        if (chunk.Count == 1 || (upload.Body.Length <= Network.PoolClient.MaxBodyBytes && upload.GzipLength <= Network.PoolClient.MaxGzipBytes))
        {
            if (upload.Body.Length <= Network.PoolClient.MaxBodyBytes && upload.GzipLength <= Network.PoolClient.MaxGzipBytes) yield return upload;
            yield break; // a single record too large for any body (can't happen within the record checks) is left out
        }
        var half = chunk.Count / 2;
        foreach (var u in Fit(install, tracker, gameData, job, session, chunk[..half])) yield return u;
        foreach (var u in Fit(install, tracker, gameData, job, session, chunk[half..])) yield return u;
    }

    private static PoolUpload Body(string install, string tracker, string gameData, string? job, DateTimeOffset session,
        List<(bool Map, byte[] Fragment)> chunk)
    {
        var bytes = Fragment(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("schema", Schema);
            w.WriteString("install", install);
            w.WriteString("tracker", tracker);
            w.WriteString("gameData", gameData);
            if (job is null) w.WriteNull("job");
            else w.WriteString("job", job);
            w.WriteStartArray("stretches");
            foreach (var c in chunk.Where(c => !c.Map)) w.WriteRawValue(c.Fragment, skipInputValidation: true);
            w.WriteEndArray();
            w.WriteStartArray("maps");
            foreach (var c in chunk.Where(c => c.Map)) w.WriteRawValue(c.Fragment, skipInputValidation: true);
            w.WriteEndArray();
            w.WriteEndObject();
        });
        return new PoolUpload(bytes, session, chunk.Count(c => !c.Map), chunk.Count(c => c.Map));
    }

    private static byte[] Fragment(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, Writer)) write(w);
        return stream.ToArray();
    }

    private static void WriteNullable(Utf8JsonWriter w, string name, long? value)
    {
        if (value is { } v) w.WriteNumber(name, v);
        else w.WriteNull(name);
    }

    private static string DayOf(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool DayOk(string day, DateOnly today) =>
        DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
        && d >= today.AddDays(-MaxAgeDays) && d <= today.AddDays(1);

    private static bool MapOk(string map) => NameOk(map, 60);

    private static bool NameOk(string name, int max) =>
        name.Length >= 1 && name.Length <= max && !name.Any(char.IsControl) && name.Trim().Length > 0;

    private static bool MultiplierOk(double x) => x is >= 1 and <= 5;

    private static bool TrackerOk(string tracker) => tracker.Length <= 16 && TrackerPattern().IsMatch(tracker);

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex Hex32();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Hex64();

    [GeneratedRegex(@"^([0-9a-f]{32})-")]
    private static partial Regex StretchPrefix();

    [GeneratedRegex(@"^\d+\.\d+\.\d+$")]
    private static partial Regex TrackerPattern();

    [GeneratedRegex(@"^\d+(\.\d+){0,3}$")]
    private static partial Regex GameDataPattern();
}
