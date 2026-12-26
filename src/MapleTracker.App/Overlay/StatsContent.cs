using System;
using System.Collections.Generic;
using System.Linq;
using MapleTracker.Core.Diagnostics;
using MapleTracker.Core.Party;
using MapleTracker.Core.Tracking;
using MapleTracker.Vision;

namespace MapleTracker.App.Overlay;

/// <param name="Empty">Nothing to show: the overlay hides the panel (not while arranging) so it covers no game.</param>
internal sealed record StatsSection(string Id, string Title, IReadOnlyList<StatRow> Rows)
{
    public bool Empty { get; init; }
}

/// <summary>
/// What the sections show besides the session itself: time to level, trend lines and goals, and whether the
/// tracking is off now (<see cref="AccuracyWatch"/>) with how to start a recording (<paramref name="RecordHint"/>).
/// </summary>
/// <param name="Party">The party's figures; null without a party.</param>
/// <param name="PartyLine">Show them over the game (<see cref="Core.Settings.OverlaySettings.PartyLine"/>); the stats window always does.</param>
internal sealed record StatsExtras(
    LevelEta? Eta = null,
    IReadOnlyList<TrendPoint>? ExpTrend = null,
    IReadOnlyList<TrendPoint>? MesoTrend = null,
    IReadOnlyList<GoalProgress>? Goals = null,
    Func<string, System.Windows.Media.ImageSource?>? Icons = null,
    RateSet? Rates = null,
    RateWindow Window = RateWindow.Recent,
    AccuracyAlert? Accuracy = null,
    string? RecordHint = null,
    PartySummary? Party = null,
    bool PartyLine = true)
{
    public static readonly StatsExtras None = new();

    /// <summary>The rates over the chosen window (EXP/h, mesos/h, profit/h in the panels).</summary>
    public WindowRates Rate => (Rates ?? RateSet.None).For(Window);

    /// <summary>The party in one line for over the game; null when there is nothing to show.</summary>
    public string? PartyShort => PartyLine && Party is { } p ? PartyText.Hud(p) : null;
}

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

    /// <param name="maxLines">The most drop and kill lines to list.</param>
    /// <param name="trends">Draw the trend lines (full panels and the stats window; off in Settings → Display).</param>
    /// <param name="mapMobs">What the Map section says about the map's monsters (<see cref="MapMobs"/>).</param>
    /// <param name="window">For the stats window (every drop, scrolling) rather than the overlay (a grid that stops growing).</param>
    public static IReadOnlyList<StatsSection> Build(SessionSnapshot s, string mapMobs, EngineStatus? status,
        IReadOnlyList<StatTimerSnapshot> timers, int maxLines, StatsExtras? extras = null, bool trends = false, bool window = false)
    {
        extras ??= StatsExtras.None;
        var exp = s.Exp;
        var idle = s.Idle is { IsIdle: true };
        var w = extras.Window;
        var rate = extras.Rate;
        var rates = extras.Rates ?? RateSet.None;
        // Kept short over the game (every panel is one fixed width): the rate over the chosen window with its arrow,
        // time to level, what was gained, and the party's part of it. No level %: the game's own EXP bar shows it. The
        // stats window says more (the session's rate, all three windows, kills to level).
        var expRows = new List<StatRow>
        {
            StatRow.Hero(ExpRate(rate, exp),
                idle ? "/h · idle"
                : $"/h · {RateSet.Short(w)}" + (window && w != RateWindow.Session && exp.PerHourSession > 0 ? $" · session {Format.Exp(exp.PerHourSession, exp.Approximate)}" : ""),
                ExpInsight.Trend(exp, s.PlayTime, idle)),
        };
        if (window) expRows.Add(StatRow.Stat("EXP/h", (exp.Approximate ? "≈ " : "") + RatesText(rates, r => r.Exp)));
        if (exp.NeedsLevel) expRows.Add(StatRow.Note(NeedsLevelText(s)));
        if (trends && extras.ExpTrend is { Count: > 1 } expTrend) expRows.Add(StatRow.TrendLine(expTrend));
        expRows.Add(StatRow.Stat("Level in", NextLevel(extras.Eta, window)));
        expRows.Add(StatRow.Stat("Gained", Format.Exp(exp.GainedSession, exp.Approximate) + " · " + Format.Clock(s.PlayTime) +
                                           (exp.LevelUps > 0 ? $" · +{exp.LevelUps} lv" : "") +
                                           (exp.Deaths > 0 ? $" · {exp.Deaths} death{(exp.Deaths == 1 ? "" : "s")}" : "")));
        if (PartyExp(s.Kills, exp.GainedSession, window) is { } partyExp) expRows.Add(StatRow.Stat("Party", partyExp));
        if (s.Kills?.Multiplier is { } x) expRows.Add(StatRow.Stat("Event", "×" + Format.Decimal(x, "0.##")));
        foreach (var g in Goals(extras, expGoals: true)) expRows.Add(StatRow.Stat(GoalText.Label(g.Goal), GoalText.Short(g)));
        if (StatusNote(status) is { } note) expRows.Add(StatRow.Note(note));

        var m = s.Mesos;
        var mesoRows = new List<StatRow>
        {
            StatRow.Hero(Format.Compact(m.PickedUp), rate.Mesos is > 0 and var mesoRate
                ? (window ? "picked up · " : "") + $"{Format.Compact(mesoRate)}/h · {RateSet.Short(w)}"
                : window ? "picked up" : ""),
        };
        if (window) mesoRows.Add(StatRow.Stat("Mesos/h", RatesText(rates, r => r.Mesos)));
        if (trends && extras.MesoTrend is { Count: > 1 } mesoTrend) mesoRows.Add(StatRow.TrendLine(mesoTrend));
        mesoRows.AddRange(
        [
            StatRow.Stat("Inventory", m.Inventory is { } inv ? Format.Compact(inv) : window ? "open inventory" : "–"),
            StatRow.Stat("Net", m.NetChange is { } net ? $"{(net >= 0 ? "+" : "")}{Format.Compact(net)}" +
                                                       (m.NetPerHour is { } nph ? $" ({Format.Compact(nph)}/h)" : "") : "–"),
        ]);
        // Mesos whose message was missed, found when the inventory was opened (part of "picked up").
        if (window && m.FilledIn > 0) mesoRows.Add(StatRow.Stat("Missed lines", "+" + Format.Compact(m.FilledIn) + " from inventory"));

        var p = s.Profit;
        var profitRows = new List<StatRow>
        {
            StatRow.Hero(Format.Compact(p.Profit), rate.Profit is { } profitRate && profitRate != 0
                ? (window ? "profit · " : "") + $"{Format.Compact(profitRate)}/h · {RateSet.Short(w)}"
                : window ? "profit" : ""),
            StatRow.Stat("Mesos", Format.Compact(p.MesosPickedUp)),
            StatRow.Stat("Drops", Format.Compact(p.DropsValue) +
                                  (window && p.DropsFreeMarketValue is { } fmTotal ? $" (NPC {Format.Compact(p.DropsNpcValue)} · FM {Format.Compact(fmTotal)})" : "")),
            StatRow.Stat("Potions", PotionsText(s.Potions, p.PotionCost)),
        };
        // What each EXP point cost in potions: always 0 or less.
        if (window)
            profitRows.Add(StatRow.Stat("Cost/EXP", ExpInsight.CostPerExp(p.PotionCost, exp.GainedSession) is { } costPerExp ? Format.Cost(costPerExp) : "–"));
        if (window) profitRows.Insert(1, StatRow.Stat("Profit/h", RatesText(rates, r => r.Profit)));
        if (window)
            foreach (var potion in s.Potions ?? [])
                profitRows.Add(StatRow.Sub($"{potion.Item} ×{Format.Number(potion.Used)}",
                    (potion.Cost is { } cost ? (cost > 0 ? "−" + Format.Compact(cost) : "0") : "no price") +
                    (potion.Free > 0 ? $" ({Format.Number(potion.Free)} looted, free)" : "")));
        if (window)
        {
            if (p.AtNpcForLackOfFm > 0) profitRows.Add(StatRow.Note($"{p.AtNpcForLackOfFm} at NPC (no FM price)"));
            if (p.UnpricedItems > 0) profitRows.Add(StatRow.Note($"{p.UnpricedItems} item(s) without a price: add them in Prices"));
            if (p.UnpricedPotions > 0)
                profitRows.Add(StatRow.Note($"{p.UnpricedPotions} potion{(p.UnpricedPotions == 1 ? "" : "s")} unpriced: add a buy price in Prices"));
        }
        else if (p.UnpricedItems + p.UnpricedPotions > 0)
        {
            profitRows.Add(StatRow.Note($"{p.UnpricedItems + p.UnpricedPotions} unpriced"));
        }
        foreach (var g in Goals(extras, expGoals: false)) profitRows.Add(StatRow.Stat(GoalText.Label(g.Goal), GoalText.Short(g)));

        var sections = WithoutEmptyRows(
        [
            new("exp", "EXP", expRows),
            new("mesos", "Mesos", mesoRows),
            new("drops", "Drops", DropRows(s.Drops, window, extras.Icons)),
            new("profit", "Profit", profitRows),
            new("timers", "Timers", TimerRows(timers, window)) { Empty = !timers.Any(Used) },
            new("kills", "Kills", KillRows(s.Kills, maxLines, extras, window)),
            new("map", "Map", MapRows(s.MapName, mapMobs)),
        ], window);
        // Over the game, no diagnostics prompt: it is on the Overview tab and in the stats window.
        return window ? WithAccuracy(sections, extras) : sections;
    }

    /// <summary>
    /// EXP/h, "≈ 1.24M" when worked out from the bar's percentage; "1.25%" of a level while that has no level to go by;
    /// "–" when there is no rate.
    /// </summary>
    public static string ExpRate(WindowRates rate, ExpStats exp) =>
        exp.NeedsLevel ? exp.PercentPerHour is > 0 and var percent ? Format.Decimal(percent, "0.0#") + "%" : "–"
        : rate.Exp is > 0 and var r ? Format.Exp(r, exp.Approximate)
        : exp.PercentPerHour is > 0 and var p ? Format.Decimal(p, "0.0#") + "%" : "–";

    /// <summary>What to do while the bar shows only a percentage and the level isn't sure.</summary>
    public static string NeedsLevelText(SessionSnapshot s) => (s.Level is null ? "Set" : "Check") + " your level in Settings for EXP";

    /// <summary>The Overview tab's line while the tracking is off: what is off, and how to record it.</summary>
    public static string? AccuracyText(AccuracyAlert? alert, string? recordHint) =>
        alert is null ? null
        : "Tracking looks off: " + string.Join(" · ", alert.Issues.Select(i => i.Text)) +
          ". Recording the pickup log helps fix it" + (recordHint is { } hint ? $" ({hint})." : ".");

    /// <summary>
    /// Over the game, a row with nothing to say yet ("Net –", "Potions –") is left out, so it covers no game; the stats
    /// window keeps them, with what to do to fill them in.
    /// </summary>
    private static IReadOnlyList<StatsSection> WithoutEmptyRows(IReadOnlyList<StatsSection> sections, bool window) =>
        window
            ? sections
            : sections.Select(s => s with { Rows = s.Rows.Where(r => r is not { Kind: RowKind.Stat or RowKind.Sub, Value: "–" }).ToList() }).ToList();

    /// <summary>
    /// While the tracking is off (<see cref="AccuracyWatch"/>), one quiet amber line at the end of each section it
    /// affects: what is off, and how to record it.
    /// </summary>
    private static IReadOnlyList<StatsSection> WithAccuracy(IReadOnlyList<StatsSection> sections, StatsExtras extras)
    {
        if (extras.Accuracy is not { } alert) return sections;
        return sections.Select(section =>
        {
            var issues = alert.Issues.Where(i => i.Section == section.Id).Select(i => i.Text).ToList();
            if (issues.Count == 0) return section;
            var text = "⚠ " + string.Join(" · ", issues) + (extras.RecordHint is { } hint ? " · " + hint : "");
            return section with { Rows = [.. section.Rows, StatRow.Warn(text)] };
        }).ToList();
    }

    /// <summary>"5 min 1.2M · 1 h 1.1M · session 1.0M": one rate over all three windows, for the stats window.</summary>
    internal static string RatesText(RateSet rates, Func<WindowRates, double?> pick) =>
        string.Join(" · ", new[] { RateWindow.Recent, RateWindow.Hour, RateWindow.Session }
            .Select(w => $"{RateSet.Short(w)} {(pick(rates.For(w)) is { } v ? Format.Compact(v) : "–")}"));

    /// <summary>" (1 h)" after a compact rate when it isn't over the last 5 minutes, so a compact panel says which it is.</summary>
    private static string WindowTag(RateWindow w) => w == RateWindow.Recent ? "" : $" ({RateSet.Short(w)})";

    /// <summary>"42m · 21:40": time to level and the clock time then; the stats window adds the kills it takes ("· ≈ 310 kills").</summary>
    private static string NextLevel(LevelEta? eta, bool window)
    {
        var time = eta is { Time: { } t, At: { } at } ? $"{Format.ShortDuration(t)} · {at.ToLocalTime():HH:mm}" : "–";
        return window && eta?.KillsToLevel is { } kills ? $"{time} · ≈ {Format.Number(kills)} kills" : time;
    }

    /// <summary>
    /// The EXP panel's "Party" line: what the party bonus gave ("+12K · 8%"), or whether EXP is shared when no bonus
    /// was seen yet; null solo. The stats window adds the party's state ("+12K · 8% · sharing EXP").
    /// </summary>
    private static string? PartyExp(KillStats? k, long gained, bool window)
    {
        if (k is null) return null;
        var state = PartyState(k.Party);
        if (k.PartyBonusExp <= 0) return state;
        var bonus = "+" + Format.Compact(k.PartyBonusExp) + (gained > 0 ? $" · {Format.Decimal(k.PartyBonusExp * 100.0 / gained)}%" : "");
        return window && state is not null ? $"{bonus} · {state}" : bonus;
    }

    /// <summary>"12 · −340": potions and food used, and what the bought ones cost; "–" for none.</summary>
    private static string PotionsText(IReadOnlyList<PotionLine>? potions, long cost)
    {
        var used = potions?.Sum(x => x.Used) ?? 0;
        if (used == 0) return cost > 0 ? "−" + Format.Compact(cost) : "–";
        return Format.Number(used) + (cost > 0 ? " · −" + Format.Compact(cost) : "");
    }

    /// <summary>Open goals for the EXP panel (EXP and level goals) or the profit panel (meso goals).</summary>
    private static IEnumerable<GoalProgress> Goals(StatsExtras extras, bool expGoals) =>
        (extras.Goals ?? []).Where(g => g.Goal.Done is null && (g.Goal.Kind != GoalKind.MesoWorth) == expGoals);

    /// <summary>
    /// Compact mode: each section as one short line with its main number ("1.24M/h · Lv 42m"), by section id. Kept
    /// next to <see cref="Build"/> so compact and full panels agree.
    /// </summary>
    public static IReadOnlyDictionary<string, string> CompactLines(SessionSnapshot s, IReadOnlyList<StatTimerSnapshot> timers,
        StatsExtras? extras = null)
    {
        extras ??= StatsExtras.None;
        var idle = s.Idle is { IsIdle: true };
        var arrow = StatRowsView.Arrow(ExpInsight.Trend(s.Exp, s.PlayTime, idle)) is { } a ? " " + a.Glyph : "";
        var rate = extras.Rate;
        var tag = WindowTag(extras.Window);
        var exp = (ExpRate(rate, s.Exp) is var expRate && expRate != "–" ? expRate + "/h" + tag + arrow : "–/h") +
                  (idle ? " · idle, paused" : " · Lv " + Format.ShortDuration(extras.Eta?.Time));
        var expGoal = Goals(extras, expGoals: true).FirstOrDefault();
        if (expGoal is not null) exp += " · goal " + Format.Fraction(expGoal.Fraction);
        var profitRate = rate.Profit ?? 0;
        var profit = (profitRate >= 0 ? "+" : "") + Format.Compact(profitRate) + "/h" + tag;
        var mesoGoal = Goals(extras, expGoals: false).FirstOrDefault();
        if (mesoGoal is not null) profit += " · goal " + Format.Fraction(mesoGoal.Fraction);
        // Your own kills; a party member's kill (a yellow EXP line) gives you EXP but isn't yours.
        var kills = s.Kills is { Total: > 0 } k
            ? Format.Number(k.Own) + (k.Own == 1 ? " kill" : " kills") + (k.KillsPerHour > 0 ? $" · {Format.Compact(k.KillsPerHour)}/h" : "") +
              (k.PartyKills > 0 ? $" · party {Format.Number(k.PartyKills)}" : "")
            : "0 kills";
        var named = s.Drops.Where(d => d.Known).ToList();
        var drops = named.Count == 0
            ? "no drops"
            : $"{Format.Number(named.Sum(d => d.Count))} items · {named[0].Item}";
        var timerText = timers.Count == 0
            ? "no timers"
            : string.Join(" · ", timers.Select((t, i) => t.Running || t.Elapsed > TimeSpan.Zero
                ? $"T{i + 1} {Format.Clock(t.Elapsed)}{(t.Running ? " ▶" : t.AutoPaused ? " idle" : "")}"
                : $"T{i + 1} –"));
        var map = s.MapName is { } name ? Format.ShortMap(name) : "map unknown";
        return new Dictionary<string, string>
        {
            ["exp"] = exp,
            ["mesos"] = Format.Compact(rate.Mesos ?? 0) + "/h" + tag,
            ["drops"] = drops,
            ["profit"] = profit,
            ["timers"] = timerText,
            ["kills"] = kills,
            ["map"] = map,
        };
    }

    /// <summary>What the panels say about reading: what to do about it when that is known, else why nothing is read; null while all is well.</summary>
    private static string? StatusNote(EngineStatus? status) => status?.Advice ?? (status is { State: not EngineState.Reading } ? status.Detail : null);

    /// <summary>
    /// What the HUD shows (<see cref="HudView"/>): EXP/h with time to the next level, profit/h with the session's profit,
    /// mesos picked up with mesos/h, and the drops by value from <paramref name="drops"/>. Kept next to <see cref="Build"/> so they agree.
    /// </summary>
    public static HudModel Hud(SessionSnapshot s, EngineStatus? status, StatsExtras extras, HudDrops drops)
    {
        var idle = s.Idle is { IsIdle: true };
        var rate = extras.Rate;
        var w = extras.Window;
        string expSub;
        if (idle) expSub = "Idle, paused";
        else if (s.PlayTime < ExpTracker.MinRateTime) expSub = "Rates start after a minute of play";
        else if (s.Exp.NeedsLevel) expSub = NeedsLevelText(s);
        else if (extras.Eta is { Time: { } t })
            expSub = (s.Level is { } lv ? $"Level {lv + 1} in " : "Next level in ") + Format.Spoken(t);
        else expSub = "";
        var profit = rate.Profit is { } p && s.PlayTime >= ExpTracker.MinRateTime
            ? (p < 0 ? "−" : "") + Format.Compact(Math.Abs(p))
            : "–";
        var soFar = s.Profit.Profit;
        var mesoRate = rate.Mesos is > 0 and var mr && s.PlayTime >= ExpTracker.MinRateTime ? Format.Compact(mr) + "/h" : "";
        var items = drops.Rows.Select(r => new HudItem(r.Item, r.Count, r.Added, extras.Icons?.Invoke(r.Item), DropDetail(r.Line))).ToList();
        return new HudModel(
            ExpLabel: w == RateWindow.Recent ? "EXP / HOUR" : $"EXP / HOUR · {RateSet.Label(w).ToUpperInvariant()}",
            ExpRate: ExpRate(rate, s.Exp).Replace(" ", ""), // large: no room for the space after "≈"
            Arrow: ExpInsight.Trend(s.Exp, s.PlayTime, idle),
            ExpSub: expSub,
            ProfitRate: profit,
            ProfitSoFar: soFar == 0 ? "" : (soFar < 0 ? "−" : "") + Format.Compact(Math.Abs(soFar)) + " so far",
            Mesos: Format.Compact(s.Mesos.PickedUp),
            MesoRate: mesoRate,
            Clock: Format.Clock(s.PlayTime),
            Reading: status is null or { State: EngineState.Reading } && !idle,
            Idle: idle,
            Status: StatusNote(status),
            Party: extras.PartyShort,
            Drops: drops,
            Items: items,
            HiddenHover: HiddenHover(drops.Hidden),
            UnidentifiedHover: new DropHoverInfo("Unidentified", UnidentifiedDetail(drops.Readings)));
    }

    public const string NotCountedTip = "Not counted: Remove consumables from profit is on.";

    /// <summary>
    /// The total, then a grid of item icons, the most valuable stack first (count × price, <see cref="DropLine.Value"/>);
    /// unpriced items go last, the most picked up first (<see cref="DropGrid"/>).
    /// </summary>
    /// <para>
    /// Only drops with a real item name get a cell. Those whose name wasn't read for certain are one line under the grid,
    /// their readings on hover: counted, but not guessed at (the tracker keeps trying to name them).
    /// </para>
    private static List<StatRow> DropRows(IReadOnlyList<DropLine> all, bool window, Func<string, System.Windows.Media.ImageSource?>? icons)
    {
        var drops = all.Where(d => d.Known).ToList();
        var unknown = all.Where(d => !d.Known).OrderByDescending(d => d.Count).ToList();
        if (drops.Count == 0 && unknown.Count == 0) return [StatRow.Note("No drops yet")];
        var rows = new List<StatRow> { StatRow.Hero(Format.Number(drops.Sum(d => d.Count)), window ? "items picked up" : "items") };
        if (drops.Count > 0)
        {
            var cells = drops.OrderByDescending(d => d.Value ?? -1).ThenByDescending(d => d.Count).ThenBy(d => d.Item, StringComparer.OrdinalIgnoreCase)
                .Select(d => new DropCell(d.Item, d.Count, icons?.Invoke(d.Item), d.Counted, DropDetail(d))).ToList();
            rows.Add(StatRow.Grid(cells, window));
        }
        if (unknown.Count > 0)
        {
            var n = unknown.Sum(d => d.Count);
            rows.Add(StatRow.Note($"+ {Format.Number(n)} unidentified") with
            {
                Detail = string.Join("\n", UnidentifiedDetail(unknown)),
            });
        }
        return rows;
    }

    /// <summary>The most lines a hover box lists; the rest is one "+N more" line.</summary>
    private const int MaxHoverLines = 12;

    /// <summary>What hovering the unidentified drops shows: why they have no name, and what they were read as.</summary>
    private static IReadOnlyList<string> UnidentifiedDetail(IReadOnlyList<DropLine> readings) =>
        ["Picked up, but the name couldn't be read for certain. Read as:", .. Listed(readings, d => $"{d.Count}× {d.Item}")];

    /// <summary>What hovering the HUD's "+N more" shows: the items it stands for, "Snail Shell · 5 picked up · worth 25".</summary>
    private static DropHoverInfo HiddenHover(IReadOnlyList<DropLine> hidden) =>
        new($"{hidden.Count} more item{(hidden.Count == 1 ? "" : "s")}", Listed(hidden, d => $"{d.Item} · {DropDetail(d)[0]}"));

    private static List<string> Listed(IReadOnlyList<DropLine> lines, Func<DropLine, string> text)
    {
        var list = lines.Take(MaxHoverLines).Select(text).ToList();
        if (lines.Count > MaxHoverLines) list.Add($"+{lines.Count - MaxHoverLines} more");
        return list;
    }

    /// <summary>
    /// What hovering an item shows, under its name: how many and what they're worth together, the price of one at the
    /// NPC and on the Free Market, and why it doesn't count when it doesn't. "5 picked up · worth 1.2K",
    /// "Each: NPC 240 · FM 300 (3 days old)".
    /// </summary>
    internal static IReadOnlyList<string> DropDetail(DropLine d)
    {
        var lines = new List<string> { $"{Format.Number(d.Count)} picked up · " + (d.Value is { } v ? "worth " + Format.Compact(v) : "no price") };
        string? Each(long? total) => total is { } t && d.Count > 0 ? Format.Compact(t / (double)d.Count) : null;
        var (npc, fm) = (Each(d.NpcValue), Each(d.FreeMarketValue));
        if (npc is not null || fm is not null)
            lines.Add($"Each: NPC {npc ?? "–"} · FM {fm ?? "–"}" + (d.FreeMarketNote is { } note ? $" ({note})" : ""));
        if (d.AtNpcForLackOfFm) lines.Add("Valued at the NPC price: no FM price");
        if (!d.Counted) lines.Add(NotCountedTip);
        return lines;
    }

    /// <summary>
    /// Kills this session, over all maps: how many in all, the party's, and how many of each monster
    /// (<see cref="KillStats.ByMonster"/>: "120  Wild Boar", "≈" when partly named from party shares), with whatever
    /// can't be told apart as one "other" line. EXP is in the EXP panel, party EXP included. After a party, what it gave: one
    /// line over the game, all of it in the stats window (<see cref="PartyText"/>).
    /// </summary>
    private static List<StatRow> KillRows(KillStats? k, int maxLines, StatsExtras extras, bool window)
    {
        if (k is null || k.Total == 0) return [StatRow.Note("No kills yet")];
        var rows = new List<StatRow>
        {
            // Your own kills (white EXP lines); the party's (yellow EXP lines) smaller, underneath.
            StatRow.Hero(Format.Number(k.Own), k.KillsPerHour > 0 ? $"{Format.Compact(k.KillsPerHour)}/h" : ""),
        };
        if (k.PartyKills > 0)
            rows.Add(StatRow.Stat("Party", Format.Number(k.PartyKills) +
                (k.PartyKillsPerHour > 0 ? $" · {Format.Compact(k.PartyKillsPerHour)}/h" : "")));
        foreach (var m in k.ByMonster(maxLines))
            rows.Add(StatRow.Item(Format.Number(m.Kills), m switch
            {
                { Mob: { } mob } => (m.Probable ? "≈ " : "") + mob,
                { ExpEach: { } e } => $"{Format.Number(e)} EXP each",
                _ => "other",
            }));
        if (window && extras.Party is { } party)
            rows.AddRange(PartyText.Block(party, v => Format.Compact(v)).Select(l => l.Kind switch
            {
                PartyLineKind.Heading => StatRow.Heading(l.Label, l.Value),
                PartyLineKind.Part => StatRow.Sub(l.Label, l.Value),
                PartyLineKind.Stat => StatRow.Stat(l.Label, l.Value),
                _ => StatRow.Note(l.Value),
            }));
        else if (!window && extras.PartyShort is { } line)
            rows.Add(StatRow.Stat("Party EXP", line));
        return rows;
    }

    /// <summary>
    /// The "solo / party" indicator: from the party panel when it can be read, else from the last kills. Nothing when
    /// there is no party and nothing was shared, so solo players see no change.
    /// </summary>
    internal static string? PartyState(PartyStatus? p)
    {
        if (p is null) return null;
        var sharing = p.Regime == KillRegime.Shared;
        return p switch
        {
            { Members: > 1, LitOthers: 0 } => "solo · partner" + (p.Members > 2 ? "s" : "") + " away",
            { LitOthers: > 0 } when sharing => "sharing EXP",
            { LitOthers: > 0 } when p.Regime == KillRegime.Solo => "solo · partner here, not sharing",
            { LitOthers: > 0 } => "partner here",
            _ when sharing => "sharing EXP",
            _ => null,
        };
    }

    /// <summary>
    /// The Map section's "Mobs" line: the monsters that spawn on the map (from the game data), or why they aren't
    /// known.
    /// </summary>
    public static string MapMobs(IReadOnlyList<MobInfo>? mobs, bool gameDataLoaded, bool mapKnown) => mobs switch
    {
        { Count: > 0 } => string.Join(", ", mobs.Select(m => m.Name)),
        { Count: 0 } => "none",
        _ when !gameDataLoaded => "no game data yet",
        _ when !mapKnown => "–",
        _ => "not found in the game data",
    };

    private static List<StatRow> MapRows(string? map, string mapMobs)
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
        rows.Add(StatRow.Stat("Mobs", mapMobs));
        return rows;
    }

    private static bool Used(StatTimerSnapshot t) => t.Running || t.Elapsed > TimeSpan.Zero;

    /// <summary>Only timers that have been used, so an unused timer doesn't take space over the game.</summary>
    private static List<StatRow> TimerRows(IReadOnlyList<StatTimerSnapshot> timers, bool window)
    {
        var rows = new List<StatRow>();
        foreach (var t in timers.Where(Used))
        {
            rows.Add(StatRow.Heading($"{(t.Running ? "▶" : "❚❚")}  {t.Name}{(t.AutoPaused ? " · idle" : "")}", Format.Clock(t.Elapsed)));
            // Over the game: EXP and profit; the stats window also kills and mesos.
            rows.AddRange(TimerDetailRows(t).Where(r => window || r.Label is "EXP" or "Profit"));
        }
        if (rows.Count == 0)
            rows.Add(StatRow.Note(timers.Count == 0
                ? "No timers. Add one in MapleTracker → Timers."
                : "Start a timer from the stats window or the tray menu"));
        return rows;
    }

    public static IEnumerable<StatRow> TimerDetailRows(StatTimerSnapshot t)
    {
        yield return StatRow.Sub("EXP", Format.Exp(t.Exp, t.ExpApproximate) + (t.ExpPerHour > 0 ? $" ({Format.Compact(t.ExpPerHour)}/h)" : ""));
        yield return StatRow.Sub("Kills", Format.Number(t.Kills) + (t.KillsPerHour > 0 ? $" ({Format.Compact(t.KillsPerHour)}/h)" : ""));
        yield return StatRow.Sub("Mesos", Format.Compact(t.Mesos) + (t.MesosPerHour > 0 ? $" ({Format.Compact(t.MesosPerHour)}/h)" : ""));
        yield return StatRow.Sub("Profit", Format.Compact(t.Profit) + (t.ProfitPerHour != 0 ? $" ({Format.Compact(t.ProfitPerHour)}/h)" : "") +
                                           (t.Items > 0 ? $" · {t.Items} items" : ""));
    }
}
