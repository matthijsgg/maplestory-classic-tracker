using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Diagnostics;

/// <summary>One way the tracking is off right now. <see cref="Section"/>: the stats section it affects ("kills", "mesos").</summary>
public sealed record AccuracyIssue(string Section, string Text);

/// <summary>The tracking is off (<see cref="AccuracyWatch"/>), since <see cref="Since"/>.</summary>
public sealed record AccuracyAlert(IReadOnlyList<AccuracyIssue> Issues, DateTimeOffset Since)
{
    public string Describe() => string.Join("; ", Issues.Select(i => i.Text));
}

/// <summary>
/// The running totals <see cref="AccuracyWatch"/> compares. Each pairs what the messages gave with what an exact
/// source (the status bar, the inventory) says they missed or over-counted.
/// </summary>
public readonly record struct AccuracyCounters(
    long KillsRead,
    long KillsMissed,
    long KillExp,
    long OverCountedExp,
    long BonusLinesUnread,
    long MesosPickedUp,
    long MesosFilledIn)
{
    public static AccuracyCounters From(SessionSnapshot s) => new(
        s.Kills?.Seen ?? 0, s.Kills?.EstimatedMissed ?? 0, s.Kills?.Exp ?? 0, s.Kills?.OverCountedExp ?? 0,
        s.Kills?.BonusUnreadCount ?? 0, s.Mesos.PickedUp, s.Mesos.FilledIn);

    public static AccuracyCounters operator -(AccuracyCounters a, AccuracyCounters b) => new(
        a.KillsRead - b.KillsRead, a.KillsMissed - b.KillsMissed, a.KillExp - b.KillExp, a.OverCountedExp - b.OverCountedExp,
        a.BonusLinesUnread - b.BonusLinesUnread, a.MesosPickedUp - b.MesosPickedUp, a.MesosFilledIn - b.MesosFilledIn);

    internal bool AnyBelow(AccuracyCounters b) =>
        KillsRead < b.KillsRead || KillsMissed < b.KillsMissed || KillExp < b.KillExp || OverCountedExp < b.OverCountedExp ||
        BonusLinesUnread < b.BonusLinesUnread || MesosPickedUp < b.MesosPickedUp || MesosFilledIn < b.MesosFilledIn;
}

/// <summary>
/// Tells when the tracking is noticeably off, so that is the moment to record the pickup log (or keep diagnostics
/// on). Over the last <see cref="Window"/>, it looks at what the exact sources had to correct:
/// <list type="bullet">
/// <item>kills whose message was missed (bar EXP no message explained): at least <see cref="MinMissedKills"/> and
/// <see cref="MissedKillShare"/> of the kills;</item>
/// <item>EXP read from messages that the bar never showed (lines read twice, misread amounts): at least
/// <see cref="OverCountedShare"/> of the kill EXP;</item>
/// <item>party bonus lines the bar showed but the reader didn't: at least <see cref="MinBonusUnread"/> and
/// <see cref="BonusUnreadShare"/> of the kills;</item>
/// <item>mesos whose message was missed, found when the inventory was opened: at least <see cref="FilledInShare"/>
/// of the mesos picked up;</item>
/// <item>the map now: its monsters give none of the solo kills' EXP there (<see cref="KillStats.MobsDoNotFit"/>), so
/// the minimap was misread.</item>
/// </list>
/// A few misses are normal (messages fade fast); these are well above that. The alert stays at least
/// <see cref="Hold"/> after the last time it applied, so it doesn't flicker.
/// </summary>
public sealed class AccuracyWatch
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Hold = TimeSpan.FromMinutes(1);

    public const int MinMissedKills = 3;
    public const double MissedKillShare = 0.15;
    public const double OverCountedShare = 0.05;
    public const int MinBonusUnread = 3;
    public const double BonusUnreadShare = 0.2;
    public const double FilledInShare = 0.1;

    private readonly LinkedList<(DateTimeOffset At, AccuracyCounters Counters)> _samples = new();
    private AccuracyAlert? _alert;
    private DateTimeOffset _lastBad;

    public AccuracyAlert? Alert => _alert;

    /// <summary>The totals now (once a second or so). Returns the alert, or null while the tracking looks right.</summary>
    /// <param name="misfitMap">The map now, when its monsters don't fit the kills (<see cref="MisfitMap"/>).</param>
    public AccuracyAlert? Observe(DateTimeOffset now, AccuracyCounters counters, string? misfitMap = null)
    {
        // A new session: its totals start again from zero.
        if (_samples.Last is { } last && counters.AnyBelow(last.Value.Counters)) Reset();
        _samples.AddLast((now, counters));
        // Keep one sample from before the window as its baseline.
        while (_samples.First?.Next is { } next && next.Value.At <= now - Window) _samples.RemoveFirst();

        var issues = Issues(counters - _samples.First!.Value.Counters);
        if (misfitMap is not null) issues.Add(new("kills", $"the EXP doesn't fit {misfitMap}'s monsters: map misread?"));
        if (issues.Count > 0)
        {
            _lastBad = now;
            _alert = new AccuracyAlert(issues, _alert?.Since ?? now);
        }
        else if (_alert is not null && now - _lastBad > Hold)
        {
            _alert = null;
        }
        return _alert;
    }

    /// <summary>The session's map, when the kills there say its monsters were misread (<see cref="KillStats.MobsDoNotFit"/>).</summary>
    public static string? MisfitMap(SessionSnapshot s) =>
        s.MapName is { } map && s.Kills?.MobsDoNotFit.FirstOrDefault(m => Parsing.MapNames.Same(m, map)) is { } misfit ? misfit : null;

    public void Reset()
    {
        _samples.Clear();
        _alert = null;
    }

    private static List<AccuracyIssue> Issues(AccuracyCounters d)
    {
        var issues = new List<AccuracyIssue>();
        var kills = d.KillsRead + d.KillsMissed;
        if (d.KillsMissed >= MinMissedKills && d.KillsMissed >= MissedKillShare * kills)
            issues.Add(new("kills", $"{d.KillsMissed} of {kills} kills missed"));
        if (d.OverCountedExp > 0 && d.OverCountedExp >= OverCountedShare * d.KillExp)
            issues.Add(new("kills", $"{d.OverCountedExp} EXP read the bar never showed"));
        if (d.BonusLinesUnread >= MinBonusUnread && d.BonusLinesUnread >= BonusUnreadShare * kills)
            issues.Add(new("kills", $"{d.BonusLinesUnread} party bonus lines unread"));
        if (d.MesosFilledIn > 0 && d.MesosFilledIn >= FilledInShare * d.MesosPickedUp)
            issues.Add(new("mesos", $"{d.MesosFilledIn} mesos missed (seen in inventory)"));
        return issues;
    }
}
