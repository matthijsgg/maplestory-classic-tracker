using System;
using System.Collections.Generic;
using System.Linq;
using MapleTracker.Core.MeowDb;
using MapleTracker.Core.Tracking;
using MapleTracker.Vision;

namespace MapleTracker.App.Overlay;

internal sealed record StatsSection(string Id, string Title, IReadOnlyList<StatRow> Rows);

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
        IReadOnlyList<StatTimerSnapshot> timers, int maxLines)
    {
        var exp = s.Exp;
        var expRows = new List<StatRow>
        {
            StatRow.Hero(exp.PerHourRecent > 0 ? Format.Compact(exp.PerHourRecent) : "–", "EXP/h · last 5 min"),
            StatRow.Stat("Session", exp.PerHourSession > 0 ? $"{Format.Compact(exp.PerHourSession)}/h" : "–"),
            StatRow.Stat("Level", exp.CurrentPercent is { } pct ? Format.Percent(pct) + (exp.ExpToLevel is { } t ? $" · {Format.Compact(t)} to go" : "") : "–"),
            StatRow.Stat("Next level", Format.Duration(exp.TimeToLevel)),
            StatRow.Stat("Gained", Format.Compact(exp.GainedSession) + (exp.LevelUps > 0 ? $" · {exp.LevelUps} lvl" : "") +
                                   (exp.Deaths > 0 ? $" · {exp.Deaths}✝" : "")),
            StatRow.Stat("Played", Format.Clock(s.PlayTime)),
        };
        // Auto-pause: play time, rates and running timers wait for the next kill, pickup or map change.
        if (s.Idle is { IsIdle: true }) expRows.Insert(1, StatRow.Note("Idle, paused"));
        if (status is { State: not EngineState.Reading } st) expRows.Add(StatRow.Note(st.Detail));

        var m = s.Mesos;
        var mesoRows = new List<StatRow>
        {
            StatRow.Hero(Format.Compact(m.PickedUp), m.PickedUpPerHour > 0 ? $"picked up · {Format.Compact(m.PickedUpPerHour)}/h" : "picked up"),
            StatRow.Stat("Inventory", m.Inventory is { } inv ? Format.Number(inv) : "open inventory"),
            StatRow.Stat("Net", m.NetChange is { } net ? $"{(net >= 0 ? "+" : "")}{Format.Compact(net)}" +
                                                       (m.NetPerHour is { } nph ? $" ({Format.Compact(nph)}/h)" : "") : "–"),
        };

        var p = s.Profit;
        var profitRows = new List<StatRow>
        {
            StatRow.Hero(Format.Compact(p.Profit), p.ProfitPerHour != 0 ? $"profit · {Format.Compact(p.ProfitPerHour)}/h" : "profit"),
            StatRow.Stat("Mesos", Format.Compact(p.MesosPickedUp)),
            StatRow.Stat("Drops (NPC)", Format.Compact(p.DropsNpcValue)),
            StatRow.Stat("Potions", p.PotionCost > 0 ? "−" + Format.Compact(p.PotionCost) : "–"),
        };
        if (p.DropsFreeMarketValue is { } fm) profitRows.Add(StatRow.Stat("Drops (FM)", Format.Compact(fm)));
        if (p.UnpricedItems > 0) profitRows.Add(StatRow.Note($"{p.UnpricedItems} item(s) without a price: add them in Prices"));

        return
        [
            new("exp", "EXP", expRows),
            new("mesos", "Mesos", mesoRows),
            new("drops", "Drops", DropRows(s.Drops, maxLines)),
            new("profit", "Profit", profitRows),
            new("timers", "Timers", TimerRows(timers)),
            new("kills", "Kills", KillRows(s.Kills, maxLines)),
            new("map", "Map", MapRows(s.MapName, meowDb)),
        ];
    }

    private static List<StatRow> DropRows(IReadOnlyList<DropLine> drops, int maxLines)
    {
        if (drops.Count == 0) return [StatRow.Note("No drops yet")];
        var rows = new List<StatRow> { StatRow.Hero(Format.Number(drops.Sum(d => d.Count)), "items picked up") };
        rows.AddRange(drops.Take(maxLines).Select(d => StatRow.Item($"{Format.Number(d.Count)}×", d.Item,
            string.Join(" · ", new[] { d.NpcValue is { } v ? Format.Compact(v) : null, d.BetterChannel }.Where(x => x is not null)))));
        if (drops.Count > maxLines) rows.Add(StatRow.Note($"+{drops.Count - maxLines} more"));
        return rows;
    }

    /// <summary>
    /// Kills this session, over all maps: one line per EXP amount ("5× 10 EXP"), or per mob once mob data names
    /// them. "≈" = named from a party share; "missed" = messages that faded unread, filled in from the status bar.
    /// </summary>
    private static List<StatRow> KillRows(KillStats? k, int maxLines)
    {
        if (k is null || k.Total == 0) return [StatRow.Note("No kills yet")];
        var rows = new List<StatRow>
        {
            StatRow.Hero(Format.Number(k.Total), k.KillsPerHour > 0 ? $"kills · {Format.Compact(k.KillsPerHour)}/h" : "kills"),
            StatRow.Stat("EXP per kill", Format.Compact(k.Exp / (double)Math.Max(1, k.Total)) + " avg"),
        };
        if (k.Multiplier is { } x) rows.Add(StatRow.Stat("EXP event", $"×{x:0.##}"));
        foreach (var l in k.Lines.Take(maxLines))
        {
            var count = (l.Estimated ? "~" : "") + Format.Number(l.Kills) + "×";
            var each = l.ExpEach is { } e ? $"{Format.Number(e)} EXP" : null;
            rows.Add(l switch
            {
                { Estimated: true } => StatRow.Item(count, "missed", $"{Format.Compact(l.Exp)} EXP"),
                { Mob: { } mob } => StatRow.Item(count, (l.Probable ? "≈ " : "") + mob, each),
                _ when k.MobDataAvailable => StatRow.Item(count, "Unknown mob", each),
                _ => StatRow.Item(count, each ?? "–"),
            });
        }
        if (k.Lines.Count > maxLines) rows.Add(StatRow.Note($"+{k.Lines.Count - maxLines} more"));
        return rows;
    }

    private static List<StatRow> MapRows(string? map, MeowDbStatus meowDb)
    {
        var rows = new List<StatRow>();
        if (map is null)
        {
            rows.Add(StatRow.Note("Map unknown: expand the minimap"));
        }
        else
        {
            var split = map.LastIndexOf(": ", StringComparison.Ordinal);
            rows.Add(StatRow.Heading(split >= 0 ? map[(split + 2)..] : map, ""));
            if (split >= 0) rows.Add(StatRow.Note(map[..split]));
        }
        rows.Add(StatRow.Stat("Mobs", meowDb switch
        {
            MeowDbStatus.On => "lookup format still to be confirmed",
            MeowDbStatus.NotApproved => "need NiaDB approval",
            MeowDbStatus.MissingContactDetails => "meowdb email missing",
            MeowDbStatus.Blocked => "meowdb paused (429/403)",
            _ => "meowdb lookups off",
        }));
        return rows;
    }

    /// <summary>Only timers that have been used, so an unused timer doesn't take space over the game.</summary>
    private static List<StatRow> TimerRows(IReadOnlyList<StatTimerSnapshot> timers)
    {
        var rows = new List<StatRow>();
        foreach (var t in timers.Where(t => t.Running || t.Elapsed > TimeSpan.Zero))
        {
            rows.Add(StatRow.Heading($"{(t.Running ? "▶" : "❚❚")}  {t.Name}{(t.AutoPaused ? " · idle" : "")}", Format.Clock(t.Elapsed)));
            rows.AddRange(TimerDetailRows(t));
        }
        if (rows.Count == 0)
            rows.Add(StatRow.Note(timers.Count == 0
                ? "No timers. Add one in MapleTracker → Timers."
                : "Start a timer from the stats window or the tray menu"));
        return rows;
    }

    public static IEnumerable<StatRow> TimerDetailRows(StatTimerSnapshot t)
    {
        yield return StatRow.Sub("EXP", Format.Compact(t.Exp) + (t.ExpPerHour > 0 ? $" ({Format.Compact(t.ExpPerHour)}/h)" : ""));
        yield return StatRow.Sub("Kills", Format.Number(t.Kills) + (t.KillsPerHour > 0 ? $" ({Format.Compact(t.KillsPerHour)}/h)" : ""));
        yield return StatRow.Sub("Mesos", Format.Compact(t.Mesos) + (t.MesosPerHour > 0 ? $" ({Format.Compact(t.MesosPerHour)}/h)" : ""));
        yield return StatRow.Sub("Profit", Format.Compact(t.Profit) + (t.ProfitPerHour != 0 ? $" ({Format.Compact(t.ProfitPerHour)}/h)" : "") +
                                           (t.Items > 0 ? $" · {t.Items} items" : ""));
    }
}
