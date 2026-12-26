using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MapleTracker.Core.Layout;

namespace MapleTracker.App.Overlay;

/// <summary>
/// Hovering an item in the HUD's drops or the Drops panel shows its name and value. The panels are click-through, so
/// they get no mouse events (and must not: clicks belong to the game). Instead, while that panel is shown, this looks ten
/// times a second where the cursor is (<c>GetCursorPos</c>, which only reads the position) and, when it is over a cell, shows
/// <see cref="HoverTip"/> beside it. Nothing is sent to the game and no mouse hook is used.
/// </summary>
internal sealed class DropHover
{
    private readonly Func<PanelWindow?> _panel;
    private readonly Func<bool> _active;
    private readonly HoverTip _tip;
    private string? _shown; // what the tip shows; the cells are rebuilt every second, so they are compared by content

    /// <param name="panel">The panel that shows the drops now (the HUD or the Drops panel), or null.</param>
    /// <param name="active">False while arranging, folded or compact (no items shown then), or with Drops switched off.</param>
    public DropHover(Func<PanelWindow?> panel, Func<bool> active, double fontSize, bool hideFromCapture)
    {
        _panel = panel;
        _active = active;
        _tip = new HoverTip(fontSize, hideFromCapture);
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => Tick(),
            Application.Current.Dispatcher);
        timer.Start();
    }

    public void SetFontSize(double fontSize)
    {
        _tip.SetFontSize(fontSize);
        _shown = null; // a tip on screen is written again in the new size
    }

    public void Close() => _tip.Close();

    private void Tick()
    {
        var cursor = default(Win32.POINT);
        var info = _active() && _panel() is { IsVisible: true } panel && Win32.GetCursorPos(out cursor) ? Under(panel, cursor) : null;
        if (info is null)
        {
            _shown = null;
            if (_tip.IsVisible) _tip.Hide();
            return;
        }
        var key = info.Title + "\n" + string.Join("\n", info.Lines);
        if (key != _shown)
        {
            _shown = key;
            _tip.Show(info);
        }
        _tip.Place(cursor.X, cursor.Y);
    }

    /// <summary>
    /// The cell or row under the cursor, found by the <see cref="FrameworkElement.Tag"/> that <see cref="HudView"/> and
    /// <see cref="DropGrid"/> put on each. Asks the panel's own visual tree, so the window can stay click-through.
    /// </summary>
    private static DropHoverInfo? Under(PanelWindow panel, Win32.POINT cursor)
    {
        if (panel.ScreenBounds is not { } b || cursor.X < b.X || cursor.Y < b.Y || cursor.X >= b.X + b.Width || cursor.Y >= b.Y + b.Height)
            return null;
        var point = panel.PointFromScreen(new Point(cursor.X, cursor.Y));
        // Skip what isn't shown: unlike the mouse, VisualTreeHelper also hits collapsed elements, where they last were
        // (the grid after a switch to the list, say).
        DependencyObject? hit = null;
        VisualTreeHelper.HitTest(panel,
            v => v is UIElement e && !(e.IsVisible && e.IsHitTestVisible)
                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
            r =>
            {
                hit = r.VisualHit;
                return HitTestResultBehavior.Stop; // the first is the topmost
            },
            new PointHitTestParameters(point));
        for (var v = hit; v is not null; v = VisualTreeHelper.GetParent(v))
            if (v is FrameworkElement { Tag: DropHoverInfo info }) return info;
        return null;
    }
}

/// <summary>
/// The small box <see cref="DropHover"/> shows: click-through, never focused, and kept out of screen capture like
/// the panels (it can cover the pickup log the tracker reads).
/// </summary>
internal sealed class HoverTip : Window
{
    private readonly StackPanel _lines = new();
    private readonly Border _box;
    private readonly bool _hideFromCapture;
    private double _fontSize;
    private IntPtr _hwnd;
    private (int X, int Y) _cursor;

    public HoverTip(double fontSize, bool hideFromCapture)
    {
        _hideFromCapture = hideFromCapture;
        Title = "MapleTracker item";
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Top = -10000; // placed beside the cursor once it has a size
        WindowStyle = WindowStyle.None;
        Background = new SolidColorBrush(OverlayWindows.KeyColor);
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI");
        Theme.UseTabularNumbers(this);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Content = _box = new Border
        {
            Background = Palette.PanelBack,
            BorderBrush = Palette.LineStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 6, 10, 7),
            Child = _lines,
        };
        SetFontSize(fontSize);
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            OverlayWindows.Prepare(this, _hwnd, 0.95, _hideFromCapture);
            var ex = (long)Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE);
            Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, (IntPtr)(ex | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_NOACTIVATE));
        };
        SizeChanged += (_, _) => Place(_cursor.X, _cursor.Y);
    }

    public void SetFontSize(double fontSize)
    {
        _fontSize = Math.Clamp(fontSize, 10, 18);
        FontSize = _fontSize;
        _box.MaxWidth = _fontSize * 30;
    }

    public void Show(DropHoverInfo info)
    {
        _lines.Children.Clear();
        _lines.Children.Add(new TextBlock { Text = info.Title, Foreground = Palette.Text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) });
        foreach (var line in info.Lines)
            _lines.Children.Add(new TextBlock { Text = line, Foreground = Palette.TextDim, FontSize = _fontSize * 0.92, TextWrapping = TextWrapping.Wrap });
        if (!IsVisible)
        {
            Show();
            // Above the panels: one that was clicked (arranging) has come before it, and the tip mostly lies over the HUD.
            Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        }
        UpdateLayout(); // Place needs the new size
    }

    /// <summary>Beside the cursor, on the screen it is on (<see cref="TipPlacement"/>).</summary>
    public void Place(int x, int y)
    {
        _cursor = (x, y);
        if (_hwnd == IntPtr.Zero || !Win32.GetWindowRect(_hwnd, out var r)) return;
        var (w, h) = (r.Right - r.Left, r.Bottom - r.Top);
        var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(x, y)).WorkingArea;
        var (left, top) = TipPlacement.Beside(x, y, w, h, new PanelBox(area.X, area.Y, area.Width, area.Height));
        if (left != r.Left || top != r.Top)
            Win32.SetWindowPos(_hwnd, IntPtr.Zero, left, top, 0, 0,
                Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }
}
