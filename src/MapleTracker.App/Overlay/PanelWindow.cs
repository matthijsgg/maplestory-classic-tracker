using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace MapleTracker.App.Overlay;

/// <summary>
/// One overlay panel. Normally click-through, never focused, and hidden from screen capture. The whole panel,
/// text included, is drawn at the overlay opacity (see <see cref="OverlayWindows"/> for why), so it uses solid
/// colours only: a coloured dot and title per section, quiet labels, bright values.
/// </summary>
internal sealed class PanelWindow : Window
{
    private readonly Border _border;
    private readonly Grid _rows = new();
    private readonly ContentControl _header = new();
    private readonly TextBlock _dragHint;
    private readonly Border _rule;
    private readonly SolidColorBrush _accent;
    private readonly string _title;
    private IReadOnlyList<StatRow> _lastRows = [];
    private double _fontSize;
    private double _opacity;
    private IntPtr _hwnd;
    private bool _editMode;

    public PanelWindow(string id, string title, double fontSize, double opacity, bool hideFromCapture = true)
    {
        Id = id;
        _title = title;
        _accent = Palette.SectionAccent(id);
        Title = $"MapleTracker {title}";
        WindowStyle = WindowStyle.None;
        Background = new SolidColorBrush(OverlayWindows.KeyColor); // see-through around the rounded corners
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display); // crisper small text over the game

        _dragHint = new TextBlock
        {
            Text = "drag to move",
            Foreground = Palette.TextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        var head = new DockPanel();
        DockPanel.SetDock(_dragHint, Dock.Right);
        head.Children.Add(_dragHint);
        head.Children.Add(_header);

        _rule = new Border { Height = 1, Background = Palette.PanelLine };

        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(_rule);
        stack.Children.Add(_rows);

        _border = new Border
        {
            Background = Palette.PanelBack,
            BorderBrush = Palette.PanelLine,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(8),
            Child = stack,
        };
        Content = _border;
        SetAppearance(fontSize, opacity);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            // Keep the overlay out of every screen capture, including our own reader's.
            OverlayWindows.Prepare(this, _hwnd, _opacity, hideFromCapture);
            ApplyStyles();
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (!_editMode || e.ButtonState != MouseButtonState.Pressed) return;
            DragMove();
            Moved?.Invoke(this);
        };
    }

    public string Id { get; }

    public event Action<PanelWindow>? Moved;

    public void SetRows(IReadOnlyList<StatRow> rows)
    {
        _lastRows = rows;
        StatRowsView.Fill(_rows, rows, _fontSize, _accent);
    }

    /// <summary>Text size and opacity from the settings; applied right away.</summary>
    public void SetAppearance(double fontSize, double opacity)
    {
        _fontSize = Math.Clamp(fontSize, 10, 18);
        _opacity = Math.Clamp(opacity, 0.2, 1);
        FontSize = _fontSize;
        _header.Content = Theme.SectionHeader(_title, _accent, _fontSize);
        _dragHint.FontSize = _fontSize * 0.78;
        _rule.Margin = new Thickness(0, _fontSize * 0.4, 0, _fontSize * 0.45);
        _border.Padding = new Thickness(_fontSize * 0.95, _fontSize * 0.65, _fontSize * 1.05, _fontSize * 0.75);
        _border.MinWidth = _fontSize * 15;
        _border.MaxWidth = _fontSize * 28;
        if (_hwnd != IntPtr.Zero) OverlayWindows.SetOpacity(_hwnd, _opacity);
        SetRows(_lastRows);
    }

    public void SetEditMode(bool on)
    {
        _editMode = on;
        _border.BorderBrush = on ? _accent : Palette.PanelLine;
        _dragHint.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Cursor = on ? Cursors.SizeAll : null;
        ApplyStyles();
    }

    public void MoveTo(int x, int y)
    {
        if (_hwnd != IntPtr.Zero)
            Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    public (int X, int Y)? ScreenPosition =>
        _hwnd != IntPtr.Zero && Win32.GetWindowRect(_hwnd, out var r) ? (r.Left, r.Top) : null;

    /// <summary>Click-through and never activated, except in edit mode where it can be dragged.</summary>
    private void ApplyStyles()
    {
        if (_hwnd == IntPtr.Zero) return;
        var ex = (long)Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE);
        ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW;
        if (_editMode) ex &= ~(Win32.WS_EX_TRANSPARENT | Win32.WS_EX_NOACTIVATE);
        else ex |= Win32.WS_EX_TRANSPARENT | Win32.WS_EX_NOACTIVATE;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, (IntPtr)ex);
    }
}
