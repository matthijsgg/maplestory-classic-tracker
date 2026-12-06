using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App.Overlay;

/// <summary>
/// All stats in one normal window, e.g. for a second screen. Unlike the panels it stays visible when the game
/// is not in front, and it has buttons: reset the session, and start, pause or reset each timer.
/// Closing it only hides it; reopen it from the tray menu or the main window.
/// </summary>
internal sealed class StatsWindow : Window
{
    private const double TextSize = 13;

    private readonly StatsWindowLayout _layout;
    private readonly Action<int> _toggleTimer;
    private readonly Action<int> _resetTimer;
    private readonly TextBlock _notReading = new() { Foreground = Palette.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 6), Visibility = Visibility.Collapsed };
    private readonly StackPanel _timerHost = new();
    private readonly StackPanel _sections = new();
    private readonly List<TimerCard> _timerCards = new();
    private readonly Dictionary<string, Grid> _sectionRows = new();
    private string _sectionKey = "";
    private bool _allowClose;

    public StatsWindow(StatsWindowLayout layout, bool hideFromCapture, Action resetSession, Action<int> toggleTimer,
        Action<int> resetTimer)
    {
        _layout = layout;
        _toggleTimer = toggleTimer;
        _resetTimer = resetTimer;
        Title = "MapleTracker stats";
        Background = Palette.Window;
        FontFamily = new FontFamily("Segoe UI");
        Theme.UseTabularNumbers(this);
        FontSize = TextSize;
        Foreground = Palette.Text;
        ShowActivated = false; // never pull focus away from the game when it appears
        Width = layout.Width;
        Height = layout.Height;
        MinWidth = 260;
        MinHeight = 200;
        Topmost = layout.Topmost;
        Icon = Theme.AppIcon;
        PlaceOnScreen();

        var reset = new Button
        {
            Content = "Reset session",
            ToolTip = "Saves this session to sessions.jsonl and starts a new one. The timers are not affected.",
        };
        reset.Click += (_, _) => resetSession();
        var topmost = new CheckBox
        {
            Content = "On top",
            Foreground = Palette.TextDim,
            IsChecked = layout.Topmost,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Keep this window above other windows",
        };
        topmost.Checked += (_, _) => Topmost = _layout.Topmost = true;
        topmost.Unchecked += (_, _) => Topmost = _layout.Topmost = false;

        var toolbar = new DockPanel { Margin = new Thickness(12, 12, 12, 6) };
        DockPanel.SetDock(topmost, Dock.Right);
        toolbar.Children.Add(topmost);
        toolbar.Children.Add(new ContentControl { Content = reset, HorizontalAlignment = HorizontalAlignment.Left });

        var body = new StackPanel { Margin = new Thickness(12, 2, 12, 12) };
        body.Children.Add(_timerHost);
        body.Children.Add(_sections);

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(_notReading, Dock.Top);
        root.Children.Add(toolbar);
        root.Children.Add(_notReading);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        SourceInitialized += (_, _) =>
        {
            Theme.UseDarkTitleBar(this);
            if (hideFromCapture) OverlayWindows.HideFromCapture(this, new WindowInteropHelper(this).Handle);
        };
        LocationChanged += (_, _) => Remember();
        SizeChanged += (_, _) => Remember();
    }

    /// <summary>
    /// Fill in the latest numbers. <paramref name="isVisible"/> is the same choice as for the panels. While the game
    /// isn't being read the numbers stop changing, so a line at the top says so.
    /// </summary>
    public void Refresh(IReadOnlyList<StatsSection> sections, IReadOnlyList<StatTimerSnapshot> timers, Func<string, bool> isVisible,
        Vision.EngineStatus? status)
    {
        _notReading.Text = Format.NotReading(status) ?? "";
        _notReading.Visibility = _notReading.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_timerCards.Count != timers.Count) BuildTimerCards(timers.Count);
        for (var i = 0; i < timers.Count; i++) _timerCards[i].Show(timers[i]);

        // Rebuild the cards only when the choice of sections changed; otherwise just refill their rows.
        var shown = sections.Where(s => s.Id != "timers" && isVisible(s.Id)).ToList();
        var key = string.Join(",", shown.Select(s => s.Id));
        if (key != _sectionKey)
        {
            _sectionKey = key;
            _sections.Children.Clear();
            _sectionRows.Clear();
            foreach (var section in shown)
            {
                var rows = new Grid();
                _sectionRows[section.Id] = rows;
                _sections.Children.Add(Card(section.Title, Palette.SectionAccent(section.Id), rows));
            }
        }
        foreach (var section in shown)
            StatRowsView.Fill(_sectionRows[section.Id], section.Rows, TextSize, Palette.SectionAccent(section.Id));
    }

    /// <summary>Close for real (app exit). Otherwise closing only hides the window.</summary>
    public void CloseForGood()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        Remember();
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    private void BuildTimerCards(int count)
    {
        _timerHost.Children.Clear();
        _timerCards.Clear();
        for (var i = 0; i < count; i++)
        {
            var card = new TimerCard(i, _toggleTimer, _resetTimer);
            _timerCards.Add(card);
            _timerHost.Children.Add(card.Root);
        }
    }

    private void Remember()
    {
        if (WindowState != WindowState.Normal || !IsLoaded) return;
        _layout.Left = Left;
        _layout.Top = Top;
        _layout.Width = ActualWidth;
        _layout.Height = ActualHeight;
    }

    /// <summary>Where it was last time, if that is still on a screen; otherwise near the right edge.</summary>
    private void PlaceOnScreen()
    {
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (_layout.Left is { } left && _layout.Top is { } top &&
            screen.IntersectsWith(new Rect(left + 40, top + 10, Math.Max(1, Width - 80), 40)))
        {
            Left = left;
            Top = top;
            return;
        }
        var work = SystemParameters.WorkArea;
        Left = work.Right - Width - 20;
        Top = work.Top + 60;
    }

    private static Border Card(string title, Brush accent, UIElement body)
    {
        var box = new StackPanel();
        var header = Theme.SectionHeader(title, accent, TextSize);
        header.Margin = new Thickness(0, 0, 0, 8);
        box.Children.Add(header);
        box.Children.Add(body);
        return new Border
        {
            Background = Palette.Surface,
            BorderBrush = Palette.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 11, 14, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = box,
        };
    }

    /// <summary>One timer: name, running state, the time in large type, its stats, and its two buttons.</summary>
    internal sealed class TimerCard
    {
        private static readonly Brush Accent = Palette.SectionAccent("timers");

        private readonly TextBlock _name = new() { FontSize = TextSize * 1.08, FontWeight = FontWeights.SemiBold, Foreground = Accent, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _state = new() { FontSize = TextSize * 0.85, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        private readonly TextBlock _time = new() { FontSize = TextSize * 2, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 4) };
        private readonly Grid _details = new();
        private readonly Button _toggle = new() { MinWidth = 72 };
        private bool _accented;

        public TimerCard(int index, Action<int> toggle, Action<int> reset)
        {
            _toggle.Click += (_, _) => toggle(index);
            var clear = new Button { Content = "Reset", Margin = new Thickness(6, 0, 0, 0) };
            clear.Click += (_, _) => reset(index);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            buttons.Children.Add(_toggle);
            buttons.Children.Add(clear);

            var head = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Right);
            head.Children.Add(buttons);
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(_name);
            title.Children.Add(_state);
            head.Children.Add(title);

            var box = new StackPanel();
            box.Children.Add(head);
            box.Children.Add(_time);
            box.Children.Add(_details);
            Root = new Border
            {
                Background = Palette.Surface,
                BorderBrush = Palette.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 12),
                Margin = new Thickness(0, 0, 0, 8),
                Child = box,
            };
        }

        public Border Root { get; }

        public void Show(StatTimerSnapshot t)
        {
            _name.Text = t.Name;
            var started = t.Running || t.Elapsed > TimeSpan.Zero;
            _state.Text = t.Running ? "● running" : t.AutoPaused ? "idle, paused" : started ? "paused" : "";
            _state.Foreground = t.Running ? Palette.Good : Palette.TextMuted;
            _time.Text = Format.Clock(t.Elapsed);
            _time.Foreground = t.Running ? Palette.Text : Palette.TextDim;
            _toggle.Content = t.Running ? "Pause" : started ? "Resume" : "Start";
            // Orange while it can be started; changed only when needed, as a new style rebuilds the button.
            if (_accented != !t.Running)
            {
                _accented = !t.Running;
                if (_accented) _toggle.Style = Theme.Style("AccentButton");
                else _toggle.ClearValue(FrameworkElement.StyleProperty);
            }
            Root.BorderBrush = t.Running ? Accent : Palette.Line;
            StatRowsView.Fill(_details, StatsContent.TimerDetailRows(t).Select(r => r with { Kind = RowKind.Stat }).ToList(), TextSize, Accent);
        }
    }
}
