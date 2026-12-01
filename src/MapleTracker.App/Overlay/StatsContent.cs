using System;
using System.Collections.Generic;
using System.Linq;
using MapleTracker.Core.MeowDb;
using MapleTracker.Core.Tracking;
using MapleTracker.Vision;

namespace MapleTracker.App.Overlay;

internal sealed record StatsSection(string Id, string Title, IReadOnlyList<(string Label, string Value)> Rows);

/// <summary>
/// What each stats section shows. Shared by the overlay panels and the stats window, so both always agree.
/// </summary>
internal static class StatsContent
{
    /// <summary>Section ids and titles, in display order. These are also the overlay panels.</summary>
    public static readonly (string Id, string Title)[] Sections =
    [
        ("exp", "EXP"),
        ("mesos", "Mesos"),
        ("drops", "Drops"),
        ("profit", "Profit"),
        ("timers", "Timers"),
        ("kills", "Kills"),
        ("map", "Map"),
    ];

    public static IReadOnlyList<StatsSection> Build(SessionSnapshot s, MeowDbStatus meowDb, EngineStatus? status,
        IReadOnlyList<StatTimerSnapshot> timers, int maxDrops)
    {
        var exp = s.Exp;
        var expRows = new List<(string, string)>
        {
            ("EXP/h", exp.PerHourRecent > 0 ? $"{Format.Compact(exp.PerHourRecent)} (5 min)" : "–"),
            ("Session", exp.PerHourSession > 0 ? $"{Format.Compact(exp.PerHourSession)}/h" : "–"),
            ("Level", exp.CurrentPercent is { } pct ? Format.Percent(pct) + (exp.ExpToLevel is { } t ? $" · {Format.Compact(t)} to go" : "") : "–"),
            ("Next level", Format.Duration(exp.TimeToLevel)),
            ("Gained", $"{Format.Compact(exp.GainedSession)}" + (exp.LevelUps > 0 ? $" · {exp.LevelUps} lvl" : "") +
                       (exp.Deaths > 0 ? $" · {exp.Deaths}✝" : "")),
            ("Played", Format.Clock(s.PlayTime)),
        };
        if (status is { State: not EngineState.Reading } st) expRows.Add(("", st.Detail));

        var m = s.Mesos;
        var mesoRows = new List<(string, string)>
        {
            ("Picked up", $"{Format.Compact(m.PickedUp)} ({Format.Compact(m.PickedUpPerHour)}/h)"),
            ("Inventory", m.Inventory is { } inv ? Format.Number(inv) : "open inventory to read"),
            ("Net", m.NetChange is { } net ? $"{(net >= 0 ? "+" : "")}{Format.Compact(net)}" +
                                            (m.NetPerHour is { } nph ? $" ({Format.Compact(nph)}/h)" : "") : "–"),
        };

        var dropRows = s.Drops.Take(maxDrops).Select(d => (d.Item, $"×{d.Count}" +
            (d.NpcValue is { } v ? $" · {Format.Compact(v)}" : "") +
            (d.BetterChannel is { } ch ? $" · sell {ch}" : ""))).ToList();
        if (s.Drops.Count > maxDrops) dropRows.Add(("", $"+{s.Drops.Count - maxDrops} more"));
        if (dropRows.Count == 0) dropRows.Add(("", "No drops yet"));

        var p = s.Profit;
        var profitRows = new List<(string, string)>
        {
            ("Profit", $"{Format.Compact(p.Profit)} ({Format.Compact(p.ProfitPerHour)}/h)"),
            ("Mesos", Format.Compact(p.MesosPickedUp)),
            ("Drops (NPC)", Format.Compact(p.DropsNpcValue)),
            ("Potions", p.PotionCost > 0 ? "−" + Format.Compact(p.PotionCost) : "–"),
        };
        if (p.DropsFreeMarketValue is { } fm) profitRows.Add(("Drops (FM)", Format.Compact(fm)));
        if (p.UnpricedItems > 0) profitRows.Add(("", $"{p.UnpricedItems} item(s) without a price (Settings)"));

        var mapRows = new List<(string, string)>
        {
            ("Map", s.MapName ?? "unknown (expand the minimap)"),
            ("Mobs", meowDb == MeowDbStatus.On ? "meowdb lookups: page format still to be confirmed" : MeowDbText(meowDb)),
        };

        return
        [
            new("exp", "EXP", expRows),
            new("mesos", "Mesos", mesoRows),
            new("drops", "Drops", dropRows),
            new("profit", "Profit", profitRows),
            new("timers", "Timers", TimerRows(timers)),
            new("kills", "Kills", KillRows(s.Kills, maxDrops)),
            new("map", "Map", mapRows),
        ];
    }

