using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using MapleTracker.App.Overlay;
using MapleTracker.Core.Characters;
using MapleTracker.Core.Sharing.Pool;

namespace MapleTracker.App;

/// <summary>What sharing sends and doesn't, said the same way on the Sharing tab and in the one-time question.</summary>
internal static class SharingText
{
    public const string Licence = "CC BY 4.0";
    public static readonly Uri LicenceUrl = new("https://creativecommons.org/licenses/by/4.0/");

    public static readonly string[] Sent =
    [
        "per map and 10 minutes of play: kills per monster, the items and mesos picked up, solo or in a party, an EXP event",
        "per map you played: minutes, EXP, kills, mesos, the items' NPC value and what potions cost",
        "your class (Fighter, say) and your level as a band of 5 (35 means 35–39)",
        "the day (never the time), and the MapleTracker and game data versions",
        "a random id made for this, and a secret only this PC has, so only you can add to it or delete it",
    ];

    public static readonly string[] NotSent =
    [
        "your character's name or anyone else's, your guild, your world, your exact level or when you played",
        "your prices, your Cozy Markets key, your settings, screenshots or logs",
    ];

    public const string Use =
        "Everyone's counts are added up into drop rates per monster and the best maps to train at by level, for everyone to see.";

    /// <summary>"2 stretches left out: map not recognised." on a line of its own (a line break first), or empty.</summary>
    public static string LeftOut(PoolPreview preview) =>
        PoolSharing.LeftOut(preview.StretchesLeftOut, preview.MapsLeftOut) is { Length: > 0 } text ? $"\n{text}." : "";

    /// <summary>The bodies, indented, one after the other: what the preview box shows.</summary>
    public static string Preview(IReadOnlyList<byte[]> bodies)
    {
        if (bodies.Count == 1) return PoolUpload.PrettyOf(bodies[0]);
        var text = new StringBuilder();
        for (var i = 0; i < bodies.Count; i++)
        {
            if (i > 0) text.AppendLine().AppendLine();
            text.AppendLine($"// Upload {i + 1} of {bodies.Count}");
            text.Append(PoolUpload.PrettyOf(bodies[i]));
        }
        return text.ToString();
    }

    /// <summary>"Class: Fighter. One upload, 3.1 KB (624 bytes compressed, as sent)."</summary>
    public static string Size(IReadOnlyList<byte[]> bodies)
    {
        var raw = bodies.Sum(b => b.Length);
        var gzip = bodies.Sum(PoolUpload.GzipLengthOf);
        var count = bodies.Count == 1 ? "One upload" : $"{bodies.Count} uploads";
        return $"{Jobs(bodies)} {count}, {Kb(raw)} ({Kb(gzip)} compressed, as sent).".TrimStart();
    }

    /// <summary>The class the bodies go with ("job" in each), in words.</summary>
    public static string Jobs(IReadOnlyList<byte[]> bodies)
    {
        var jobs = bodies.Select(PoolUpload.JobOf).Distinct().Select(j => JobNames.NameOf(j) ?? "not known yet").ToList();
        return jobs.Count switch
        {
            0 => "",
            1 => $"Class: {jobs[0]}.",
            _ => $"Classes: {string.Join(", ", jobs)}.",
        };
    }

    private static string Kb(int bytes) => bytes < 1024 ? $"{bytes} bytes" : Format.Decimal(bytes / 1024.0) + " KB";

    /// <summary>A read-only box with the preview, in a fixed-width font.</summary>
    public static TextBox PreviewBox(double height) => new()
    {
        IsReadOnly = true,
        FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
        FontSize = 12,
        Height = height,
        TextWrapping = TextWrapping.NoWrap,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        AcceptsReturn = true,
    };

    /// <summary>"Shared under CC BY 4.0", linking to the licence (opened in the player's browser).</summary>
    public static TextBlock LicenceLine()
    {
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Palette.TextDim, Margin = new Thickness(0, 6, 0, 0) };
        line.Inlines.Add(new Run("The totals are published under "));
        var link = new Hyperlink(new Run(Licence)) { NavigateUri = LicenceUrl, Foreground = Palette.Accent };
        link.RequestNavigate += (_, e) => Process.Start(new ProcessStartInfo(LicenceUrl.AbsoluteUri) { UseShellExecute = true });
        line.Inlines.Add(link);
        line.Inlines.Add(new Run(": anyone may use them, with credit."));
        return line;
    }
}

