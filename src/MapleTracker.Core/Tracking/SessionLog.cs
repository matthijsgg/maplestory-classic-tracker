using System.Text.Json;
using System.Text.Json.Serialization;
using MapleTracker.Core.Party;

namespace MapleTracker.Core.Tracking;

/// <summary>
/// One line of sessions.jsonl: a session's summary. Written by <see cref="SessionLog"/>, read back by
/// <see cref="SessionHistory"/>. Lines written by older versions lack the newer fields (null).
/// </summary>
public sealed record SessionRecord
{
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset Ended { get; init; }
    public double PlayMinutes { get; init; }

    /// <summary>The map at the end of the session. See <see cref="ByMap"/> for where the gains came from.</summary>
    public string? Map { get; init; }

    public long ExpGained { get; init; }
    public double ExpPerHour { get; init; }

    /// <summary>
    /// Some of the EXP was worked out from the bar's percentage, not read (from about level 57). Only written when true.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExpApproximate { get; init; }

    public int LevelUps { get; init; }
    public int Deaths { get; init; }
    public long MesosPickedUp { get; init; }
    public long? MesosNet { get; init; }
    public long Profit { get; init; }
    public Dictionary<string, long>? Drops { get; init; }

    /// <summary>
    /// Drops whose name wasn't read for certain, by the reading ("Ho?ny Mush"): counted, but not as any item. Null in lines
    /// from older versions, which listed them among <see cref="Drops"/>, and when there were none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, long>? Unidentified { get; init; }
    public Dictionary<string, long>? PotionsUsed { get; init; }
    public SessionKills? Kills { get; init; }

    /// <summary>The character level at the end of the session, when set.</summary>
    public int? Level { get; init; }

    /// <summary>Minutes taken off as idle (auto-pause). Null in lines from older versions.</summary>
    public double? IdleMinutes { get; init; }

    /// <summary>
    /// False when auto-pause was off at some point in the session, so its rates may include AFK time. Null in lines
    /// from older versions (which had no auto-pause).
    /// </summary>
    public bool? AutoPause { get; init; }

    /// <summary>Gains per map and level. Null in lines from older versions.</summary>
    public List<SessionMapRecord>? ByMap { get; init; }

    /// <summary>
    /// Kills and pickups per stretch of play, for drop rates (<see cref="DropRates"/>). Each stands on its own and names
    /// nobody, so these alone can be shared later. Null in lines from older versions, and when nothing was killed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DropStretch>? DropData { get; init; }

    /// <summary>
    /// What the party gave, as ranges; nothing about who the others were. Null in lines from older versions, and without party kills.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionParty? Party { get; init; }

    /// <summary>
    /// Which of the player's characters played it (<see cref="Characters.CharacterRecord.Id"/>, in characters.json): an opaque id, never
    /// the name. Null in lines from older versions, and when it wasn't one character all through.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Character { get; init; }

    /// <summary>
    /// The game data build (maplestory.io's version, as <see cref="DropStretch.GameData"/>) the names were checked against when the
    /// session was saved; null when none was loaded, and in lines from older versions. Shared data needs it for sessions with map
    /// gains but no drop stretches.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GameData { get; init; }

    /// <summary>Saved by the autosave and added after a crash or shutdown, so it may miss up to 5 minutes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Recovered { get; init; }

