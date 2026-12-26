using System.Text.Json;
using System.Text.Json.Serialization;

namespace MapleTracker.Core.Tracking;

public enum GoalKind
{
    /// <summary>Gain <see cref="Goal.Target"/> EXP.</summary>
    GainExp,

    /// <summary>Reach <see cref="Goal.Target"/>% of the level you were at when the goal was set (100: finish it).</summary>
    ReachPercent,

    /// <summary>Reach level <see cref="Goal.Target"/>. Needs your level to be set. Progress and ETA follow the EXP
    /// each level takes (<see cref="ExpTable"/>).</summary>
    ReachLevel,

    /// <summary>A "worth" of <see cref="Goal.Target"/> mesos: mesos + items looted − potions used.</summary>
    MesoWorth,
}

/// <summary>
/// One goal, kept in goals.json. EXP and meso goals add up over sessions and restarts until reached or removed,
/// unless <see cref="OnlyThisSession"/>.
/// <para>How the adding up works: <see cref="Carried"/> holds what earlier sessions added, and
/// <see cref="OpenSession"/>/<see cref="OpenAmount"/> what the running session has added so far. When a new session
/// starts (a reset, or MapleTracker starting again, also after a crash), the open amount is moved into
/// <see cref="Carried"/>. goals.json is saved with the autosave, so a crash loses as little as the session does.</para>
/// </summary>
public sealed class Goal
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public GoalKind Kind { get; set; }

    /// <summary>EXP, a percentage (1–100), a level, or mesos, by <see cref="Kind"/>.</summary>
    public double Target { get; set; }

    /// <summary>Count only the running session; a new session starts from zero.</summary>
    public bool OnlyThisSession { get; set; }

    /// <summary>Meso goal: the inventory's meso count instead of mesos picked up, when known (includes NPC spending).</summary>
    public bool UseInventoryMesos { get; set; }

    public DateTimeOffset Created { get; set; }

    /// <summary>When it was reached; null while open.</summary>
    public DateTimeOffset? Done { get; set; }

    /// <summary>The level it was set at (ReachPercent, ReachLevel), and for ReachLevel the % into it then.</summary>
    public int? StartLevel { get; set; }
    public double StartPercent { get; set; }

    // Adding up across sessions (GainExp, MesoWorth), and level-ups seen (ReachPercent without a level set).
    public double Carried { get; set; }
    public DateTimeOffset? OpenSession { get; set; }
    public double OpenBaseline { get; set; }
    public double OpenAmount { get; set; }
    public int LevelUpsBaseline { get; set; }
    public bool LevelPassed { get; set; }

    /// <summary>EXP goal: some of it was worked out from the bar's percentage (<see cref="ExpStats.Approximate"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Approximate { get; set; }

    /// <summary>Adds up what sessions gain (EXP, worth), rather than following a state (%, level).</summary>
    [JsonIgnore]
    public bool Cumulative => Kind is GoalKind.GainExp or GoalKind.MesoWorth;
}

/// <summary>Where a goal stands now.</summary>
/// <param name="Current">EXP, mesos, % or levels reached, in the goal's own unit.</param>
/// <param name="Fraction">0–1.</param>
/// <param name="Eta">Time to reach it at the current rate; null while idle or when it can't be told.</param>
/// <param name="Notes">Why the number may be off or the ETA is missing ("3 items unpriced").</param>
/// <param name="JustDone">Reached at this update: the panels flash once.</param>
public sealed record GoalProgress(
    Goal Goal,
    double Current,
    double Target,
    double Fraction,
    TimeSpan? Eta,
    IReadOnlyList<string> Notes,
    bool JustDone);

/// <summary>What a goal update needs besides the session.</summary>
/// <param name="ExpRate">EXP/h to estimate with (the rate time to next level uses).</param>
/// <param name="PotionsTracked">False while potion use can't be read: meso goals then say so.</param>
public sealed record GoalContext(
    DateTimeOffset SessionStarted,
    int? Level,
    double ExpRate,
    bool PotionsTracked);

