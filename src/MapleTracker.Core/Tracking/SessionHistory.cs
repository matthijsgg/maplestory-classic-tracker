using System.Text.Json;

namespace MapleTracker.Core.Tracking;

/// <summary>
/// Reads sessions.jsonl back as typed records, for the map tier list, the history graph and goals.
/// Lines that can't be read are skipped (and counted). Lines from older versions have no per-map data: they
/// get one <see cref="SessionMapRecord"/> for their last map, marked <see cref="SessionMapRecord.Approximate"/>.
/// </summary>
public sealed class SessionHistory(string path)
{
    public static SessionHistory Default() => new(SessionLog.Default().FilePath);

    public sealed record Result(IReadOnlyList<SessionRecord> Sessions, int SkippedLines);

    /// <summary>All sessions, oldest first. A missing file is an empty history.</summary>
    public Result Read()
    {
        if (!File.Exists(path)) return new Result([], 0);
        var sessions = new List<SessionRecord>();
        var skipped = 0;
        string[] lines;
        try
        {
            lines = ReadShared(path);
        }
        catch (IOException)
        {
            return new Result([], 0);
        }
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var record = JsonSerializer.Deserialize<SessionRecord>(line, SessionLog.Json);
                if (record is null || record.Started == default)
                {
                    skipped++;
                    continue;
                }
                sessions.Add(record.ByMap is null ? WithApproximateMap(record) : record);
            }
            catch (JsonException)
            {
                skipped++;
            }
        }
        return new Result(sessions.OrderBy(s => s.Started).ToList(), skipped);
    }

    /// <summary>
    /// An older line: everything counted on its last map. Potion use wasn't tracked then, so the items' NPC
    /// value is what the profit adds to the mesos picked up.
    /// </summary>
    private static SessionRecord WithApproximateMap(SessionRecord r) => r with
    {
        ByMap =
        [
            new SessionMapRecord
            {
                Map = string.IsNullOrWhiteSpace(r.Map) ? KillTracker.UnknownMap : r.Map,
                Level = null,
                PlayMinutes = r.PlayMinutes,
                ExpGained = r.ExpGained,
                MesosPickedUp = r.MesosPickedUp,
                ItemsNpcValue = Math.Max(0, r.Profit - r.MesosPickedUp),
                Kills = r.Kills is { } k ? k.Seen - (k.PartnerKills ?? 0) : 0,
                Approximate = true,
            },
        ],
    };

    /// <summary>Reads while the app may be appending to the file.</summary>
    private static string[] ReadShared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n');
    }
}
