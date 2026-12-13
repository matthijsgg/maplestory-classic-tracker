using System.Windows;
using System.Windows.Controls;
using MapleTracker.App.Overlay;
using MapleTracker.Core;
using MapleTracker.Core.Updates;

namespace MapleTracker.App;

/// <summary>
/// The Updates tab: which version this is, whether a newer one is out, the switch for looking automatically (applies at
/// once), "Check now", and what is sent. A new version is announced in <see cref="UpdateWindow"/>; nothing is downloaded.
/// </summary>
internal sealed partial class SettingsWindow
{
    private readonly TextBlock _updateStatus = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
    private readonly TextBlock _updateDetail = new() { Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly CheckBox _updateAuto = new() { Content = "Look for a new version at start and every 12 hours (applies at once)", Margin = new Thickness(0, 4, 0, 10) };
    private readonly Button _updateCheck = new() { Content = "Check now", Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _updateShow = new() { Content = "What's new…", Style = Theme.Style("AccentButton"), Margin = new Thickness(0, 0, 8, 0) };

    private UIElement UpdatesPage()
    {
        _updateAuto.Checked += (_, _) => { if (!_syncing) _host.Updates.SetCheckAutomatically(true); };
        _updateAuto.Unchecked += (_, _) => { if (!_syncing) _host.Updates.SetCheckAutomatically(false); };
        _updateCheck.Click += (_, _) =>
        {
            _updateDetail.Text = "Asking GitHub…";
            _host.CheckForUpdates();
        };
        _updateShow.Click += (_, _) => _host.OfferUpdate();
        var releases = new Button { Content = "All releases", Style = Theme.Style("QuietButton") };
        releases.Click += (_, _) => System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo(AppInfo.ProjectUrl + "/releases") { UseShellExecute = true });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_updateShow);
        buttons.Children.Add(_updateCheck);
        buttons.Children.Add(releases);
        var status = Card(null, null, _updateStatus, _updateDetail, _updateAuto, buttons);

        var how = Card("How updating works", null, Bullets(
            "when a new version is out, MapleTracker tells you: Open release page, Not now, or Skip this version",
            "MapleTracker never downloads or installs anything itself: exit MapleTracker, then download MapleTracker-win-Setup.exe " +
            "from the release page and run it; it installs the new version over this one",
            "your settings and data are in the data folder, not next to the exe, so they are kept"));
        var network = Card("What is sent", null, Bullets(
            $"one GET request to api.github.com for this project's newest release, with a User-Agent naming this program; no key and nothing about you",
            "at start and every 12 hours while it's ticked, and when you click Check now",
            "draft and pre-release versions are never offered"));

        UpdateUpdateControls();
        return Page("Updates", null, status, how, network);
    }

    /// <summary>A check finished, or a setting changed.</summary>
    public void UpdatesChanged() => UpdateUpdateControls();

    private void UpdateUpdateControls()
    {
        var client = _host.Updates;
        var latest = client.Latest;
        _updateStatus.Text =
            !client.CanCheck ? "Development build: updates are only looked for in a release."
            : latest is not null ? $"v{latest.Version} is out. You have v{AppInfo.Version}."
            : client.CheckedAt is not null ? $"You have v{AppInfo.Version}, the newest version."
            : $"You have v{AppInfo.Version}.";
        _updateStatus.Foreground = latest is not null ? Palette.Accent : Palette.Text;

        var detail = client.Problem
                     ?? (client.CheckedAt is { } at ? $"Last checked {Format.Ago(at)} at {at.ToLocalTime():HH:mm}." : "Not checked yet.");
        if (latest is not null && client.IsSkipped(latest)) detail += " You chose to skip this version.";
        _updateDetail.Text = detail;
        _updateDetail.Foreground = client.Problem is not null ? Palette.Bad : Palette.TextDim;

        _updateShow.Visibility = latest is not null ? Visibility.Visible : Visibility.Collapsed;
        _updateCheck.IsEnabled = client.CanCheck;
        _updateAuto.IsEnabled = client.CanCheck;
        var was = _syncing;
        _syncing = true;
        _updateAuto.IsChecked = client.CheckAutomatically;
        _syncing = was;
    }
}
