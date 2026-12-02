using System.Text.Json;

namespace MapleTracker.Core.Tracking;

/// <summary>Appends a one-line summary per session to sessions.jsonl on this PC (never uploaded).</summary>
public sealed class SessionLog(string path)
{
    public static SessionLog Default() => new(Path.Combine(AppInfo.SettingsDirectory, "sessions.jsonl"));

    public string FilePath => path;

    public void Append(DateTimeOffset startedAt, SessionSnapshot s)
    {
        if (s.PlayTime < TimeSpan.FromMinutes(1)) return;
        var entry = new
        {
            started = startedAt,
            ended = s.At,
            playMinutes = Math.Round(s.PlayTime.TotalMinutes, 1),
            map = s.MapName,
            expGained = s.Exp.GainedSession,
            expPerHour = Math.Round(s.Exp.PerHourSession),
            levelUps = s.Exp.LevelUps,
            deaths = s.Exp.Deaths,
            mesosPickedUp = s.Mesos.PickedUp,
            mesosNet = s.Mesos.NetChange,
            profit = s.Profit.Profit,
            drops = s.Drops.ToDictionary(d => d.Item, d => d.Count),
            potionsUsed = s.PotionsUsed,
            kills = s.Kills is { } k
                ? new
                {
                    seen = k.Seen,
                    estimatedMissed = k.EstimatedMissed,
                    expFromKills = k.Exp,
                    otherExp = k.OtherExp,
                    byMob = k.Lines.Select(l => new { mob = l.Mob, expEach = l.ExpEach, kills = l.Kills, exp = l.Exp, probable = l.Probable, estimated = l.Estimated }),
                    // EXP per kill → how many, per map: lets the mobs be named later, once mob data is available.
                    expAmountsByMap = k.AmountsByMap.ToDictionary(m => m.Key, m => m.Value.ToDictionary(a => a.Key.ToString(), a => a.Value)),
                }
                : null,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, JsonSerializer.Serialize(entry) + Environment.NewLine);
    }
}