/// <summary>
/// The Sharing tab: whether this PC shares its counts with other players (docs/shared-data/APP-CLIENT.md). Off by default.
/// While sharing isn't live (no server yet) the switch is disabled. Otherwise: the switch, what is waiting, the next upload
/// exactly as it will be sent, what is and isn't sent with the licence, and "Delete what I shared". Applies at once.
/// </summary>
internal sealed partial class SettingsWindow
{
    private readonly TextBlock _poolStatus = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly CheckBox _poolOn = new() { Content = "Share my counts with other players", Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _poolQueue = new() { Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _poolPreviewNote = new() { Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox _poolPreviewBox = SharingText.PreviewBox(320);
    private readonly Button _poolDelete = new() { Content = "Delete what I shared", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _poolDeleteNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private Border _poolPreviewCard = null!, _poolDeleteCard = null!;
    private readonly TextBlock _totalsStatus = new() { Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private Border _totalsCard = null!;
    private PoolPreview? _poolPreview; // what switching on queues: the preview shown
    private bool _poolDeleting;

    private UIElement SharingPage()
    {
        _poolOn.Checked += (_, _) => SetSharing(true);
        _poolOn.Unchecked += (_, _) => SetSharing(false);
        _poolDelete.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, "Delete everything this PC has shared? Sharing is switched off, and what is waiting here is deleted too.",
                    "Delete what I shared", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            _poolDeleting = true;
            UpdateSharingControls();
            var done = await System.Threading.Tasks.Task.Run(() => _host.Pool.DeleteSharedAsync());
            _poolDeleting = false;
            _poolDeleteNote.Text = done ? "✓ Deleted. If you share again, it starts with a new id." : _host.Pool.Problem ?? "Not deleted. Try again later.";
            _poolDeleteNote.Foreground = done ? Palette.Good : Palette.Bad;
            _poolDeleteNote.Visibility = Visibility.Visible;
            SharingChanged();
        };

        var top = Card(null, null, _poolStatus, _poolOn, _poolQueue);
        _poolPreviewCard = Card("Next upload",
            "Exactly what will be sent, byte for byte, only laid out to read. Each upload is sent once, compressed, after a session is saved.",
            _poolPreviewNote, _poolPreviewBox);
        _poolDeleteCard = Card("Delete what I shared", null,
            Hint("Asks the server to delete everything this PC sent. Totals already published are made again without it the next day."),
            _poolDelete, _poolDeleteNote);
        _totalsCard = Card("Everyone's totals", null,
            Hint("Drop rates per monster and EXP/h per map from everyone who shares, shown beside yours on the Maps tab. Downloaded at most " +
                 "once a day, whether you share or not: switching sharing off stops your uploads only. A download sends nothing about you."),
            _totalsStatus);
        var sent = Card("What is sent", null, Bullets(SharingText.Sent));
        var notSent = Card("What is never sent", null, Bullets(SharingText.NotSent), SharingText.LicenceLine());

        var page = Page("Sharing", SharingText.Use, top, _totalsCard, _poolPreviewCard, Details("What is and isn't sent, and the licence", sent, notSent), _poolDeleteCard);
        Scrolling.Nest(page, _poolPreviewBox);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) SharingChanged();
        };
        _tabs.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource == _tabs && SelectedTab == "Sharing") SharingChanged();
        };
        UpdateSharingControls();
        return page;
    }

    /// <summary>Sharing changed (sent, switched, a session saved): show it again. Builds the preview only while the tab is open.</summary>
    public void SharingChanged()
    {
        if (SelectedTab == "Sharing") ShowSharingPreview();
        UpdateSharingControls();
    }

    /// <summary>Everyone's totals were downloaded or checked: show them on the Maps tab and say so here.</summary>
    public void SharedTotalsChanged()
    {
        ShowTotalsStatus();
        ShowDropRates();
        if (_live is { } live && SelectedTab == "Maps") RefreshMaps(live, force: true);
    }

