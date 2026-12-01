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
/// is not in front, and it has buttons: reset the session, and start, pause or reset the two timers.
/// Closing it only hides it; reopen it from the tray menu.
/// </summary>
internal sealed class StatsWindow : Window
{
    private static readonly Brush Back = new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x1E));
    private static readonly Brush Card = new SolidColorBrush(Color.FromRgb(0x1C, 0x1F, 0x2A));
    private static readonly Brush ButtonBack = new SolidColorBrush(Color.FromRgb(0x2A, 0x2E, 0x3C));
    private static readonly Brush Line = new SolidColorBrush(Color.FromRgb(0x3A, 0x3F, 0x50));
    private static readonly Brush LabelBrush = new SolidColorBrush(Color.FromRgb(0xA9, 0xB1, 0xC2));
    private static readonly Brush ValueBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF8));
    private static readonly Brush TitleBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xB9, 0x42));

    private readonly StatsWindowLayout _layout;
    private readonly StackPanel _sections = new();
    private readonly (TextBlock Name, TextBlock Time, Button Toggle, StackPanel Details)[] _timers;
    private readonly CheckBox _topmost;
    private bool _allowClose;

    public StatsWindow(StatsWindowLayout layout, bool hideFromCapture, Action resetSession, Action<int> toggleTimer,
        Action<int> resetTimer)
    {
        _layout = layout;
        Title = "MapleTracker stats";
        Background = Back;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Foreground = ValueBrush;
        ShowActivated = false; // never pull focus away from the game when it appears
        Width = layout.Width;
        Height = layout.Height;
        MinWidth = 240;
        MinHeight = 200;
        Topmost = layout.Topmost;
        Icon = MakeIcon();
        PlaceOnScreen();

        var top = new StackPanel { Margin = new Thickness(10, 10, 10, 4) };

        var reset = MakeButton("Reset session");
        reset.ToolTip = "Saves this session to sessions.jsonl and starts a new one. The timers are not affected.";
        reset.HorizontalAlignment = HorizontalAlignment.Stretch;
        reset.Click += (_, _) => resetSession();
        top.Children.Add(reset);

        _timers = new (TextBlock, TextBlock, Button, StackPanel)[2];
        for (var i = 0; i < 2; i++)
        {
            var index = i;
            var name = new TextBlock { Foreground = TitleBrush, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var time = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
            var toggle = MakeButton("Start");
            toggle.Click += (_, _) => toggleTimer(index);
            var clear = MakeButton("Reset");
            clear.Click += (_, _) => resetTimer(index);
            clear.Margin = new Thickness(6, 0, 0, 0);

            var head = new DockPanel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(toggle);
            buttons.Children.Add(clear);
            DockPanel.SetDock(buttons, Dock.Right);
            head.Children.Add(buttons);
            head.Children.Add(name);

            var details = new StackPanel();
            var box = new StackPanel();
            box.Children.Add(head);
            box.Children.Add(time);
            box.Children.Add(details);
            top.Children.Add(CardOf(box));
            _timers[i] = (name, time, toggle, details);
        }

        _topmost = new CheckBox
        {
            Content = "Always on top",
            Foreground = LabelBrush,
            IsChecked = layout.Topmost,
            Margin = new Thickness(12, 4, 12, 10),
        };
        _topmost.Checked += (_, _) => Topmost = _layout.Topmost = true;
        _topmost.Unchecked += (_, _) => Topmost = _layout.Topmost = false;

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_topmost, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(_topmost);
        root.Children.Add(new ScrollViewer
        {
            Content = _sections,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(10, 0, 10, 0),
        });
        Content = root;

        SourceInitialized += (_, _) =>
        {
            if (hideFromCapture)
                Win32.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, Win32.WDA_EXCLUDEFROMCAPTURE);
        };
        LocationChanged += (_, _) => Remember();
        SizeChanged += (_, _) => Remember();
    }

    /// <summary>Fill in the latest numbers. <paramref name="isVisible"/> is the same choice as for the panels.</summary>
    public void Refresh(IReadOnlyList<StatsSection> sections, IReadOnlyList<StatTimerSnapshot> timers, Func<string, bool> isVisible)
    {
        for (var i = 0; i < _timers.Length && i < timers.Count; i++)
        {
            var (name, time, toggle, details) = _timers[i];
            var t = timers[i];
            name.Text = t.Name;
            time.Text = Format.Clock(t.Elapsed);
            time.Foreground = t.Running ? ValueBrush : LabelBrush;
            toggle.Content = t.Running ? "Pause" : t.Elapsed > TimeSpan.Zero ? "Resume" : "Start";
            FillRows(details, StatsContent.TimerDetailRows(t).Select(r => (r.Item1.Trim(), r.Item2)).ToList());
        }

        _sections.Children.Clear();
        foreach (var section in sections.Where(s => s.Id != "timers" && isVisible(s.Id)))
        {
            var box = new StackPanel();
            box.Children.Add(new TextBlock
            {
                Text = section.Title.ToUpperInvariant(),
                Foreground = TitleBrush,
                FontWeight = FontWeights.SemiBold,
                FontSize = 11,
                Margin = new Thickness(0, 0, 0, 4),
            });
            var rows = new StackPanel();
            FillRows(rows, section.Rows);
            box.Children.Add(rows);
            _sections.Children.Add(CardOf(box));
        }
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
        if (_layout.Left is { } left && _layout.Top is { } top &&
            screen.IntersectsWith(new Rect(left + 40, top + 10, Math.Max(1, Width - 80), 40)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
            return;
        }
        var work = SystemParameters.WorkArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = work.Right - Width - 20;
        Top = work.Top + 60;
    }

    private static void FillRows(Panel target, IReadOnlyList<(string Label, string Value)> rows)
    {
        target.Children.Clear();
        foreach (var (label, value) in rows)
        {
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            if (label.Length > 0)
            {
                var l = new TextBlock { Text = label, Foreground = LabelBrush, Margin = new Thickness(0, 0, 12, 0) };
                DockPanel.SetDock(l, Dock.Left);
                row.Children.Add(l);
            }
            row.Children.Add(new TextBlock
            {
                Text = value,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = label.Length > 0 ? TextAlignment.Right : TextAlignment.Left,
                TextWrapping = TextWrapping.Wrap,
            });
            target.Children.Add(row);
        }
    }

    /// <summary>The orange "M" of the tray icon, for the title bar and taskbar.</summary>
    private static ImageSource MakeIcon()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xF5, 0x8A, 0x1F)), null, new Point(16, 16), 15, 15);
            var text = new FormattedText("M", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 17,
                Brushes.White, 1.0);
            dc.DrawText(text, new Point(16 - text.Width / 2, 16 - text.Height / 2));
        }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static Border CardOf(UIElement child) => new()
    {
        Background = Card,
        BorderBrush = Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 8, 10, 8),
        Margin = new Thickness(0, 6, 0, 0),
        Child = child,
    };

    private static readonly Brush ButtonHover = new SolidColorBrush(Color.FromRgb(0x3A, 0x40, 0x52));
    private static readonly ControlTemplate FlatButton = MakeFlatButtonTemplate();

    private static Button MakeButton(string text)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 64,
            Padding = new Thickness(10, 3, 10, 3),
            Background = ButtonBack,
            Foreground = ValueBrush,
            BorderBrush = Line,
            Cursor = System.Windows.Input.Cursors.Hand,
            Template = FlatButton,
        };
        button.MouseEnter += (_, _) => button.Background = ButtonHover;
        button.MouseLeave += (_, _) => button.Background = ButtonBack;
        return button;
    }

    /// <summary>A plain rounded button; the default WPF one turns light blue on hover, unreadable here.</summary>
    private static ControlTemplate MakeFlatButtonTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }
}
