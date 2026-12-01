using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace MapleTracker.App.Overlay;

/// <summary>One overlay panel. Normally click-through, never focused, and hidden from screen capture.</summary>
internal sealed class PanelWindow : Window
{
    private static readonly Brush LabelBrush = new SolidColorBrush(Color.FromRgb(0xA9, 0xB1, 0xC2));
    private static readonly Brush ValueBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF8));
    private static readonly Brush TitleBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xB9, 0x42));
    private static readonly Brush EditBorderBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xB9, 0x42));

    private readonly Border _border;
    private readonly Grid _rows;
    private readonly double _fontSize;
    private IntPtr _hwnd;
    private bool _editMode;

    public PanelWindow(string id, string title, double fontSize, double opacity, bool hideFromCapture = true)
    {
        Id = id;
        _fontSize = fontSize;
        Title = $"MapleTracker {title}";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = fontSize;

        _rows = new Grid();
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            Foreground = TitleBrush,
            FontWeight = FontWeights.SemiBold,
            FontSize = fontSize * 0.8,
            Margin = new Thickness(0, 0, 0, 2),
        });
        stack.Children.Add(_rows);

        _border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb((byte)(Math.Clamp(opacity, 0.2, 1) * 255), 0x14, 0x16, 0x1E)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5, 10, 6),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Brushes.Transparent,
            Child = stack,
            MinWidth = 150,
        };
        Content = _border;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            // Keep the overlay out of every screen capture, including our own reader's.
            if (hideFromCapture) Win32.SetWindowDisplayAffinity(_hwnd, Win32.WDA_EXCLUDEFROMCAPTURE);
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

    public void SetRows(IReadOnlyList<(string Label, string Value)> rows)
    {
        _rows.Children.Clear();
        _rows.RowDefinitions.Clear();
        for (var i = 0; i < rows.Count; i++)
        {
            _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var (label, value) = rows[i];
            var l = new TextBlock { Text = label, Foreground = LabelBrush, Margin = new Thickness(0, 0, 10, 0) };
            var v = new TextBlock { Text = value, Foreground = ValueBrush, FontWeight = FontWeights.SemiBold };
            Grid.SetRow(l, i);
            Grid.SetRow(v, i);
            Grid.SetColumn(v, 1);
            if (label.Length == 0) Grid.SetColumnSpan(v, 2);
            if (label.Length > 0) _rows.Children.Add(l);
            _rows.Children.Add(v);
        }
    }

    public void SetEditMode(bool on)
    {
        _editMode = on;
        _border.BorderBrush = on ? EditBorderBrush : Brushes.Transparent;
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