    private void ShowTotalsStatus()
    {
        var shared = _host.Shared;
        _totalsCard.Visibility = shared.Available ? Visibility.Visible : Visibility.Collapsed;
        if (!shared.Available) return;
        var made = new[] { shared.DropRates?.GeneratedAt, shared.Training?.GeneratedAt }.OfType<DateTimeOffset>().ToList();
        var status = made.Count == 0 ? "Not downloaded yet."
            : $"Totals made {made.Min().ToLocalTime().ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)}" +
              (shared.CheckedAt is { } at ? $", last checked {When(at)}." : ".");
        if (shared.Problem is { } problem) status += " " + problem;
        _totalsStatus.Text = status;
        _totalsStatus.Foreground = shared.Problem is null ? Palette.TextDim : Palette.Warn;
    }

    private void SetSharing(bool on)
    {
        if (_syncing) return;
        var pool = _host.Pool;
        if (on)
        {
            pool.Enable(_poolPreview ?? pool.Preview(_host.History().Sessions));
            _host.ShareNow();
        }
        else pool.Disable();
        SharingChanged();
    }

    private void ShowSharingPreview()
    {
        var pool = _host.Pool;
        if (pool.Status == PoolStatus.Unavailable) return;
        List<byte[]> bodies;
        if (pool.IsOn)
        {
            _poolPreview = null;
            bodies = pool.Queue.Items().Select(i => pool.Queue.Body(i.Name)).OfType<byte[]>().ToList();
            _poolPreviewNote.Text = bodies.Count == 0
                ? "Nothing is waiting. Your next session is sent after it's saved (when you reset it, or at the next start after you exit)."
                : SharingText.Size(bodies);
        }
        else
        {
            _poolPreview = pool.Preview(_host.History().Sessions);
            bodies = _poolPreview.Uploads.Select(u => u.Body).ToList();
            _poolPreviewNote.Text = (_poolPreview.WaitingForGameData
                ? "The game data is still loading; what your last session would send shows once it has. Switched on, it is sent then."
                : bodies.Count == 0
                ? "Your last session has nothing to send (or was already sent). Switched on, your next session is sent after it's saved."
                : "Switching on sends your last session, as below.\n" + SharingText.Size(bodies)) + SharingText.LeftOut(_poolPreview);
        }
        var text = bodies.Count == 0 ? "" : SharingText.Preview(bodies);
        if (_poolPreviewBox.Text != text) _poolPreviewBox.Text = text;
        _poolPreviewBox.Visibility = bodies.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateSharingControls()
    {
        var pool = _host.Pool;
        var live = pool.Status != PoolStatus.Unavailable;
        var waiting = live ? pool.Queue.Items() : [];
        (_poolStatus.Text, _poolStatus.Foreground) = pool.Status switch
        {
            PoolStatus.Unavailable => ("Sharing isn't live yet. Nothing is sent.", Palette.TextDim),
            PoolStatus.Off => ("Off: nothing is sent.", Palette.TextDim),
            _ when pool.Problem is { } problem => (problem, Palette.Warn),
            _ => ($"On: your counts go to {pool.Host} after each session.", Palette.Good),
        };
        _poolQueue.Text = !pool.IsOn ? ""
            : waiting.Count == 0 ? (pool.LastSent is { } at ? $"Everything is sent (last {When(at)})." : "Nothing is waiting.")
            : $"{waiting.Count} {(waiting.Count == 1 ? "upload is" : "uploads are")} waiting" +
              (waiting.Min(w => w.NextAttempt) is var next && next > DateTimeOffset.UtcNow ? $", next try {When(next)}." : ".");
        _poolQueue.Visibility = _poolQueue.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _poolPreviewCard.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        _poolDeleteCard.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        _poolDelete.IsEnabled = live && !_poolDeleting;
        ShowTotalsStatus();

        var was = _syncing;
        _syncing = true;
        _poolOn.IsEnabled = live;
        _poolOn.IsChecked = pool.IsOn;
        _syncing = was;
    }
}
