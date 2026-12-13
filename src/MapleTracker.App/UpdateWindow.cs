using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MapleTracker.Core;
using MapleTracker.Core.Updates;

namespace MapleTracker.App;

/// <summary>
/// "A new version is out": what's new, and Open release page / Not now / Skip this version. MapleTracker never downloads
/// or installs anything itself: the release page opens in the player's browser, and they download it from there.
/// </summary>
internal sealed class UpdateWindow : Window
{
    private readonly UpdateClient _client;
    private readonly ReleaseInfo _release;
    private readonly Button _open = new() { Content = "Open release page", Style = Theme.Style("AccentButton"), MinWidth = 150, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
    private readonly Button _later = new() { Content = "Not now", MinWidth = 96, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
    private readonly Button _skip = new() { Content = "Skip this version", Style = Theme.Style("QuietButton") };

    public UpdateWindow(UpdateClient client, ReleaseInfo release)
    {
        _client = client;
        _release = release;

        Title = "MapleTracker update";
        Icon = Theme.AppIcon;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Window;
        Foreground = Palette.Text;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        UseLayoutRounding = true;
        SourceInitialized += (_, _) => Theme.UseDarkTitleBar(this);

        var stack = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(Theme.Logo(30));
        head.Children.Add(new TextBlock
        {
            Text = $"MapleTracker v{release.Version} is out", FontSize = 18, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        });
        stack.Children.Add(head);
        stack.Children.Add(new TextBlock
        {
            Text = $"You have v{AppInfo.Version}. Exit MapleTracker, then download MapleTracker-win-Setup.exe from the release page and run it: " +
                   "it installs the new version over this one. (Using the portable zip? Download the new MapleTracker-win-Portable.zip instead.) " +
                   "Your settings, prices, goals and history are kept in the data folder and stay as they are.",
            Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 12, 0, 12),
        });

        if (!string.IsNullOrWhiteSpace(release.Notes))
        {
            stack.Children.Add(new TextBlock { Text = "What's new", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
            stack.Children.Add(new TextBox
            {
                Text = release.Notes.Replace("\r\n", "\n").Trim(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Foreground = Palette.TextDim,
            });
        }

        var buttons = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
        DockPanel.SetDock(_skip, Dock.Right);
        buttons.Children.Add(_open);
        buttons.Children.Add(_later);
        buttons.Children.Add(_skip);
        stack.Children.Add(buttons);
        Content = stack;

        _open.Click += (_, _) => OpenReleasePage();
        _later.Click += (_, _) => Close();
        _skip.Click += (_, _) =>
        {
            _client.Skip(_release);
            Close();
        };
    }

    private void OpenReleasePage()
    {
        Process.Start(new ProcessStartInfo(_release.Page.AbsoluteUri) { UseShellExecute = true });
        Close();
    }
}
