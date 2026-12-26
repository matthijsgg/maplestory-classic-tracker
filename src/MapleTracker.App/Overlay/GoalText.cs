using System;
using System.Globalization;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App.Overlay;

/// <summary>How goals are written, the same in the panels, the Overview tab and the Goals tab.</summary>
internal static class GoalText
{
    public static string Title(Goal g)
    {
        var title = g.Kind switch
        {
            GoalKind.GainExp => $"Gain {Format.Compact(g.Target)} EXP",
            GoalKind.ReachPercent when g.Target >= 100 => g.StartLevel is { } l ? $"Finish level {l}" : "Finish this level",
            GoalKind.ReachPercent => $"Reach {g.Target.ToString("0.##", CultureInfo.InvariantCulture)}% of " +
                                     (g.StartLevel is { } l ? $"level {l}" : "this level"),
            GoalKind.ReachLevel => $"Reach level {g.Target:0}",
            _ => $"Worth {Format.Compact(g.Target)} mesos",
        };
        return g.OnlyThisSession ? title + " (this session)" : title;
    }

    /// <summary>
    /// A goal's short name, as the label of its row in a panel: "5M EXP", "Finish Lv 27", "40% of Lv 27", "Level 30",
    /// "1M mesos". Several goals each say which they are.
    /// </summary>
    public static string Label(Goal g) => g.Kind switch
    {
        GoalKind.GainExp => $"{Format.Compact(g.Target)} EXP",
        GoalKind.ReachPercent when g.Target >= 100 => g.StartLevel is { } l ? $"Finish Lv {l}" : "Finish level",
        GoalKind.ReachPercent => Format.Decimal(g.Target, "0.##") + "%" + (g.StartLevel is { } l ? $" of Lv {l}" : ""),
        GoalKind.ReachLevel => $"Level {g.Target:0}",
        _ => $"{Format.Compact(g.Target)} mesos",
    };

    /// <summary>For panels and compact lines: "64.2% · 2h10".</summary>
    public static string Short(GoalProgress p) =>
        p.Goal.Done is not null ? "done" : Format.Fraction(p.Fraction) + (p.Eta is { } eta ? " · " + Format.ShortDuration(eta) : "");

    /// <summary>Where it stands, in its own unit: "1.2M / 5M EXP", "45.20% / 100%", "level 31 (40.00%) / 33".</summary>
    public static string Amount(GoalProgress p)
    {
        var g = p.Goal;
        return g.Kind switch
        {
            GoalKind.GainExp => $"{Format.Exp(p.Current, g.Approximate)} / {Format.Compact(p.Target)} EXP",
            GoalKind.ReachPercent => $"{p.Current.ToString("0.00", CultureInfo.InvariantCulture)}% / {p.Target.ToString("0.##", CultureInfo.InvariantCulture)}%",
            GoalKind.ReachLevel when p.Current <= 0 => $"level ? / {p.Target:0}",
            GoalKind.ReachLevel => $"level {Math.Floor(p.Current):0} ({((p.Current - Math.Floor(p.Current)) * 100).ToString("0.00", CultureInfo.InvariantCulture)}%) / {p.Target:0}",
            _ => $"{Format.Compact(p.Current)} / {Format.Compact(p.Target)} mesos",
        };
    }

    /// <summary>"64.2% · 2h 10m (~21:40)", or "Done 2 Dec 21:40".</summary>
    public static string Status(GoalProgress p, DateTimeOffset now) =>
        p.Goal.Done is { } done
            ? $"✓ Done {done.ToLocalTime():d MMM HH:mm}"
            : Format.Fraction(p.Fraction) + (p.Eta is { } eta ? " · " + Format.Ahead(eta, now) : "");
}
