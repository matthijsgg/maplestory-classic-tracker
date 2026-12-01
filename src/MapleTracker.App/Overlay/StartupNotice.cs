using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MapleTracker.App.Overlay;

/// <summary>
/// A short notice in the middle of the screen while the tracker starts, so it is clear that it is starting and
/// then running. Like the panels, it never takes focus from the game and clicks pass through it.
/// </summary>
internal sealed class StartupNotice : Window
{
    private static readonly Brush TitleBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xB9, 0x42));
    private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF8));
    private static readonly Brush HintBrush = new SolidColorBrush(Color.FromRgb(0xA9, 0xB1, 0xC2));

    private readonly TextBlock _title;
    private readonly TextBlock _detail;
    private readonly TextBlock _hint;
    private DispatcherTimer? _closeTimer;
    private bool _closing;

    public StartupNotice(bool hideFromCapture)
    {
        Title = "MapleTracker";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        IsHitTestVisible = false;

        var logo = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(20),
            Background = new SolidColorBrush(Color.FromRgb(0xF5, 0x8A, 0x1F)),
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = "M",
                FontSize = 22,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        _title = new TextBlock { Text = "MapleTracker is starting…", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = TitleBrush };
        _detail = new TextBlock { Text = "Loading settings and the screen reader", FontSize = 13, Foreground = TextBrush, Margin = new Thickness(0, 4, 0, 0) };
        _hint = new TextBlock { FontSize = 12, Foreground = HintBrush, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };

        var text = new StackPanel { MaxWidth = 420 };
        text.Children.Add(_title);
        text.Children.Add(_detail);
        text.Children.Add(_hint);
        foreach (var t in new[] { _detail, _hint }) t.TextWrapping = TextWrapping.Wrap;

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(logo);
        row.Children.Add(text);

        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x14, 0x16, 0x1E)),
            BorderBrush = TitleBrush,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 14, 22, 16),
            MinWidth = 340,
            Child = row,
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hideFromCapture) Win32.SetWindowDisplayAffinity(hwnd, Win32.WDA_EXCLUDEFROMCAPTURE);
            var ex = (long)Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
            ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_NOACTIVATE;
            Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, (IntPtr)ex);
        };
    }

    /// <summary>Startup finished: say so, and how to reach the tracker.</summary>
    public void ShowRunning(string arrangeKey, string resetKey, bool diagnostics)
    {
        _title.Text = "MapleTracker is running";
        _detail.Text = "Looking for the MapleStory window…";
        _hint.Text = "Right-click the orange \"M\" in the taskbar tray for settings and panels." +
                     (arrangeKey.StartsWith("Ctrl", StringComparison.Ordinal) ? $"\n{arrangeKey} moves the panels." : "") +
                     (resetKey.Length > 0 ? $"\n{resetKey} resets the session." : "") +
                     (diagnostics ? "\nDiagnostics are on: saving a log and screenshots on this PC." : "");
        _hint.Visibility = Visibility.Visible;
        CloseAfter(TimeSpan.FromSeconds(12)); // in case the game status never arrives
    }

    /// <summary>The first result of looking for the game. Fades out a few seconds later.</summary>
    public void ShowGameStatus(bool found, string detail)
    {
        if (_closing) return;
        _detail.Text = found
            ? "Found the game. The panels appear while MapleStory is in front."
            : $"{detail}. Start MapleStory (windowed), or pick its window in Settings → Game window.";
        CloseAfter(TimeSpan.FromSeconds(found ? 4 : 8));
    }

    /// <summary>A short message (e.g. "Session reset") that fades out after a moment.</summary>
    public void ShowMessage(string title, string detail)
    {
        _title.Text = title;
        _detail.Text = detail;
        _hint.Visibility = Visibility.Collapsed;
        CloseAfter(TimeSpan.FromSeconds(2.5));
    }

    public void ShowError(string message)
    {
        _title.Text = "MapleTracker could not start";
        _detail.Text = message;
    }

    private void CloseAfter(TimeSpan delay)
    {
        _closeTimer?.Stop();
        _closeTimer = new DispatcherTimer(delay, DispatcherPriority.Normal, (_, _) => FadeOut(), Dispatcher);
        _closeTimer.Start();
    }

    private void FadeOut()
    {
        _closeTimer?.Stop();
        if (_closing) return;
        _closing = true;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(400));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }
}