/// <summary>The goals file: the goals, and items left out of meso goals.</summary>
public sealed class GoalBook
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public List<Goal> Goals { get; set; } = [];

    /// <summary>Items that don't count for meso goals (quest items you won't sell).</summary>
    public List<string> ExcludedItems { get; set; } = [];

    public static string DefaultPath => Path.Combine(AppInfo.SettingsDirectory, "goals.json");

    public static GoalBook Load(string path)
    {
        if (!File.Exists(path)) return new GoalBook();
        try
        {
            return JsonSerializer.Deserialize<GoalBook>(File.ReadAllText(path), Json) ?? new GoalBook();
        }
        catch (JsonException)
        {
            return new GoalBook();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, overwrite: true);
    }

    public bool IsExcluded(string item) => ExcludedItems.Any(x => string.Equals(x, item.Trim(), StringComparison.OrdinalIgnoreCase));

    public void SetExcluded(string item, bool excluded)
    {
        ExcludedItems.RemoveAll(x => string.Equals(x, item.Trim(), StringComparison.OrdinalIgnoreCase));
        if (excluded) ExcludedItems.Add(item.Trim());
    }

    /// <summary>Adds a goal that starts counting now: what the running session already has doesn't count.</summary>
    public Goal Add(Goal goal, SessionSnapshot s, GoalContext c)
    {
        goal.Created = s.At;
        goal.Done = null;
        goal.Carried = 0;
        goal.OpenSession = c.SessionStarted;
        goal.OpenBaseline = SessionAmount(goal, s);
        goal.OpenAmount = 0;
        goal.LevelUpsBaseline = s.Exp.LevelUps;
        goal.LevelPassed = false;
        goal.StartLevel = c.Level;
        goal.StartPercent = (double)(s.Exp.CurrentPercent ?? 0);
        Goals.Add(goal);
        return goal;
    }

    public void Remove(Guid id) => Goals.RemoveAll(g => g.Id == id);

    /// <summary>Drops the goals already reached (at startup: they were seen being reached last time). Returns how many.</summary>
    public int RemoveDone() => Goals.RemoveAll(g => g.Done is not null);

    /// <summary>Brings every goal up to date with the session (about once a second) and says where each stands.</summary>
    public IReadOnlyList<GoalProgress> Update(SessionSnapshot s, GoalContext c) =>
        Goals.Select(g => Update(g, s, c)).ToList();

    private GoalProgress Update(Goal g, SessionSnapshot s, GoalContext c)
    {
        var notes = new List<string>();
        if (g.Done is not null) return new GoalProgress(g, g.Target, g.Target, 1, null, notes, false);

        if (g.OpenSession != c.SessionStarted)
        {
            // A new session: what the last one added is kept (or dropped, for this-session-only goals).
            g.Carried = g.OnlyThisSession ? 0 : g.Carried + g.OpenAmount;
            g.OpenSession = c.SessionStarted;
            g.OpenBaseline = 0;
            g.OpenAmount = 0;
            g.LevelUpsBaseline = 0;
            if (g.OnlyThisSession) g.Approximate = false;
        }
        if (s.Exp.LevelUps > g.LevelUpsBaseline) g.LevelPassed = true;

        var idle = s.Idle is { IsIdle: true };
        double current, target = g.Target;
        TimeSpan? eta = null;
        switch (g.Kind)
        {
            case GoalKind.GainExp:
            case GoalKind.MesoWorth:
            {
                g.OpenAmount = SessionAmount(g, s) - g.OpenBaseline;
                if (g.Kind == GoalKind.GainExp && s.Exp.Approximate && g.OpenAmount > 0) g.Approximate = true;
                current = g.Carried + g.OpenAmount;
                var rate = g.Kind == GoalKind.GainExp ? c.ExpRate : WorthPerHour(g, s);
                if (rate > 0 && current < target) eta = LevelEtas.Hours((target - current) / rate);
                if (g.Kind == GoalKind.MesoWorth) notes.AddRange(WorthNotes(g, s, c));
                break;
            }
            case GoalKind.ReachPercent:
            {
                // Past the level it was set for: done. Otherwise the % into the level.
                var passed = g.LevelPassed || (c.Level is { } lv && g.StartLevel is { } start && lv > start);
                current = passed ? target : (double)(s.Exp.CurrentPercent ?? 0);
                if (!passed && s.Exp is { ExpToLevel: null, PercentPerHour: > 0 and var percentRate } && target > current)
                    eta = LevelEtas.Hours((target - current) / percentRate); // the level isn't known: by the percentage alone
                if (!passed && s.Exp is { CurrentExp: { } exp, ExpToLevel: { } toGo } && c.ExpRate > 0)
                {
                    var need = target / 100 * (exp + toGo) - exp;
                    if (need > 0) eta = LevelEtas.Hours(need / c.ExpRate);
                }
                break;
            }
            default: // ReachLevel
            {
                if (c.Level is not { } level)
                {
                    current = 0;
                    notes.Add("set your level (Settings → Display) to follow this goal");
                    break;
                }
                var pct = (double)(s.Exp.CurrentPercent ?? 0);
                current = level + pct / 100;
                var startLevel = g.StartLevel ?? level;
                var togo = (int)target - level;
                if (level >= target)
                {
                    current = target;
                }
                else if (NeedForLevel(level, pct, (int)target, s.Exp.ExpToLevel) is { } need)
                {
                    if (c.ExpRate > 0) eta = LevelEtas.Hours(need / c.ExpRate);
                }
                else if (togo > 1)
                {
                    notes.Add($"{togo} levels to go");
                }
                // The bar runs from where you were when it was set, weighed by the EXP each level takes (the EXP
                // table); past the table, every level counts the same.
                double fraction;
                if (ExpTable.At(startLevel, g.StartPercent) is { } fromExp && ExpTable.ToReach((int)target) is { } targetExp &&
                    targetExp > fromExp && ExpTable.At(level, pct) is { } nowExp)
                {
                    fraction = Math.Clamp((nowExp - fromExp) / (targetExp - fromExp), 0, 1);
                }
                else
                {
                    var from = startLevel + g.StartPercent / 100;
                    var span = target - from;
                    fraction = span > 0 ? Math.Clamp((current - from) / span, 0, 1) : 1;
                }
                return Finish(g, s, current, target, fraction, idle ? null : eta, notes);
            }
        }
        var f = target > 0 ? Math.Clamp(current / target, 0, 1) : 1;
        return Finish(g, s, current, target, f, idle ? null : eta, notes);
    }

    /// <summary>
    /// EXP still needed from <paramref name="percent"/>% into <paramref name="level"/> to reach <paramref name="target"/>:
    /// what is left of this level (as the status bar says, else from the EXP table) plus the levels between, from the
    /// table. Null when that can't be told.
    /// </summary>
    internal static double? NeedForLevel(int level, double percent, int target, long? expToLevel)
    {
        if (target <= level) return 0;
        double? need = expToLevel is { } left ? left : ExpTable.ToNext(level) is { } next ? next * (1 - Math.Clamp(percent, 0, 100) / 100) : null;
        for (var l = level + 1; l < target && need is not null; l++)
            need = ExpTable.ToNext(l) is { } n ? need + n : null;
        return need;
    }

    private static GoalProgress Finish(Goal g, SessionSnapshot s, double current, double target, double fraction,
        TimeSpan? eta, List<string> notes)
    {
        var done = current >= target;
        if (done) g.Done = s.At;
        return new GoalProgress(g, current, target, done ? 1 : fraction, done ? null : eta, notes, done);
    }

    /// <summary>What the running session adds to a cumulative goal (before the baseline).</summary>
    private double SessionAmount(Goal g, SessionSnapshot s) => g.Kind switch
    {
        GoalKind.GainExp => s.Exp.GainedSession,
        GoalKind.MesoWorth => Worth(g, s).Worth,
        _ => 0,
    };

    /// <summary>Mesos/h worth this session, null in the first minute.</summary>
    private double WorthPerHour(Goal g, SessionSnapshot s) =>
        s.PlayTime >= ExpTracker.MinRateTime ? Worth(g, s).Worth / s.PlayTime.TotalHours : 0;

    /// <summary>
    /// Worth = mesos (picked up, or the inventory's change when chosen and known) + value of the items looted (NPC or
    /// FM per category, as profit counts them; excluded items and, with "Remove consumables from profit" on, potions
    /// and food left out; unpriced items count 0) − potion cost.
    /// </summary>
    public (double Worth, int Unpriced, bool InventoryUsed) Worth(Goal g, SessionSnapshot s)
    {
        var inventory = g.UseInventoryMesos && s.Mesos.NetChange is not null;
        double total = inventory ? s.Mesos.NetChange!.Value : s.Mesos.PickedUp;
        var unpriced = 0;
        foreach (var d in s.Drops)
        {
            if (!d.Counted || !d.Known || IsExcluded(d.Item)) continue;
            if (d.Value is { } v) total += v;
            else unpriced++;
        }
        return (total - s.Profit.PotionCost, unpriced, inventory);
    }

    private IEnumerable<string> WorthNotes(Goal g, SessionSnapshot s, GoalContext c)
    {
        var (_, unpriced, inventory) = Worth(g, s);
        if (unpriced > 0) yield return $"{unpriced} item{(unpriced == 1 ? "" : "s")} unpriced";
        if (g.UseInventoryMesos && !inventory) yield return "open the inventory once to use its meso count";
        if (!c.PotionsTracked) yield return "potion use not tracked yet";
    }
}