    /// <summary>
    /// Kills this session. Without mob data there is one line per map (no grouping); with it, one per mob.
    /// "≈" = named from a party share; "missed" = messages that faded unread, filled in from the status bar.
    /// </summary>
    private static List<(string, string)> KillRows(KillStats? k, int maxLines)
    {
        if (k is null || k.Total == 0) return [("", "No kills yet (counted from \"You received EXP\")")];
        var avg = k.Seen > 0 ? $" · {Format.Compact(k.Exp / Math.Max(1, k.Total))} EXP each" : "";
        var rows = new List<(string, string)>
        {
            ("Kills", Format.Number(k.Total) + (k.EstimatedMissed > 0 ? $" (~{k.EstimatedMissed} missed)" : "")),
            ("Kills/h", k.KillsPerHour > 0 ? Format.Compact(k.KillsPerHour) + avg : "–"),
        };
        if (k.Multiplier is { } x) rows.Add(("EXP event", $"×{x:0.##}"));
        foreach (var l in k.Lines.Take(maxLines))
        {
            var label = l.Mob is { } mob ? (l.Probable ? "≈ " : "") + mob
                : l.Estimated ? $"{ShortMap(l.Map)} (missed)"
                : k.MobDataAvailable ? $"Unknown mob ({ShortMap(l.Map)})"
                : ShortMap(l.Map);
            rows.Add((label, $"×{Format.Number(l.Kills)} · {Format.Compact(l.Exp)} EXP"));
        }
        if (k.Lines.Count > maxLines) rows.Add(("", $"+{k.Lines.Count - maxLines} more"));
        if (!k.MobDataAvailable) rows.Add(("", "Mob names need meowdb data"));
        return rows;
    }

    /// <summary>"Victoria Road: The Rain-Forest East of Henesys" → "The Rain-Forest East of Henesys".</summary>
    private static string ShortMap(string map) => map.LastIndexOf(": ", System.StringComparison.Ordinal) is var i and >= 0 ? map[(i + 2)..] : map;

    /// <summary>Only timers that have been used, so an unused timer doesn't take space over the game.</summary>
    private static List<(string, string)> TimerRows(IReadOnlyList<StatTimerSnapshot> timers)
    {
        var rows = new List<(string, string)>();
        foreach (var t in timers.Where(t => t.Running || t.Elapsed > System.TimeSpan.Zero))
        {
            rows.Add(($"{(t.Running ? "▶" : "❚❚")} {t.Name}", Format.Clock(t.Elapsed)));
            rows.AddRange(TimerDetailRows(t));
        }
        if (rows.Count == 0) rows.Add(("", "Start a timer from the tray menu or the stats window"));
        return rows;
    }

    public static IEnumerable<(string, string)> TimerDetailRows(StatTimerSnapshot t)
    {
        yield return ("   EXP", $"{Format.Compact(t.Exp)}" + (t.ExpPerHour > 0 ? $" ({Format.Compact(t.ExpPerHour)}/h)" : ""));
        yield return ("   Kills", $"{Format.Number(t.Kills)}" + (t.KillsPerHour > 0 ? $" ({Format.Compact(t.KillsPerHour)}/h)" : ""));
        yield return ("   Mesos", $"{Format.Compact(t.Mesos)}" + (t.MesosPerHour > 0 ? $" ({Format.Compact(t.MesosPerHour)}/h)" : ""));
        yield return ("   Profit", $"{Format.Compact(t.Profit)}" + (t.ProfitPerHour != 0 ? $" ({Format.Compact(t.ProfitPerHour)}/h)" : "") +
                                   (t.Items > 0 ? $" · {t.Items} items" : ""));
    }

    private static string MeowDbText(MeowDbStatus s) => s switch
    {
        MeowDbStatus.NotApproved => "needs NiaDB approval (Settings)",
        MeowDbStatus.MissingContactDetails => "meowdb: contact details missing",
        MeowDbStatus.Blocked => "meowdb paused (429/403)",
        _ => "meowdb lookups are off",
    };
}
