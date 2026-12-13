using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MapleTracker.Core;
using MapleTracker.Core.Updates;
using Velopack;

namespace MapleTracker.App;

/// <summary>
/// "A new version is out": what's new, and what to do about it.
/// <list type="bullet">
/// <item>Installed with the installer: <b>Update now</b> (downloads the update, closes MapleTracker, installs it and opens
/// the new version), <b>When I close MapleTracker</b> (downloads it now, installs it when MapleTracker exits), <b>Not now</b>,
/// <b>Skip this version</b>. The download shows its progress and can be cancelled; if it fails, nothing changes.</item>
/// <item>Not installed (a development build, an old single exe, a release from before the installer): <b>Open release page</b>,
/// Not now, Skip this version, as before.</item>
/// </list>
/// The download goes through <see cref="GitHubReleaseSource"/>, so through the program's one network gate.
/// </summary>
internal sealed class UpdateWindow : Window
{
    private readonly UpdateClient _client;
    private readonly ReleaseInfo _release;
    private readonly Func<bool> _exitNow;
    private readonly UpdateManager? _manager;
    private CancellationTokenSource? _download;

    private readonly TextBlock _intro = new() { Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 12, 0, 12) };
    private readonly StackPanel _progress = new() { Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed };
    private readonly ScaleTransform _barFill = new(0, 1);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _restartNote = new() { Foreground = Palette.TextMuted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };

    private readonly Button _updateNow = new() { Content = "Update now", Style = Theme.Style("AccentButton"), MinWidth = 120, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
    private readonly Button _onClose = new() { Content = "When I close MapleTracker", Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _open = new() { Content = "Open release page", Style = Theme.Style("AccentButton"), MinWidth = 150, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _later = new() { Content = "Not now", MinWidth = 96, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
    private readonly Button _cancel = new() { Content = "Cancel", MinWidth = 96, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _done = new() { Content = "OK", Style = Theme.Style("AccentButton"), MinWidth = 96, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _skip = new() { Content = "Skip this version", Style = Theme.Style("QuietButton") };

    /// <param name="exitNow">Exits MapleTracker the usual way (saving the session and settings); false if the player cancelled.</param>
    public UpdateWindow(UpdateClient client, ReleaseInfo release, Func<bool> exitNow)
    {
        _client = client;
        _release = release;
        _exitNow = exitNow;
        _manager = release.CanInstall ? InstalledManager(client, release) : null;

        Title = "MapleTracker update";
        Icon = Theme.AppIcon;
        Width = 580;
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
        stack.Children.Add(_intro);

        if (!string.IsNullOrWhiteSpace(release.Notes))
        {
            stack.Children.Add(new TextBlock { Text = "What's new", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
            stack.Children.Add(new TextBox
            {
                Text = release.Notes.Replace("\r\n", "\n").Trim(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Foreground = Palette.TextDim,
            });
        }

        var bar = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Palette.Input, ClipToBounds = true };
        bar.Child = new Border { Background = Palette.Accent, CornerRadius = new CornerRadius(3), RenderTransform = _barFill };
        _progress.Children.Add(bar);
        _progress.Children.Add(_status);
        stack.Children.Add(_progress);
        stack.Children.Add(_restartNote);

        var buttons = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
        DockPanel.SetDock(_skip, Dock.Right);
        foreach (var b in new[] { _updateNow, _onClose, _open, _done, _later, _cancel, _skip }) buttons.Children.Add(b);
        stack.Children.Add(buttons);
        Content = stack;

        _updateNow.Click += (_, _) => _ = UpdateAsync(now: true);
        _onClose.Click += (_, _) => _ = UpdateAsync(now: false);
        _open.Click += (_, _) => OpenReleasePage();
        _later.Click += (_, _) => Close();
        _done.Click += (_, _) => Close();
        _cancel.Click += (_, _) => _download?.Cancel();
        _skip.Click += (_, _) =>
        {
            _client.Skip(_release);
            Close();
        };
        Closed += (_, _) => _download?.Cancel();

        if (_client.InstallsOnExit == release.Version) ShowReady();
        else ShowOffer();
    }

    /// <summary>Velopack's updater for this copy, or null when it wasn't installed with the installer.</summary>
    private static UpdateManager? InstalledManager(UpdateClient client, ReleaseInfo release)
    {
        try
        {
            var manager = new UpdateManager(new GitHubReleaseSource(client, release));
            return manager.IsInstalled ? manager : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void ShowOffer(string? problem = null)
    {
        _intro.Text = _manager is not null
            ? $"You have v{AppInfo.Version}. Update now, or let it install when you close MapleTracker. Your settings, prices, goals " +
              "and history are kept in the data folder and stay as they are."
            : $"You have v{AppInfo.Version}. Exit MapleTracker, then download MapleTracker-win-Setup.exe from the release page and " +
              "run it: from then on, MapleTracker updates itself. Your settings, prices, goals and history are kept in the data " +
              "folder and stay as they are.";
        _restartNote.Text = _manager is not null
            ? $"Update now closes MapleTracker and opens v{_release.Version} a few seconds later. This session is saved to History, " +
              "and a new one starts."
            : "";
        _restartNote.Visibility = _manager is not null ? Visibility.Visible : Visibility.Collapsed;

        _progress.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        _barFill.ScaleX = 0;
        _status.Text = problem is null ? "" : $"Couldn't update: {problem} Nothing was changed.";
        _status.Foreground = Palette.Bad;

        Show(_manager is not null ? [_updateNow, _onClose, _later, _skip] : [_open, _later, _skip]);
        if (problem is not null && _manager is not null) _open.Visibility = Visibility.Visible; // the way that always works
        _updateNow.Content = problem is null ? "Update now" : "Try again";
        _open.Style = Theme.Style(_manager is not null ? "QuietButton" : "AccentButton");
    }

    private void ShowDownloading()
    {
        _progress.Visibility = Visibility.Visible;
        _status.Foreground = Palette.TextDim;
        _status.Text = $"Downloading v{_release.Version}…";
        _barFill.ScaleX = 0;
        Show([_cancel]);
    }

    private void ShowReady(string? why = null)
    {
        _intro.Text = $"You have v{AppInfo.Version}. v{_release.Version} is downloaded.";
        _progress.Visibility = Visibility.Visible;
        _barFill.ScaleX = 1;
        _status.Foreground = Palette.Good;
        _status.Text = (why is null ? "" : why + " ") +
                       $"v{_release.Version} installs when you close MapleTracker; the next time you start it, it's the new version.";
        _restartNote.Visibility = Visibility.Collapsed;
        Show([_done]);
    }

    private void Show(Button[] visible)
    {
        foreach (var b in new[] { _updateNow, _onClose, _open, _done, _later, _cancel, _skip })
            b.Visibility = Array.IndexOf(visible, b) >= 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Downloads the update (a delta when there is one), then installs it now (closing MapleTracker) or when it exits.</summary>
    private async Task UpdateAsync(bool now)
    {
        if (_manager is null || _download is not null) return;
        var manager = _manager;
        _download = new CancellationTokenSource();
        var ct = _download.Token;
        ShowDownloading();
        try
        {
            var info = await Task.Run(manager.CheckForUpdatesAsync, ct)
                       ?? throw new UpdateDownloadException($"v{_release.Version} isn't newer than this version.");
            await Task.Run(() => manager.DownloadUpdatesAsync(info, p => Dispatcher.BeginInvoke(() => ShowProgress(p)), ct), ct);
            ct.ThrowIfCancellationRequested();

            if (now && _exitNow())
            {
                // MapleTracker is on its way out (it saves first); the installer waits for it to exit, then opens the new version.
                manager.WaitExitThenApplyUpdates(info.TargetFullRelease, silent: true, restart: true);
                return;
            }
            manager.WaitExitThenApplyUpdates(info.TargetFullRelease, silent: true, restart: false);
            _client.MarkInstallsOnExit(_release.Version);
            ShowReady(now ? "MapleTracker didn't close." : null);
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded) ShowOffer();
        }
        catch (Exception ex)
        {
            if (IsLoaded) ShowOffer(ex is UpdateDownloadException ? ex.Message : $"{ex.Message}.".Replace("..", "."));
        }
        finally
        {
            _download?.Dispose();
            _download = null;
        }
    }

    private void ShowProgress(int percent)
    {
        if (_download is null) return;
        _barFill.ScaleX = Math.Clamp(percent, 0, 100) / 100.0;
        _status.Text = $"Downloading v{_release.Version}… {percent}%";
    }

    private void OpenReleasePage()
    {
        Process.Start(new ProcessStartInfo(_release.Page.AbsoluteUri) { UseShellExecute = true });
        Close();
    }
}
