using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MapleTracker.App.Overlay;
using MapleTracker.Core.Hotkeys;
using MapleTracker.Core.Parsing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Sharing;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App;

/// <summary>
/// The Overview tab: the session's headline numbers with trend lines and time to next level, then a bar with what the
/// tray menu does, then this session's maps, goals and the timers. Updates every second while open.
/// </summary>
internal sealed partial class SettingsWindow
{
    private readonly Border _ovNotReading = new()
    {
        Background = Palette.AccentSoft,
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 8, 12, 8),
        Margin = new Thickness(0, 0, 0, 12),
        Visibility = Visibility.Collapsed,
        Child = new TextBlock { Foreground = Palette.Warn, TextWrapping = TextWrapping.Wrap },
    };
    private readonly Border _ovAccuracy = new()
    {
        Background = Palette.AccentSoft,
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 8, 12, 8),
        Margin = new Thickness(0, 0, 0, 12),
        Visibility = Visibility.Collapsed,
        Child = new TextBlock { Foreground = Palette.Warn, TextWrapping = TextWrapping.Wrap },
    };
    private readonly Button _ovArrange = new() { Margin = new Thickness(0, 0, 8, 8) };
    private readonly Segmented<StatsDisplay> _ovDisplay = new(
        (StatsDisplay.Panels, "Panels"), (StatsDisplay.Window, "Stats window"), (StatsDisplay.Both, "Both"));
    private readonly Segmented<bool> _ovStyle = new((true, "HUD"), (false, "Panels"));
    private readonly CheckBox _ovCompact = new() { Content = "Compact panels", Margin = new Thickness(0, 0, 18, 8), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _ovAutoPause = new() { Content = "Auto-pause", Margin = new Thickness(0, 0, 18, 8), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _ovShare = new() { Content = "Share picture…", Margin = new Thickness(0, 0, 8, 8), ToolTip = ShareTip };
    private readonly Border _ovIdle = new()
    {
        Background = Palette.AccentSoft,
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(10, 3, 10, 3),
        Margin = new Thickness(0, 0, 8, 8),
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
        Child = new TextBlock { Text = "Idle, paused", Foreground = Palette.Warn, FontWeight = FontWeights.SemiBold },
        ToolTip = "Nothing happened in the game for a while: play time, the rates and running timers wait for the next kill, pickup or map change.",
    };
    // The dashboard: three big tiles (rates and the level), then a row of small ones.
    private readonly Tile _expTile = new("EXP/h", Palette.SectionAccent("exp"));
    private readonly Tile _levelTile = new("Level", Palette.SectionAccent("exp"), trend: false, bar: true,
        tip: "Time to the next level, at the rate chosen in Settings → Display.");
    private readonly Tile _profitTile = new("Profit/h", Palette.SectionAccent("profit"));
    private readonly Tile _mesoTile = new("Mesos/h", Palette.SectionAccent("mesos"), trend: false, small: true,
        tip: "Mesos picked up per hour played, and in total this session. Net: the change in the inventory's meso count.");
    private readonly Tile _shareTile = new("Level/h", Palette.SectionAccent("exp"), trend: false, small: true,
        tip: "How much of your level the last 5 minutes' EXP/h is, per hour: comparable between levels, unlike raw EXP/h.");
    private readonly Tile _perExpTile = new("Cost/EXP", Palette.SectionAccent("profit"), trend: false, small: true,
        tip: "Mesos spent on potions per EXP point gained this session: always 0 or less. −0.12 is 12 mesos per 100 EXP.");
    private readonly Tile _activeTile = new("Active", Palette.SectionAccent("timers"), trend: false, small: true,
        tip: "Play time as a share of play time plus idle time (auto-pause). Needs auto-pause on for the whole session.");
    private readonly Tile _deathTile = new("Deaths", Palette.SectionAccent("kills"), trend: false, small: true,
        tip: "Deaths this session, and the EXP they cost as play time at your session's EXP/h.");
    private readonly Grid _ovMaps = new();
    private readonly Border _ovMapsCard = new();
    private readonly StackPanel _ovGoals = new();
    private readonly Border _ovGoalsCard = new();
    private readonly StackPanel _ovTimers = new();
    private readonly List<StatsWindow.TimerCard> _ovTimerCards = new();
    private readonly TextBlock _ovNoTimers = new() { Foreground = Palette.TextMuted, TextWrapping = TextWrapping.Wrap };
    private string _ovGoalKey = "";

    private UIElement OverviewPage()
    {
        var a = _host.Actions;
        _ovArrange.Click += (_, _) => a.ToggleEdit();
        _ovDisplay.Changed += mode => a.SetDisplay(mode);
        _ovDisplay.Margin = new Thickness(0, 0, 18, 8);
        _ovDisplay.ToolTip = "Where to show the stats: panels over the game, a stats window (e.g. on a second screen), or both.";
        _ovStyle.Changed += hud => { if (!_syncing) a.SetHud(hud); };
        _ovStyle.Margin = new Thickness(0, 0, 18, 8);
        _ovStyle.ToolTip = "Over the game: one HUD card (EXP/h, profit, drops) or a panel per section.";
        _ovCompact.Checked += (_, _) => { if (!_syncing) a.SetCompact(true); };
        _ovCompact.Unchecked += (_, _) => { if (!_syncing) a.SetCompact(false); };
        _ovAutoPause.Checked += (_, _) => { if (!_syncing) a.SetAutoPause(true); };
        _ovAutoPause.Unchecked += (_, _) => { if (!_syncing) a.SetAutoPause(false); };
        _ovAutoPause.ToolTip = "Stop counting play time (and the timers) when nothing happens in the game for a few minutes.";
        var stats = new Button { Content = "Open stats window", Margin = new Thickness(0, 0, 8, 8) };
        stats.Click += (_, _) => a.OpenStatsWindow();
        var reset = new Button { Content = "Reset session", Margin = new Thickness(0, 0, 8, 8) };
        reset.Click += (_, _) =>
        {
            var key = a.HotkeyText(HotkeyActions.ResetSession) is { } k ? $"\n\n(Hotkey: {k}, without this question.)" : "";
            if (MessageBox.Show(this, "Save this session to sessions.jsonl and start a new one? The timers are not affected." + key,
                    "Reset session", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                a.ResetSession();
        };

        _ovShare.Click += (_, _) =>
        {
            if (_live is { } live) SharePicture(PictureSession.Now(live.SessionStarted, live.Snapshot, live.Party, live.Character));
        };

        var bar = new WrapPanel();
        foreach (var e in new UIElement[] { _ovDisplay, _ovStyle, _ovCompact, _ovArrange, _ovAutoPause, stats, _ovShare, reset })
            bar.Children.Add(e);
        // Below the numbers, quieter than a card: the controls are set once, the numbers looked at all the time.
        var actions = new Border
        {
            BorderBrush = Palette.Line,
            BorderThickness = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(0, 10, 0, 2),
            Margin = new Thickness(0, 6, 0, 16),
            Child = bar,
        };

        var tiles = new UniformGrid { Columns = 3, Margin = new Thickness(-6, 0, -6, 0) };
        foreach (var t in new[] { _expTile, _levelTile, _profitTile }) tiles.Children.Add(t.Root);
        var small = new UniformGrid { Columns = 5, Margin = new Thickness(-6, 0, -6, 2) };
        foreach (var t in new[] { _mesoTile, _shareTile, _perExpTile, _activeTile, _deathTile }) small.Children.Add(t.Root);

        var mapsLink = new Button { Content = "All maps…", Style = Theme.Style("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left };
        mapsLink.Click += (_, _) => SelectTab("Maps");
        _ovMapsCard.Child = CardContent("This session's maps", null, _ovMaps, mapsLink);
        StyleCard(_ovMapsCard);

        var manage = new Button { Content = "Goals…", Style = Theme.Style("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left };
        manage.Click += (_, _) => SelectTab("Goals");
        _ovGoalsCard.Child = CardContent("Goals", null, _ovGoals, manage);
        StyleCard(_ovGoalsCard);

        var timersLink = new Button { Content = "Timers…", Style = Theme.Style("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left };
        timersLink.Click += (_, _) => SelectTab("Timers");
        var timers = Card("Timers", null, _ovNoTimers, _ovTimers, timersLink);

        var stack = new StackPanel { Margin = new Thickness(28, 22, 28, 28) };
        var title = new DockPanel();
        _ovIdle.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(_ovIdle, Dock.Right);
        title.Children.Add(_ovIdle);
        title.Children.Add(PageTitle("Overview"));
        stack.Children.Add(title);
        stack.Children.Add(new Border { Height = 8 });
        stack.Children.Add(_ovNotReading);
        stack.Children.Add(_ovAccuracy);
        stack.Children.Add(tiles);
        stack.Children.Add(small);
        stack.Children.Add(actions);
        stack.Children.Add(_ovMapsCard);
        stack.Children.Add(_ovGoalsCard);
        stack.Children.Add(timers);
        return Scrolling.Page(AtMost(916, stack));
    }

    private void RefreshOverview(LiveView v)
    {
        var s = v.Snapshot;
        var notReading = Format.NotReading(v.Status);
        ((TextBlock)_ovNotReading.Child).Text = notReading ?? "";
        _ovNotReading.Visibility = notReading is null ? Visibility.Collapsed : Visibility.Visible;
        ((TextBlock)_ovAccuracy.Child).Text = v.Accuracy ?? "";
        _ovAccuracy.Visibility = v.Accuracy is null ? Visibility.Collapsed : Visibility.Visible;
        var idle = s.Idle is { IsIdle: true };
        _ovIdle.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        var trends = _settings.Overlay.ShowTrends;
        _ovShare.IsEnabled = s.PlayTime > TimeSpan.Zero;

        var e = s.Exp;
        var arrow = ExpInsight.Trend(e, s.PlayTime, idle);
        _expTile.Show(StatsContent.ExpRate(new WindowRates(e.PerHourRecent, null, null), e), "last 5 min",
            (e.NeedsLevel ? StatsContent.NeedsLevelText(s) + " · " : "") +
            (e.PerHourSession > 0 ? $"session {Format.Exp(e.PerHourSession, e.Approximate)}/h · " : "") +
            $"{Format.Exp(e.GainedSession, e.Approximate)} gained in {Format.Clock(s.PlayTime)}" +
            (e.LevelUps > 0 ? $" · {e.LevelUps} level{(e.LevelUps == 1 ? "" : "s")}" : ""),
            trends ? v.Trends.Exp : null, arrow);

        var eta = v.Eta;
        var levelLine = string.Join(" · ", new[]
        {
            eta.Time is { } time ? $"next in {Format.Duration(time)}" + (eta.At is { } at ? $" (~{at.ToLocalTime():HH:mm})" : "") : idle ? "idle, paused" : null,
            e.ExpToLevel is { } toGo ? $"{Format.Exp(toGo, e.Approximate)} to go" : null,
            eta.KillsToLevel is { } kills ? $"≈ {Format.Number(kills)} kills" : null,
        }.Where(x => x is not null));
        _levelTile.Show(e.CurrentPercent is { } pct ? Format.Percent(pct) : "–",
            s.Level is { } lv ? $"of level {lv}" : "",
            levelLine.Length > 0 ? levelLine : "learned while you play",
            null, fraction: e.CurrentPercent is { } f ? (double)f / 100 : 0);

        // Per hour only after a minute played, as EXP/h: a 30-second session's +50K/h means nothing. Until 5 minutes, "rough".
        var rated = s.PlayTime >= ExpTracker.MinRateTime;
        var rough = rated && s.PlayTime < ExpTracker.RecentWindow ? "rough" : "";
        var p = s.Profit;
        _profitTile.Show(rated ? (p.ProfitPerHour >= 0 ? "+" : "") + Format.Compact(p.ProfitPerHour) : "–", rough,
            $"{Format.Compact(p.Profit)} this session" + (p.PotionCost > 0 ? $" · potions −{Format.Compact(p.PotionCost)}" : "") +
            (p.UnpricedItems > 0 ? $" · {p.UnpricedItems} unpriced" : ""),
            trends ? v.Trends.Profit : null);

        var m = s.Mesos;
        _mesoTile.Show(rated && m.PickedUpPerHour > 0 ? Format.Compact(m.PickedUpPerHour) : "–", rough,
            $"{Format.Compact(m.PickedUp)} picked up" +
            (m.NetChange is { } net ? $" · net {(net >= 0 ? "+" : "")}{Format.Compact(net)}" : ""), null);
        _shareTile.Show(ExpInsight.LevelPercentPerHour(e.PerHourRecent, ExpInsight.Requirement(e)) is { } share ? Format.Decimal(share) + "%" : "–", "",
            ExpInsight.LevelPercentPerHour(e.PerHourSession, ExpInsight.Requirement(e)) is { } sessionShare
                ? $"session {Format.Decimal(sessionShare)}%/h" : "", null);
        _perExpTile.Show(ExpInsight.CostPerExp(p.PotionCost, e.GainedSession) is { } costPerExp ? Format.Cost(costPerExp) : "–", "",
            "", null);
        _activeTile.Show(ExpInsight.ActiveShare(s.PlayTime, s.Idle) is { } active ? Format.Fraction(active) : "–", "",
            s.Idle is { AutoPauseOn: true } idleState
                ? idleState.Total < TimeSpan.FromMinutes(1) ? "" : $"{Format.ShortDuration(idleState.Total)} idle"
                : "auto-pause off", null);
        _deathTile.Show(Format.Number(e.Deaths), "",
            ExpInsight.DeathCost(e.LostSession, e.PerHourSession) is { } cost ? $"{(e.Approximate ? "≈ " : "")}−{Format.Compact(e.LostSession)} EXP ≈ {Format.ShortDuration(cost)}"
            : e.LostSession > 0 ? $"{(e.Approximate ? "≈ " : "")}−{Format.Compact(e.LostSession)} EXP" : "", null);

        RefreshOverviewMaps(s);
        RefreshOverviewGoals(v);
        RefreshOverviewTimers(v.Timers);
    }

    /// <summary>
    /// The maps of this session, most played first: level, time, EXP/h, mesos/h (profit: mesos + items − potions, as the
    /// Maps tab counts it) and what each EXP point cost.
    /// </summary>
    private void RefreshOverviewMaps(SessionSnapshot s)
    {
        var lines = (s.ByMap ?? [])
            .Where(l => l.Map != KillTracker.UnknownMap && l.PlayTime >= TimeSpan.FromMinutes(1))
            .OrderByDescending(l => l.PlayTime)
            .Take(6)
            .ToList();
        _ovMapsCard.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _ovMaps.Children.Clear();
        _ovMaps.RowDefinitions.Clear();
        if (_ovMaps.ColumnDefinitions.Count == 0)
        {
            _ovMaps.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var w in new[] { 50, 70, 90, 90, 80 }) _ovMaps.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        }
        if (lines.Count == 0) return;
        void Add(int row, int col, string text, bool head = false, bool bold = false)
        {
            var cell = new TextBlock
            {
                Text = text,
                Foreground = head ? Palette.TextMuted : Palette.Text,
                FontWeight = head || bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextAlignment = col == 0 ? TextAlignment.Left : TextAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(col == 0 ? 0 : 6, 3, 0, 3),
            };
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, col);
            _ovMaps.Children.Add(cell);
        }
        _ovMaps.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] heads = ["Map", "Lv", "Played", "EXP/h", "Mesos/h", "Cost/EXP"];
        for (var c = 0; c < heads.Length; c++) Add(0, c, heads[c], head: true);
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            var hours = l.PlayTime.TotalHours;
            var rate = hours > 0 ? l.Exp / hours : 0;
            _ovMaps.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var current = s.MapName is { } now && MapNames.Same(now, l.Map);
            Add(i + 1, 0, Format.ShortMap(l.Map) + (current ? "  ●" : ""));
            Add(i + 1, 1, l.Level?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "–");
            Add(i + 1, 2, Format.Clock(l.PlayTime));
            Add(i + 1, 3, rate > 0 ? Format.Exp(rate, l.ExpApproximate) : "–", bold: true);
            Add(i + 1, 4, hours > 0 ? Format.Compact(l.Profit(_settings.Profit.LeaveOutConsumables) / hours) : "–");
            Add(i + 1, 5, ExpInsight.CostPerExp(l.PotionCost, l.Exp) is { } cost ? Format.Cost(cost) : "–");
        }
    }

    private void RefreshOverviewGoals(LiveView v)
    {
        var open = v.Goals.Where(g => g.Goal.Done is null || g.JustDone).ToList();
        _ovGoalsCard.Visibility = open.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var key = string.Join(",", open.Select(g => g.Goal.Id));
        if (key != _ovGoalKey)
        {
            _ovGoalKey = key;
            _ovGoals.Children.Clear();
            foreach (var g in open) _ovGoals.Children.Add(new GoalRow(g.Goal, null).Root);
        }
        for (var i = 0; i < open.Count; i++)
            ((GoalRow)((FrameworkElement)_ovGoals.Children[i]).Tag).Show(open[i], v.Snapshot.At);
    }

    private void RefreshOverviewTimers(IReadOnlyList<StatTimerSnapshot> timers)
    {
        RefreshTimerCards(timers, _ovTimerCards, _ovTimers);
        _ovNoTimers.Text = timers.Count == 0 ? "No timers yet." : "";
        _ovNoTimers.Visibility = timers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The timers with their buttons, on the Overview and Timers tabs: one card each, kept while their number stays the same.</summary>
    private void RefreshTimerCards(IReadOnlyList<StatTimerSnapshot> timers, List<StatsWindow.TimerCard> cards, StackPanel list)
    {
        if (cards.Count != timers.Count)
        {
            list.Children.Clear();
            cards.Clear();
            for (var i = 0; i < timers.Count; i++)
            {
                var card = new StatsWindow.TimerCard(i, _host.Actions.ToggleTimer, _host.Actions.ResetTimer);
                cards.Add(card);
                list.Children.Add(card.Root);
            }
        }
        for (var i = 0; i < timers.Count; i++) cards[i].Show(timers[i]);
    }

    /// <summary>
    /// One headline number: a label, the number (with a trend arrow), what it is, a line under it, and a trend line
    /// or a progress bar. Small tiles have a smaller number and no caption.
    /// </summary>
    private sealed class Tile
    {
        private readonly TextBlock _value = new() { FontWeight = FontWeights.SemiBold, Foreground = Palette.Text };
        private readonly TextBlock _arrow = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        private readonly TextBlock _caption = new() { Foreground = Palette.TextDim, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 5) };
        private readonly TextBlock _sub = new() { Foreground = Palette.TextMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        private readonly TrendView? _trend;
        private readonly ProgressLine? _bar;
        private readonly Brush _accent;

        public Tile(string label, Brush accent, bool trend = true, bool bar = false, bool small = false, string? tip = null)
        {
            _accent = accent;
            _value.FontSize = small ? 20 : 26;
            _arrow.FontSize = small ? 13 : 16;
            var stack = new StackPanel();
            var header = Theme.SectionHeader(label, accent, small ? 12 : 13);
            header.Margin = new Thickness(0, 0, 0, small ? 4 : 6);
            stack.Children.Add(header);
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(_value);
            line.Children.Add(_arrow);
            line.Children.Add(_caption);
            stack.Children.Add(line);
            if (bar)
            {
                _bar = new ProgressLine(accent, 6) { Margin = new Thickness(0, 6, 0, 4) };
                stack.Children.Add(_bar);
            }
            if (small) _sub.FontSize = 11.5;
            stack.Children.Add(_sub);
            if (trend)
            {
                _trend = new TrendView { Height = 28, Interactive = true, Margin = new Thickness(0, 8, 0, 0) };
                stack.Children.Add(_trend);
            }
            Root = new Border
            {
                Background = Palette.Surface,
                BorderBrush = Palette.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = small ? new Thickness(12, 10, 12, 10) : new Thickness(16, 12, 16, 12),
                Margin = new Thickness(6, 0, 6, 12),
                Child = stack,
                ToolTip = tip,
            };
        }

        public Border Root { get; }

        public void Show(string value, string caption, string sub, IReadOnlyList<TrendPoint>? trend,
            RateTrend arrow = RateTrend.Unknown, double? fraction = null)
        {
            _value.Text = value;
            _caption.Text = caption;
            _caption.Visibility = caption.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _sub.Text = sub;
            if (StatRowsView.Arrow(arrow) is { } a)
            {
                _arrow.Text = a.Glyph;
                _arrow.Foreground = a.Brush;
                _arrow.Visibility = Visibility.Visible;
            }
            else
            {
                _arrow.Visibility = Visibility.Collapsed;
            }
            if (_bar is not null) _bar.Fraction = fraction ?? 0;
            if (_trend is null) return;
            _trend.Visibility = trend is null ? Visibility.Collapsed : Visibility.Visible;
            if (trend is not null) _trend.Show(trend, _accent);
        }
    }

    /// <summary>
    /// A goal: title, progress bar, where it stands and its ETA, notes, and (on the Goals tab) a Remove button.
    /// The row is its root's <see cref="FrameworkElement.Tag"/>.
    /// </summary>
    private sealed class GoalRow
    {
        private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _amount = new() { Foreground = Palette.TextDim, Margin = new Thickness(12, 0, 0, 0) };
        private readonly ProgressLine _bar = new(Palette.Accent) { Margin = new Thickness(0, 6, 0, 5) };
        private readonly TextBlock _status = new() { Foreground = Palette.Text };
        private readonly TextBlock _notes = new() { Foreground = Palette.TextMuted, TextWrapping = TextWrapping.Wrap };

        public GoalRow(Goal goal, Action? remove)
        {
            var head = new DockPanel();
            if (remove is not null)
            {
                var button = new Button { Content = "Remove", Style = Theme.Style("QuietButton"), Margin = new Thickness(8, -4, 0, 0) };
                button.Click += (_, _) => remove();
                DockPanel.SetDock(button, Dock.Right);
                head.Children.Add(button);
            }
            DockPanel.SetDock(_amount, Dock.Right);
            head.Children.Add(_amount);
            head.Children.Add(_title);
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            stack.Children.Add(head);
            stack.Children.Add(_bar);
            stack.Children.Add(_status);
            stack.Children.Add(_notes);
            Root = stack;
            Root.Tag = this;
            _title.Text = GoalText.Title(goal);
        }

        public FrameworkElement Root { get; }

        public void Show(GoalProgress p, DateTimeOffset now)
        {
            _title.Text = GoalText.Title(p.Goal);
            _amount.Text = GoalText.Amount(p);
            _bar.Fraction = p.Fraction;
            _bar.Fill = p.Goal.Done is not null ? Palette.Good : Palette.Accent;
            _status.Text = GoalText.Status(p, now);
            _status.Foreground = p.Goal.Done is not null ? Palette.Good : Palette.Text;
            _notes.Text = string.Join(" · ", p.Notes);
            _notes.Visibility = p.Notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // Cards whose content is filled later.
    private static StackPanel CardContent(string? heading, string? about, params UIElement[] children)
    {
        var stack = new StackPanel();
        if (heading is not null)
        {
            stack.Children.Add(Heading(heading, 14.5, about));
            stack.Children.Add(new Border { Height = 8 });
        }
        foreach (var c in children) stack.Children.Add(c);
        return stack;
    }

    private static void StyleCard(Border card)
    {
        card.Background = Palette.Surface;
        card.BorderBrush = Palette.Line;
        card.BorderThickness = new Thickness(1);
        card.CornerRadius = new CornerRadius(10);
        card.Padding = new Thickness(18, 16, 18, 16);
        card.Margin = new Thickness(0, 0, 0, 14);
    }
}