    public static SessionRecord From(DateTimeOffset startedAt, SessionSnapshot s, bool recovered = false,
        IReadOnlyList<DropStretch>? dropData = null, PartySummary? party = null, string? character = null) => new()
    {
        Character = character,
        GameData = s.GameData,
        Party = SessionParty.From(party),
        DropData = dropData is { Count: > 0 } ? dropData.ToList() : null,
        Started = startedAt,
        Ended = s.At,
        PlayMinutes = Math.Round(s.PlayTime.TotalMinutes, 1),
        Map = s.MapName,
        ExpGained = s.Exp.GainedSession,
        ExpPerHour = Math.Round(s.Exp.PerHourSession),
        ExpApproximate = s.Exp.Approximate,
        LevelUps = s.Exp.LevelUps,
        Deaths = s.Exp.Deaths,
        MesosPickedUp = s.Mesos.PickedUp,
        MesosNet = s.Mesos.NetChange,
        // As counted when saved: with "Remove consumables from profit" as it was then.
        Profit = s.Profit.Profit,
        Drops = s.Drops.Where(d => d.Known).GroupBy(d => d.Item).ToDictionary(g => g.Key, g => g.Sum(d => d.Count)),
        Unidentified = s.Drops.Any(d => !d.Known)
            ? s.Drops.Where(d => !d.Known).GroupBy(d => d.Item).ToDictionary(g => g.Key, g => g.Sum(d => d.Count))
            : null,
        PotionsUsed = new Dictionary<string, long>(s.PotionsUsed),
        Kills = s.Kills is { } k
            ? new SessionKills
            {
                Seen = k.Seen,
                EstimatedMissed = k.EstimatedMissed,
                ExpFromKills = k.Exp,
                OtherExp = k.OtherExp,
                MissedUnknown = k.MissedUnknown,
                ByMob = k.Lines.Select(l => new SessionKillLine
                {
                    Mob = l.Mob, ExpEach = l.ExpEach, Kills = l.Kills, Exp = l.Exp, Probable = l.Probable, Estimated = l.Estimated,
                    Party = l.Regime == KillRegime.Shared ? true : null,
                }).ToList(),
                PartyBonusExp = k.PartyBonusExp > 0 ? k.PartyBonusExp : null,
                PartnerKills = k.PartnerKills > 0 ? k.PartnerKills : null,
                // EXP per kill → how many, per map: lets the mobs be named later, once mob data is available.
                ExpAmountsByMap = AmountsJson(k.AmountsByMap)!,
                SoloAmountsByMap = AmountsJson(k.SoloAmountsByMap),
                PartyAmountsByMap = AmountsJson(k.PartyAmountsByMap),
                PartyEpisodes = k.Episodes is { Count: > 0 } episodes
                    ? episodes.Select(e => new SessionPartyEpisode
                    {
                        Map = e.Map, Kills = e.Kills, BonusPercent = e.BonusPercent, Floors = e.Floors.ToList(), Members = e.Members,
                    }).ToList()
                    : null,
            }
            : null,
        Level = s.Level,
        IdleMinutes = s.Idle is { } idle ? Math.Round(idle.Total.TotalMinutes, 1) : null,
        AutoPause = s.Idle?.AutoPauseOn,
        ByMap = s.ByMap?.Select(m => new SessionMapRecord
        {
            Map = m.Map,
            Level = m.Level,
            ExpRequirement = m.ExpRequirement,
            PlayMinutes = Math.Round(m.PlayTime.TotalMinutes, 2),
            ExpGained = m.Exp,
            ExpApproximate = m.ExpApproximate,
            MesosPickedUp = m.Mesos,
            ItemsNpcValue = m.ItemsNpcValue,
            ItemsFmValue = m.ItemsFreeMarketValue,
            ConsumablesNpcValue = m.ConsumablesNpcValue,
            ConsumablesFmValue = m.ConsumablesFreeMarketValue,
            ItemsValue = m.ItemsValue,
            ConsumablesValue = m.ConsumablesValue,
            PotionCost = m.PotionCost,
            Kills = m.Kills,
        }).ToList(),
        Recovered = recovered,
    };

    private static Dictionary<string, Dictionary<string, long>>? AmountsJson(
        IReadOnlyDictionary<string, IReadOnlyDictionary<long, long>>? amounts) =>
        amounts?.ToDictionary(m => m.Key, m => m.Value.ToDictionary(a => a.Key.ToString(), a => a.Value));
}

