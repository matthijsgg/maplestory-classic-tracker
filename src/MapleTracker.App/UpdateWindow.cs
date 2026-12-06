using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MapleTracker.Core;
using MapleTracker.Core.Updates;

namespace MapleTracker.App;

/// <summary>
/// "A new version is out": what's new, and Update and restart / Not now / Skip this version. Updating downloads the
/// release here (with progress, and it can be cancelled), checks it, and puts the new MapleTracker.exe next to the
/// running one as MapleTracker.exe.new. <see cref="ReadyExe"/> is then set and the window closes; the app swaps it in
/// and restarts (<see cref="TrackerApp"/>).
/// </summary>
internal sealed class UpdateWindow : Window
{
    private readonly UpdateClient _client;
    private readonly ReleaseInfo _release;
    private readonly string? _exe;
    private readonly Button _update = new() { Style = Theme.Style("AccentButton"), MinWidth = 150, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
    private readonly Button _later = new() { Content = "Not now", MinWidth = 96, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
    private readonly Button _skip = new() { Content = "Skip this version", Style = Theme.Style("QuietButton") };
    private readonly ProgressBar _progress = new()
    {
        Height = 6, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 12, 0, 0),
        Foreground = Palette.Accent, Background = Palette.Input, BorderThickness = new Thickness(0),
    };
    private readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private CancellationTokenSource? _download;

    /// <param name="exe">The running MapleTracker.exe when it can replace itself; null when it can't (then the button opens the release page).</param>
    public UpdateWindow(UpdateClient client, ReleaseInfo release, string? exe)
    {
        _client = client;
        _release = release;
        _exe = exe;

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
            Text = exe is not null
                ? $"You have v{AppInfo.Version}. MapleTracker downloads the new version from GitHub (about {Math.Max(1, release.AssetSize / 1024 / 1024)} MB), " +
                  "checks it, and restarts itself. Your settings, prices, goals and history stay as they are; the session so far is saved."
                : $"You have v{AppInfo.Version}. This copy of MapleTracker can't replace itself (it isn't the single MapleTracker.exe from a " +
                  "release): download the new version from its release page.",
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

        stack.Children.Add(_progress);
        stack.Children.Add(_state);

        var buttons = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
        DockPanel.SetDock(_skip, Dock.Right);
        buttons.Children.Add(_update);
        buttons.Children.Add(_later);
        buttons.Children.Add(_skip);
        stack.Children.Add(buttons);
        Content = stack;

        _update.Content = exe is not null ? "Update and restart" : "Open release page";
        _update.Click += async (_, _) =>
        {
            if (_exe is null) OpenReleasePage();
            else await DownloadAsync();
        };
        _later.Click += (_, _) => Close();
        _skip.Click += (_, _) =>
        {
            _client.Skip(_release);
            Close();
        };
    }

    /// <summary>The new MapleTracker.exe, downloaded and checked, ready to be swapped in; null when the player didn't update.</summary>
    public string? ReadyExe { get; private set; }

    private async System.Threading.Tasks.Task DownloadAsync()
    {
        var destination = ExeSwap.NewPath(_exe!);
        _download = new CancellationTokenSource();
        _update.IsEnabled = false;
        _skip.IsEnabled = false;
        _later.Content = "Cancel";
        _progress.Value = 0;
        _progress.Visibility = Visibility.Visible;
        ShowState("Downloading…", Palette.TextDim);
        var progress = new Progress<double>(p =>
        {
            _progress.Value = p;
            ShowState($"Downloading… {p:P0}", Palette.TextDim);
        });
        try
        {
            await System.Threading.Tasks.Task.Run(() => _client.DownloadAsync(_release, destination, progress, _download.Token));
            ShowState("Downloaded. Restarting…", Palette.Good);
            ReadyExe = destination;
            Close();
        }
        catch (OperationCanceledException)
        {
            // Cancelled: closing the window did it.
        }
        catch (UpdateException ex)
        {
            ShowState(ex.Message, Palette.Bad);
            _progress.Visibility = Visibility.Collapsed;
            _update.Content = "Try again";
            _update.IsEnabled = true;
            _skip.IsEnabled = true;
            _later.Content = "Not now";
        }
        finally
        {
            _download?.Dispose();
            _download = null;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _download?.Cancel();
        base.OnClosing(e);
    }

    private void ShowState(string text, Brush brush)
    {
        _state.Text = text;
        _state.Foreground = brush;
        _state.Visibility = Visibility.Visible;
    }

    private void OpenReleasePage()
    {
        Process.Start(new ProcessStartInfo(_release.Page.AbsoluteUri) { UseShellExecute = true });
        Close();
    }

    /// <summary>
    /// The running MapleTracker.exe when it can replace itself: a release's single-file exe. Not when run with
    /// <c>dotnet run</c>, nor the smaller build that needs .NET installed (it has MapleTracker.dll next to it).
    /// </summary>
    public static string? SelfUpdatableExe()
    {
        var exe = Environment.ProcessPath;
        if (exe is null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return null;
        var dir = Path.GetDirectoryName(exe);
        return dir is null || File.Exists(Path.Combine(dir, "MapleTracker.dll")) ? null : exe;
    }
}
