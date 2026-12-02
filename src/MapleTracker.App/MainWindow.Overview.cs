using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MapleTracker.App.Overlay;
using MapleTracker.Core.Hotkeys;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App;

/// <summary>
/// The Overview tab: an action bar with everything the tray menu does, the session's headline numbers with trend
/// lines, time to next level, goals and the timers. Updates every second while open.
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
    private readonly Button _ovArrange = new() { Margin = new Thickness(0, 0, 8, 8) };
    private readonly Segmented<StatsDisplay> _ovDisplay = new(
        (StatsDisplay.Panels, "Panels"), (StatsDisplay.Window, "Stats window"), (StatsDisplay.Both, "Both"));
    private readonly CheckBox _ovCompact = new() { Content = "Compact panels", Margin = new Thickness(0, 0, 18, 8), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _ovAutoPause = new() { Content = "Auto-pause", Margin = new Thickness(0, 0, 18, 8), VerticalAlignment = VerticalAlignment.Center };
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
    private readonly Tile _expTile = new("EXP", Palette.SectionAccent("exp"));
    private readonly Tile _mesoTile = new("Mesos", Palette.SectionAccent("mesos"));
    private readonly Tile _profitTile = new("Profit", Palette.SectionAccent("profit"));
    private readonly Tile _levelTile = new("Next level", Palette.SectionAccent("exp"), trend: false);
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
        _ovCompact.Checked += (_, _) => { if (!_syncing) a.SetCompact(true); };
        _ovCompact.Unchecked += (_, _) => { if (!_syncing) a.SetCompact(false); };
        _ovCompact.ToolTip = "Each panel as one short line with its main number.";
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

        var bar = new WrapPanel();
        foreach (var e in new UIElement[] { _ovArrange, _ovDisplay, _ovCompact, _ovAutoPause, stats, reset, _ovIdle })
            bar.Children.Add(e);
        var actions = new Border
        {
            Background = Palette.Surface,
            BorderBrush = Palette.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 4),
            Margin = new Thickness(0, 0, 0, 14),
            Child = bar,
        };

        var tiles = new UniformGrid { Columns = 2, Margin = new Thickness(-6, 0, -6, 8) };
        foreach (var t in new[] { _expTile, _mesoTile, _profitTile, _levelTile }) tiles.Children.Add(t.Root);

        var manage = new Button { Content = "Goals…", Style = Theme.Style("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left };
        manage.Click += (_, _) => SelectTab("Goals");
        _ovGoalsCard.Child = CardContent("Goals", null, _ovGoals, manage);
        StyleCard(_ovGoalsCard);

        var timers = Card("Timers", null, _ovNoTimers, _ovTimers);

        var stack = new StackPanel { Margin = new Thickness(28, 22, 28, 28), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
        stack.Children.Add(PageTitle("Overview"));
        stack.Children.Add(new Border { Height = 8 });
        stack.Children.Add(_ovNotReading);
        stack.Children.Add(actions);
        stack.Children.Add(tiles);
        stack.Children.Add(_ovGoalsCard);
        stack.Children.Add(timers);
        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void RefreshOverview(LiveView v)
    {
        var s = v.Snapshot;
        var notReading = Format.NotReading(v.Status);
        ((TextBlock)_ovNotReading.Child).Text = notReading ?? "";
        _ovNotReading.Visibility = notReading is null ? Visibility.Collapsed : Visibility.Visible;
        var idle = s.Idle is { IsIdle: true };
        _ovIdle.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        var trends = _settings.Overlay.ShowTrends;

        var e = s.Exp;
        _expTile.Show(Format.Compact(e.GainedSession), "gained" + (e.LevelUps > 0 ? $" · {e.LevelUps} level{(e.LevelUps == 1 ? "" : "s")}" : ""),
            (e.PerHourRecent > 0 ? $"{Format.Compact(e.PerHourRecent)}/h last 5 min" : "–/h") +
            (e.PerHourSession > 0 ? $" · {Format.Compact(e.PerHourSession)}/h session" : "") + $" · played {Format.Clock(s.PlayTime)}",
            trends ? v.Trends.Exp : null);

        var m = s.Mesos;
        _mesoTile.Show(Format.Compact(m.PickedUp), "picked up",
            (m.PickedUpPerHour > 0 ? $"{Format.Compact(m.PickedUpPerHour)}/h" : "–/h") +
            (m.NetChange is { } net ? $" · net {(net >= 0 ? "+" : "")}{Format.Compact(net)}" + (m.NetPerHour is { } nph ? $" ({Format.Compact(nph)}/h)" : "") : " · net: open the inventory"),
            trends ? v.Trends.Mesos : null);

        var p = s.Profit;
        _profitTile.Show((p.ProfitPerHour >= 0 ? "+" : "") + Format.Compact(p.ProfitPerHour) + "/h", "profit",
            $"{Format.Compact(p.Profit)} this session" + (p.UnpricedItems > 0 ? $" · {p.UnpricedItems} unpriced" : ""),
            trends ? v.Trends.Profit : null);

        var eta = v.Eta;
        var levelLine = string.Join(" · ", new[]
        {
            eta.At is { } at ? $"~{at.ToLocalTime():HH:mm}" : idle ? "idle, paused" : null,
            e.CurrentPercent is { } pct ? Format.Percent(pct) : null,
            e.ExpToLevel is { } toGo ? $"{Format.Compact(toGo)} to go" : null,
            eta.KillsToLevel is { } kills ? $"≈ {Format.Number(kills)} kills" : null,
        }.Where(x => x is not null));
        _levelTile.Show(eta.Time is { } time ? Format.Duration(time) : "–",
            _settings.Overlay.LevelEta switch
            {
                LevelEtaBasis.Recent => "at the last 5 minutes' rate",
                LevelEtaBasis.Session => "at the session's rate",
                var b => $"at timer {b - LevelEtaBasis.Timer1 + 1}'s rate",
            },
            levelLine.Length > 0 ? levelLine : "the EXP needed is learned from the status bar", null);

        RefreshOverviewGoals(v);
        RefreshOverviewTimers(v.Timers);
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
        if (_ovTimerCards.Count != timers.Count)
        {
            _ovTimers.Children.Clear();
            _ovTimerCards.Clear();
            for (var i = 0; i < timers.Count; i++)
            {
                var card = new StatsWindow.TimerCard(i, _host.Actions.ToggleTimer, _host.Actions.ResetTimer);
                _ovTimerCards.Add(card);
                _ovTimers.Children.Add(card.Root);
            }
        }
        for (var i = 0; i < timers.Count; i++) _ovTimerCards[i].Show(timers[i]);
        _ovNoTimers.Text = timers.Count == 0 ? "No timers. Add one on the Timers tab." : "";
        _ovNoTimers.Visibility = timers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>One headline number: a label, the number, what it is, a line under it and a trend line.</summary>
    private sealed class Tile
    {
        private readonly TextBlock _value = new() { FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = Palette.Text };
        private readonly TextBlock _caption = new() { Foreground = Palette.TextDim, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 5) };
        private readonly TextBlock _sub = new() { Foreground = Palette.TextMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        private readonly TrendView? _trend;
        private readonly Brush _accent;

        public Tile(string label, Brush accent, bool trend = true)
        {
            _accent = accent;
            var stack = new StackPanel();
            var header = Theme.SectionHeader(label, accent, 13);
            header.Margin = new Thickness(0, 0, 0, 6);
            stack.Children.Add(header);
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(_value);
            line.Children.Add(_caption);
            stack.Children.Add(line);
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
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(6, 0, 6, 12),
                Child = stack,
            };
        }

        public Border Root { get; }

        public void Show(string value, string caption, string sub, IReadOnlyList<TrendPoint>? trend)
        {
            _value.Text = value;
            _caption.Text = caption;
            _sub.Text = sub;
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
    private static StackPanel CardContent(string? heading, string? description, params UIElement[] children)
    {
        var stack = new StackPanel();
        if (heading is not null)
            stack.Children.Add(new TextBlock { Text = heading, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        if (description is not null) stack.Children.Add(Hint(description));
        if (heading is not null || description is not null) stack.Children.Add(new Border { Height = 8 });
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