/// <summary>A session's gains on one map at one level (<see cref="MapLine"/>).</summary>
public sealed record SessionMapRecord
{
    public string Map { get; init; } = "";
    public int? Level { get; init; }
    public long? ExpRequirement { get; init; }
    public double PlayMinutes { get; init; }
    public long ExpGained { get; init; }

    /// <summary>As <see cref="SessionRecord.ExpApproximate"/>, for this map.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExpApproximate { get; init; }
    public long MesosPickedUp { get; init; }

    /// <summary>Items looted, at NPC sell prices as known when the session was saved.</summary>
    public long ItemsNpcValue { get; init; }

    /// <summary>Items looted at Free Market prices, null when none was known.</summary>
    public long? ItemsFmValue { get; init; }

    /// <summary>
    /// The part of <see cref="ItemsNpcValue"/> that is potions and food, left out while "Remove consumables from
    /// profit" is on. 0 in lines from older versions.
    /// </summary>
    public long ConsumablesNpcValue { get; init; }

    /// <summary>The part of <see cref="ItemsFmValue"/> that is potions and food; null when none was known.</summary>
    public long? ConsumablesFmValue { get; init; }

    /// <summary>
    /// Items looted, each at NPC or FM by its category's choice when saved (the plan's 10b). Null in lines from older
    /// versions: those count at NPC.
    /// </summary>
    public long? ItemsValue { get; init; }

    /// <summary>The part of <see cref="ItemsValue"/> that is potions and food.</summary>
    public long? ConsumablesValue { get; init; }

    public long PotionCost { get; init; }
    public long Kills { get; init; }

    /// <summary>
    /// Worked out from an older line without per-map data: the whole session counted as its last map, at no
    /// known level. Never written.
    /// </summary>
    [JsonIgnore]
    public bool Approximate { get; init; }
}

/// <summary>
/// A session's kills. <see cref="ExpAmountsByMap"/> holds every kill's EXP (the share, in a party); of those,
/// <see cref="SoloAmountsByMap"/> and <see cref="PartyAmountsByMap"/> the ones known to be solo or shared, the
/// rest unknown. Lines from older versions have only <see cref="ExpAmountsByMap"/>: all unknown.
/// </summary>
public sealed record SessionKills
{
    public long Seen { get; init; }
    public long EstimatedMissed { get; init; }
    public long ExpFromKills { get; init; }
    public long OtherExp { get; init; }

    /// <summary>
    /// For some of the kills the bar showed only a percentage, so <see cref="EstimatedMissed"/> and <see cref="OtherExp"/>
    /// leave out what was missed then. Only written when true.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MissedUnknown { get; init; }
    public List<SessionKillLine>? ByMob { get; init; }
    public Dictionary<string, Dictionary<string, long>>? ExpAmountsByMap { get; init; }
    public Dictionary<string, Dictionary<string, long>>? SoloAmountsByMap { get; init; }
    public Dictionary<string, Dictionary<string, long>>? PartyAmountsByMap { get; init; }

    /// <summary>All party bonus EXP (part of <see cref="ExpFromKills"/>); null without any.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? PartyBonusExp { get; init; }

    /// <summary>Of <see cref="Seen"/>: kills by party members (yellow EXP lines); null without any.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? PartnerKills { get; init; }

    /// <summary>Your own kills as the Kills panel counts them (<see cref="KillStats.Own"/>), and the party's.</summary>
    [JsonIgnore]
    public long Own => KillStats.OwnOf(Seen, EstimatedMissed, PartnerKills ?? 0);

    [JsonIgnore]
    public long OfParty => Math.Max(0, Seen + EstimatedMissed - Own);

    /// <summary>Stretches of shared kills with one party, so their mobs can be named later (docs/PARTY-EXP-PLAN.md, 3.4).</summary>
    public List<SessionPartyEpisode>? PartyEpisodes { get; init; }
}

public sealed record SessionPartyEpisode
{
    public string Map { get; init; } = "";
    public int Kills { get; init; }

