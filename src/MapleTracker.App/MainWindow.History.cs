using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MapleTracker.App.Overlay;
using MapleTracker.Core.Party;
using MapleTracker.Core.Sharing;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App;

/// <summary>
/// The History tab: one bar per day or per session (<see cref="HistoryChart"/>), drawn with plain shapes on a
/// canvas. The running session is the last bar, lighter, and grows live. Clicking a session's bar shows its details.
/// </summary>
internal sealed partial class SettingsWindow
{
    private readonly Segmented<bool> _histBySession = new((false, "By day"), (true, "By session"));
    private readonly Segmented<HistoryMetric> _histMetric = new(
        (HistoryMetric.ExpGained, "EXP"), (HistoryMetric.ExpPerHour, "EXP/h"), (HistoryMetric.MesosPickedUp, "Mesos"),
        (HistoryMetric.MesosPerHour, "Mesos/h"), (HistoryMetric.Profit, "Profit"), (HistoryMetric.PlayTime, "Play time"),
        (HistoryMetric.LevelsGained, "Levels"));
    private readonly Segmented<int> _histDays = new((7, "7 days"), (30, "30 days"), (90, "90 days"), (0, "All"));
    private readonly Canvas _histCanvas = new() { Height = 240, ClipToBounds = true, Background = Brushes.Transparent };
    private readonly TextBlock _histTotal = new() { Foreground = Palette.TextDim, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _histDetail = new();
    // Next to the details, not in them: those are rebuilt every few seconds, which would lose a click.
    private readonly Button _histShare = new() { Content = "Share picture…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
    private SessionPictureWindow? _pictureWindow;
    private readonly Border _histDetailCard = new() { Visibility = Visibility.Collapsed };
    private IReadOnlyList<HistoryBar> _histBars = [];
    private SessionRecord? _histSelected;
    private DateTime _historyShownAt = DateTime.MinValue;

    private UIElement HistoryPage()
    {
        var h = _settings.History;
        _histBySession.Value = h.BySession;
        _histMetric.Value = h.Metric;
        _histDays.Value = h.Days is 7 or 30 or 90 ? h.Days : 0;
        void Changed()
        {
            h.BySession = _histBySession.Value;
            h.Metric = _histMetric.Value;
            h.Days = _histDays.Value;
            _host.Save();
            _histSelected = null;
            if (_live is { } live) RefreshHistory(live, force: true);
        }
        _histBySession.Changed += _ => Changed();
        _histMetric.Changed += _ => Changed();
        _histDays.Changed += _ => Changed();
        _histCanvas.SizeChanged += (_, _) => DrawHistory();

        var choices = Card(null, null, Row("Show", _histMetric), Row("Group", _histBySession), Row("Range", _histDays));
        var chart = Card(null, null, _histTotal, _histCanvas);
        _histDetailCard.Child = CardContent(null, null, _histDetail, _histShare);
        _histShare.ToolTip = ShareTip;
        _histShare.Click += (_, _) =>
        {
            if (_histSelected is { } s) SharePicture(new PictureSession(s));
        };
        StyleCard(_histDetailCard);
        return Page("History", "Hover over a bar for the details; by session, click one to see its maps and drops. Per-hour bars need 5 minutes of play.",
            choices, chart, _histDetailCard);
    }

    /// <summary>Rebuilds the bars every 5 seconds (the running session grows), or at once after a change.</summary>
    private void RefreshHistory(LiveView v, bool force)
    {
        if (!force && DateTime.UtcNow - _historyShownAt < TimeSpan.FromSeconds(5)) return;
        _historyShownAt = DateTime.UtcNow;
        var h = _settings.History;
        var current = v.Snapshot.PlayTime > TimeSpan.Zero ? SessionRecord.From(v.SessionStarted, v.Snapshot, party: v.Party, character: v.Character) : null;
        _histBars = HistoryChart.Build(_host.History().Sessions, current, h.BySession, h.Metric, h.Days, v.Snapshot.At, TimeZoneInfo.Local);
        var all = _histBars.SelectMany(b => b.Sessions).Distinct().ToList();
        var total = HistoryChart.Value(all, h.Metric);
        _histTotal.Text = h.Metric is HistoryMetric.ExpPerHour or HistoryMetric.MesosPerHour
            ? $"Over the range: {Approx(h.Metric, all)}{MetricText(h.Metric, total)} · {all.Count} session{(all.Count == 1 ? "" : "s")}"
            : $"Total: {Approx(h.Metric, all)}{MetricText(h.Metric, total)} · {all.Count} session{(all.Count == 1 ? "" : "s")}";
        DrawHistory();
        ShowHistoryDetail();
    }

    private void DrawHistory()
    {
        _histCanvas.Children.Clear();
        var (w, height) = (_histCanvas.ActualWidth, _histCanvas.ActualHeight);
        if (w <= 0 || _histBars.Count == 0) return;
        const double top = 18, bottom = 20;
        var plot = height - top - bottom;
        var metric = _settings.History.Metric;
        var lo = Math.Min(0, _histBars.Min(b => b.Value));
        var hi = Math.Max(0, _histBars.Max(b => b.Value));
        if (hi - lo <= 0) hi = lo + 1;
        double Y(double value) => top + (hi - value) / (hi - lo) * plot;

        // The highest value and the zero line.
        _histCanvas.Children.Add(Text(MetricText(metric, hi), 0, 0, Palette.TextMuted));
        var zero = new Line { X1 = 0, X2 = w, Y1 = Y(0), Y2 = Y(0), Stroke = Palette.Line, StrokeThickness = 1 };
        _histCanvas.Children.Add(zero);

        var slot = w / _histBars.Count;
        var gap = Math.Min(4, slot * 0.2);
        var accent = Palette.SectionAccent(metric switch
        {
            HistoryMetric.ExpGained or HistoryMetric.ExpPerHour or HistoryMetric.LevelsGained => "exp",
            HistoryMetric.MesosPickedUp or HistoryMetric.MesosPerHour => "mesos",
            HistoryMetric.Profit => "profit",
            _ => "timers",
        });
        for (var i = 0; i < _histBars.Count; i++)
        {
            var bar = _histBars[i];
            var y0 = Y(Math.Max(0, bar.Value));
            var y1 = Y(Math.Min(0, bar.Value));
            var rect = new Rectangle
            {
                Width = Math.Max(1, slot - gap),
                Height = Math.Max(bar.Value == 0 ? 0 : 1.5, y1 - y0),
                Fill = bar.Value < 0 ? Palette.Bad : accent,
                Opacity = bar.IsCurrent ? 0.45 : 1,
                RadiusX = 2,
                RadiusY = 2,
                Cursor = _settings.History.BySession ? System.Windows.Input.Cursors.Hand : null,
            };
            Canvas.SetLeft(rect, i * slot + gap / 2);
            Canvas.SetTop(rect, y0);
            // A wide, invisible hit area, so short and empty bars have a tooltip too.
            var hit = new Rectangle { Width = slot, Height = plot, Fill = Brushes.Transparent, ToolTip = BarTip(bar, metric) };
            ToolTipService.SetInitialShowDelay(hit, 0);
            Canvas.SetLeft(hit, i * slot);
            Canvas.SetTop(hit, top);
            if (_settings.History.BySession && bar.Sessions.Count == 1)
            {
                hit.Cursor = System.Windows.Input.Cursors.Hand;
                hit.MouseLeftButtonUp += (_, _) =>
                {
                    _histSelected = bar.Sessions[0];
                    ShowHistoryDetail();
                };
            }
            if (_histSelected is not null && bar.Sessions.Contains(_histSelected))
            {
                rect.Stroke = Palette.Text;
                rect.StrokeThickness = 1.5;
            }
            _histCanvas.Children.Add(rect);
            _histCanvas.Children.Add(hit);
        }

        // The first and last bar's date under the chart.
        _histCanvas.Children.Add(Text(BarLabel(_histBars[0]), 0, height - bottom + 3, Palette.TextMuted));
        if (_histBars.Count > 1)
        {
            var last = Text(BarLabel(_histBars[^1]), 0, height - bottom + 3, Palette.TextMuted);
            last.Loaded += (_, _) => Canvas.SetLeft(last, Math.Max(0, w - last.ActualWidth));
            Canvas.SetLeft(last, w - 80);
            _histCanvas.Children.Add(last);
        }
    }

    private static TextBlock Text(string text, double x, double y, Brush color)
    {
        var t = new TextBlock { Text = text, Foreground = color, FontSize = 11.5 };
        Canvas.SetLeft(t, x);
        Canvas.SetTop(t, y);
        return t;
    }

    private static string BarLabel(HistoryBar b) =>
        b.Day is { } d ? d.ToString("ddd d MMM", CultureInfo.CurrentCulture) : b.Start.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.CurrentCulture);

    private static string BarTip(HistoryBar b, HistoryMetric metric)
    {
        var lines = new List<string> { BarLabel(b) + (b.IsCurrent ? " (running)" : ""), Approx(metric, b.Sessions) + MetricText(metric, b.Value) };
        if (b.Day is not null && b.Sessions.Count > 0) lines.Add($"{b.Sessions.Count} session{(b.Sessions.Count == 1 ? "" : "s")}");
        if (b.Maps.Count > 0) lines.Add(string.Join(", ", b.Maps.Take(3)) + (b.Maps.Count > 3 ? $" +{b.Maps.Count - 3} more" : ""));
        if (b.Sessions.Count == 0) lines.Add("not played");
        if (metric == HistoryMetric.Profit && b.Sessions.Count > 0)
            lines.Add("Profit as counted when saved (with \"Remove consumables from profit\" as it was then)");
        return string.Join("\n", lines);
    }

    /// <summary>"≈ " before EXP of sessions where some of it was worked out from the bar's percentage.</summary>
    private static string Approx(HistoryMetric metric, IEnumerable<SessionRecord> sessions) =>
        metric is HistoryMetric.ExpGained or HistoryMetric.ExpPerHour && sessions.Any(s => s.ExpApproximate) ? "≈ " : "";

    private static string MetricText(HistoryMetric metric, double value) => metric switch
    {
        HistoryMetric.ExpGained => Format.Compact(value) + " EXP",
        HistoryMetric.ExpPerHour => Format.Compact(value) + " EXP/h",
        HistoryMetric.MesosPickedUp => Format.Compact(value) + " mesos",
        HistoryMetric.MesosPerHour => Format.Compact(value) + " mesos/h",
        HistoryMetric.Profit => Format.Compact(value) + " profit",
        HistoryMetric.PlayTime => Format.Duration(TimeSpan.FromHours(value)),
        _ => $"{value:0} level{(Math.Abs(value - 1) < 0.001 ? "" : "s")}",
    };

    /// <summary>The clicked session: when, how long, maps, drops, potions, deaths.</summary>
    private void ShowHistoryDetail()
    {
        _histDetail.Children.Clear();
        var s = _histSelected;
        _histDetailCard.Visibility = s is null || !_settings.History.BySession ? Visibility.Collapsed : Visibility.Visible;
        if (s is null) return;
        _histDetail.Children.Add(new TextBlock
        {
            Text = $"{s.Started.ToLocalTime():dddd d MMMM, HH:mm} · {Format.Duration(TimeSpan.FromMinutes(s.PlayMinutes))} played" +
                   (s.Recovered ? " · recovered after a crash" : ""),
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        });
        var facts = new List<string>
        {
            $"{Format.Exp(s.ExpGained, s.ExpApproximate)} EXP ({Format.Compact(s.ExpPerHour)}/h)",
            $"{Format.Compact(s.MesosPickedUp)} mesos picked up",
            $"{Format.Compact(s.Profit)} profit",
        };
        if (s.LevelUps > 0) facts.Add($"{s.LevelUps} level-up{(s.LevelUps == 1 ? "" : "s")}" + (s.Level is { } l ? $", ended at level {l}" : ""));
        facts.Add(s.Deaths > 0 ? $"{s.Deaths} death{(s.Deaths == 1 ? "" : "s")}" : "no deaths");
        if (s.IdleMinutes is > 0 and var idle) facts.Add($"{idle:0} min idle taken off");
        _histDetail.Children.Add(Hint(string.Join(" · ", facts)));

        if (s.ByMap is { Count: > 0 } maps)
        {
            _histDetail.Children.Add(SubHeading("Maps"));
            foreach (var m in maps.OrderByDescending(m => m.PlayMinutes))
                _histDetail.Children.Add(Hint($"{m.Map}{(m.Level is { } lv ? $" (level {lv})" : "")}{(m.Approximate ? " ≈" : "")}: " +
                                              $"{m.PlayMinutes:0} min, {Format.Exp(m.ExpGained, m.ExpApproximate)} EXP, {Format.Compact(m.MesosPickedUp)} mesos" +
                                              (m.Kills > 0 ? $", {Format.Number(m.Kills)} kills" : "")));
        }
        if (s.Party is { } party)
        {
            _histDetail.Children.Add(SubHeading("Party"));
            foreach (var line in PartyText.Saved(party, v => Format.Compact(v))) _histDetail.Children.Add(Hint(line));
        }
        if (s.Drops is { Count: > 0 } drops)
        {
            _histDetail.Children.Add(SubHeading("Drops"));
            var top = drops.OrderByDescending(d => d.Value).ToList();
            _histDetail.Children.Add(Hint(string.Join(", ", top.Take(15).Select(d => $"{Format.Number(d.Value)}× {d.Key}")) +
                                          (top.Count > 15 ? $", +{top.Count - 15} more" : "")));
        }
        if (s.PotionsUsed is { Count: > 0 } potions)
        {
            _histDetail.Children.Add(SubHeading("Potions used"));
            _histDetail.Children.Add(Hint(string.Join(", ", potions.Select(p => $"{Format.Number(p.Value)}× {p.Key}"))));
        }
    }

    private const string ShareTip = "This session as a picture, to copy or save. You see it first; nothing is uploaded.";

    /// <summary>Opens the picture of a session, in place of one still open.</summary>
    private void SharePicture(PictureSession session)
    {
        _pictureWindow?.Close();
        _pictureWindow = new SessionPictureWindow(session, _host.Prices, _settings.Profit, _host.Icons, _settings.SessionPicture, _host.Save,
            _host.DescribeCharacter, _host.CharacterImage, _host.MapScene, _host.MapSceneLoading) { Owner = this };
        _pictureWindow.Closed += (sender, _) =>
        {
            if (_pictureWindow == sender) _pictureWindow = null;
        };
        _pictureWindow.Show();
    }

    private static TextBlock SubHeading(string text) =>
        new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) };
}