    /// <summary>The party bonus read from the yellow lines, in %; null when none was read.</summary>
    public double? BonusPercent { get; init; }

    /// <summary>Share amounts that repeated exactly: the kills where you did no damage.</summary>
    public List<long>? Floors { get; init; }

    public int? Members { get; init; }
}

public sealed record SessionKillLine
{
    public string? Mob { get; init; }
    public long? ExpEach { get; init; }
    public long Kills { get; init; }
    public long Exp { get; init; }
    public bool Probable { get; init; }
    public bool Estimated { get; init; }

    /// <summary>True for a line of kills shared with the party (EXP includes the party bonus).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Party { get; init; }

    /// <summary>The map of an unnamed party line: only in sessions saved before 2026-12-04, when those were per map.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Map { get; init; }
}

/// <summary>
/// Appends a one-line summary per session to sessions.jsonl on this PC (never uploaded). Every few minutes the
/// running session is also saved to current-session.json (<see cref="SaveCurrent"/>), so a crash or shutdown
/// loses little: on the next start <see cref="RecoverCurrent"/> appends it, marked recovered.
/// </summary>
public sealed class SessionLog(string path)
{
    /// <summary>How often the running session is saved.</summary>
    public static readonly TimeSpan AutosaveInterval = TimeSpan.FromMinutes(5);

    /// <summary>Sessions shorter than this aren't written.</summary>
    public static readonly TimeSpan MinPlayTime = TimeSpan.FromMinutes(1);

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static SessionLog Default() => new(Path.Combine(AppInfo.SettingsDirectory, "sessions.jsonl"));

    public string FilePath => path;

    /// <summary>Where the running session is saved between autosaves: next to sessions.jsonl.</summary>
    public string CurrentPath => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "current-session.json");

    /// <summary>The session ended (reset or exit): adds its line and drops the autosave, which it replaces.</summary>
    /// <param name="character">Which character played it (<see cref="SessionRecord.Character"/>).</param>
    public void Append(DateTimeOffset startedAt, SessionSnapshot s, IReadOnlyList<DropStretch>? dropData = null, PartySummary? party = null,
        string? character = null)
    {
        if (s.PlayTime >= MinPlayTime) AppendRecord(SessionRecord.From(startedAt, s, dropData: dropData, party: party, character: character));
        DeleteCurrent();
    }

    /// <summary>Saves the running session, replacing the last autosave.</summary>
    public void SaveCurrent(DateTimeOffset startedAt, SessionSnapshot s, IReadOnlyList<DropStretch>? dropData = null, PartySummary? party = null,
        string? character = null)
    {
        if (s.PlayTime < MinPlayTime) return;
        Directory.CreateDirectory(Path.GetDirectoryName(CurrentPath)!);
        var temp = CurrentPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(SessionRecord.From(startedAt, s, recovered: true, dropData, party, character), Json));
        File.Move(temp, CurrentPath, overwrite: true);
    }

    /// <summary>
    /// At start-up: a session left in current-session.json didn't end normally. Adds it to sessions.jsonl
    /// (marked recovered) and deletes the file. Returns it, or null when there was none (or it was unreadable).
    /// </summary>
    public SessionRecord? RecoverCurrent()
    {
        if (!File.Exists(CurrentPath)) return null;
        SessionRecord? record = null;
        try
        {
            record = JsonSerializer.Deserialize<SessionRecord>(File.ReadAllText(CurrentPath), Json);
        }
        catch (JsonException)
        {
        }
        if (record is not null) AppendRecord(record with { Recovered = true });
        DeleteCurrent();
        return record;
    }

    private void AppendRecord(SessionRecord record)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.AppendAllText(path, JsonSerializer.Serialize(record, Json) + Environment.NewLine);
    }

    private void DeleteCurrent()
    {
        try
        {
            File.Delete(CurrentPath);
        }
        catch (IOException)
        {
        }
    }
}
