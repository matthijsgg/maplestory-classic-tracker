using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MapleTracker.App.Overlay;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App;

/// <summary>
/// The Maps tab: a tier list of the maps you played, by EXP/h or mesos/h, from the saved sessions and the running
/// one (<see cref="MapTierList"/>). Its choices are saved at once.
/// </summary>
internal sealed partial class SettingsWindow
{
    private readonly Segmented<bool> _mapMetric = new((false, "EXP/h"), (true, "Mesos/h"));
    private readonly TextBox _mapFrom = new() { Width = 64 };
    private readonly TextBox _mapTo = new() { Width = 64 };
    private readonly CheckBox _mapAllLevels = new() { Content = "All levels", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
    private readonly Button _mapMyLevel = new() { Content = "My level", Margin = new Thickness(10, 0, 0, 0) };
    private readonly Segmented<int> _mapDays = new((7, "7 days"), (30, "30 days"), (0, "All"));
    private readonly Border _mapLevelPrompt = new();
    private readonly TextBox _mapLevelBox = new() { Width = 70, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Grid _mapTable = new();
    private readonly TextBlock _mapNotes = new() { Foreground = Palette.TextMuted, TextWrapping = TextWrapping.Wrap, LineHeight = 19 };
    private readonly TextBlock _mapFilterNote = new() { Foreground = Palette.TextMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    // "You vs everyone" on the map you're on: one line, only when everyone's totals have a row for it.
    private readonly TextBlock _mapVersus = new()
    {
        TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed,
    };
    private DateTime _mapsShownAt = DateTime.MinValue;
    private bool _mapsLoading;

    private UIElement MapsPage()
    {
        var m = _settings.Maps;
        _mapsLoading = true;
        _mapMetric.Value = m.ShowMesos;
        _mapDays.Value = m.Days is 7 or 30 ? m.Days : 0;
        _mapAllLevels.IsChecked = m.AllLevels;
        _mapsLoading = false;

        void Changed()
        {
            if (_mapsLoading) return;
            m.ShowMesos = _mapMetric.Value;
            m.Days = _mapDays.Value;
            m.AllLevels = _mapAllLevels.IsChecked == true;
            // A box left at the default (your level, 5 below it) keeps following your level.
            var defaults = MapTierList.DefaultLevels(_host.Level.Level);
            m.LevelFrom = LevelBox(_mapFrom.Text) is { } f && f != defaults?.From ? f : null;
            m.LevelTo = LevelBox(_mapTo.Text) is { } t && t != defaults?.To ? t : null;
            _host.Save();
            if (_live is { } live) RefreshMaps(live, force: true);
        }
        _mapMetric.Changed += _ => Changed();
        _mapDays.Changed += _ => Changed();
        _mapAllLevels.Checked += (_, _) => Changed();
        _mapAllLevels.Unchecked += (_, _) => Changed();
        _mapFrom.LostKeyboardFocus += (_, _) => Changed();
        _mapTo.LostKeyboardFocus += (_, _) => Changed();
        _mapFrom.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Changed(); };
        _mapTo.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Changed(); };
        _mapMyLevel.ToolTip = $"Your level and the {MapTierList.DefaultLevelSpan} below it";
        _mapMyLevel.Click += (_, _) =>
        {
            _mapFrom.Text = _mapTo.Text = "";
            _mapAllLevels.IsChecked = false;
            Changed();
        };

        // The level prompt (from the data groundwork): shown until the level is set.
        var setLevel = new Button { Content = "Set level", Style = Theme.Style("AccentButton") };
        var levelError = new TextBlock { Foreground = Palette.Bad, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        setLevel.Click += (_, _) =>
        {
            if (int.TryParse(_mapLevelBox.Text.Trim(), out var level) && level is >= 1 and <= 250)
            {
                _host.Level.Set(level);
                _host.Save();
                levelError.Visibility = Visibility.Collapsed;
                if (!IsDirty(commitGridEdit: false)) LoadValues();
                if (_live is { } live) RefreshMaps(live, force: true);
            }
            else
            {
                levelError.Text = "Enter a level from 1 to 250.";
                levelError.Visibility = Visibility.Visible;
            }
        };
        var levelRow = new StackPanel { Orientation = Orientation.Horizontal };
        levelRow.Children.Add(_mapLevelBox);
        levelRow.Children.Add(setLevel);
        _mapLevelPrompt.Child = CardContent("What level are you?",
            "This list keeps only data from around your level. MapleTracker reads it from the game's status bar once the game is in front.", levelRow, levelError);
        StyleCard(_mapLevelPrompt);
        _mapLevelPrompt.BorderBrush = Palette.Accent;

        var levels = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        levels.Children.Add(new TextBlock { Text = "Levels", Foreground = Palette.TextDim, VerticalAlignment = VerticalAlignment.Center, Width = 70 });
        levels.Children.Add(_mapFrom);
        levels.Children.Add(new TextBlock { Text = "to", Foreground = Palette.TextDim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) });
        levels.Children.Add(_mapTo);
        levels.Children.Add(_mapMyLevel);
        levels.Children.Add(_mapAllLevels);

        var choices = Card(null, null,
            Row("Rank by", _mapMetric),
            levels,
            _mapFilterNote,
            Row("Played in", _mapDays));

        _mapTable.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        _mapTable.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 140 });
        foreach (var w in new[] { 60, 90, 90, 70, 60 })
            _mapTable.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        var list = Card(null, null, _mapVersus, _mapTable, new Border { Height = 8 }, _mapNotes);

        var page = Page("Maps", 
            "Your maps, best first. Tiers are relative to your own best map: S at 90% of it or more, then A 70%, B 50%, C 30%, " +
            "D below. A map needs 10 minutes of play to be ranked. Mesos/h is profit: mesos and items, minus potions.",
            _mapLevelPrompt, choices, list, DropRatesCard(), MonstersCard());
        Scrolling.Nest(page, _monsterGrid, reserve: 150);
        return page;
    }

    private static UIElement Row(string label, UIElement control)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var name = new TextBlock { Text = label, Foreground = Palette.TextDim, VerticalAlignment = VerticalAlignment.Center, Width = 70 };
        DockPanel.SetDock(name, Dock.Left);
        row.Children.Add(name);
        row.Children.Add(control);
        return row;
    }

    private static int? LevelBox(string text) => int.TryParse(text.Trim(), out var n) && n is >= 1 and <= 250 ? n : null;

    /// <summary>Redraws the list; from the running session every 5 seconds, or at once after a change.</summary>
    private void RefreshMaps(LiveView v, bool force)
    {
        SyncFullLoot();
        if (!force && DateTime.UtcNow - _mapsShownAt < TimeSpan.FromSeconds(5)) return;
        _mapsShownAt = DateTime.UtcNow;
        RefreshDropRates(force);
        var m = _settings.Maps;
        var level = _host.Level.Level;
        _mapLevelPrompt.Visibility = level is null ? Visibility.Visible : Visibility.Collapsed;

        // The level filter: your level and the 5 below it, unless typed or switched off.
        var defaults = MapTierList.DefaultLevels(level);
        int? from = null, to = null;
        if (!m.AllLevels)
        {
            from = m.LevelFrom ?? defaults?.From;
            to = m.LevelTo ?? defaults?.To;
        }
        if (!_mapFrom.IsKeyboardFocused) _mapFrom.Text = from?.ToString(CultureInfo.InvariantCulture) ?? "";
        if (!_mapTo.IsKeyboardFocused) _mapTo.Text = to?.ToString(CultureInfo.InvariantCulture) ?? "";
        _mapFrom.IsEnabled = _mapTo.IsEnabled = !m.AllLevels;
        _mapFilterNote.Text = m.AllLevels ? "All levels, also data recorded before your level was set." : "";
        _mapFilterNote.Visibility = _mapFilterNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var history = _host.History();
        var current = SessionRecord.From(v.SessionStarted, v.Snapshot);
        var query = new MapTierQuery(m.ShowMesos, from, to, m.Days, MesosWithItems: true, _settings.Profit.LeaveOutConsumables);
        var data = _host.GameData();
        var result = MapTierList.Build(history.Sessions, current, query, v.Snapshot.At, data is null ? null : data.CorrectMapName);

        _mapTable.Children.Clear();
        _mapTable.RowDefinitions.Clear();
        AddMapRow(Header(""), Header("Map"), Header("Lv", right: true), Header("EXP/h", right: true),
            Header("Mesos/h", right: true), Header("Kills/h", right: true), Header("Hours", right: true));
        foreach (var r in result.Ranked)
        {
            var name = new TextBlock { Text = r.Map + (r.Approximate ? "  ≈" : "") + (r.IncludesCurrent ? "  ●" : ""), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = r.Map };
            var levels = r.LevelLow is { } lo && r.LevelHigh is { } hi ? lo == hi ? $"{lo}" : $"{lo}–{hi}" : "–";
            AddMapRow(TierBadge(r.Tier), name,
                Cell(levels),
                Cell(r.ExpPerHour > 0 ? Format.Exp(r.ExpPerHour, r.ExpApproximate) : "–", bold: !m.ShowMesos),
                Cell(Format.Compact(r.MesosPerHour), bold: m.ShowMesos),
                Cell(r.KillsPerHour > 0 ? Format.Compact(r.KillsPerHour) : "–"),
                Cell(Hours(r.PlayTime)));
        }
        if (result.Ranked.Count == 0)
            AddMapRow(new TextBlock(), new TextBlock
            {
                Text = result.NotEnoughData.Count == 0 ? "No maps yet for this choice." : $"No map has {MapTierList.MinPlayTime.TotalMinutes:0} minutes played yet.",
                Foreground = Palette.TextMuted,
                Margin = new Thickness(0, 6, 0, 6),
            }, new TextBlock(), new TextBlock(), new TextBlock(), new TextBlock(), new TextBlock());

        var notes = new System.Collections.Generic.List<string>();
        if (result.NotEnoughData.Count > 0)
            notes.Add($"Not enough data (under {MapTierList.MinPlayTime.TotalMinutes:0} minutes): " +
                      string.Join(", ", result.NotEnoughData.Select(r => $"{r.Map} ({Math.Max(1, (int)r.PlayTime.TotalMinutes)} min)")));
        if (result.LeftOutNoLevel > TimeSpan.FromMinutes(1))
            notes.Add($"{Hours(result.LeftOutNoLevel)} h played without a known level is left out (from before your level was set). " +
                      "Tick \"All levels\" to include it.");
        if (result.Ranked.Any(r => r.Approximate))
            notes.Add("≈ after a map's name: includes sessions from older versions, which only saved the last map of each session.");
        if (result.Ranked.Any(r => r.ExpApproximate))
            notes.Add("≈ before EXP/h: worked out from the bar's percentage, which is all the game shows from about level 57.");
        if (result.Ranked.Any(r => r.IncludesCurrent)) notes.Add("● includes the running session.");
        if (history.SkippedLines > 0) notes.Add($"{history.SkippedLines} line(s) of sessions.jsonl couldn't be read and are skipped.");
        _mapNotes.Text = string.Join("\n", notes);
        _mapNotes.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowVersus(history, current, v.Snapshot.At, data);
    }

    /// <summary>
    /// "Everyone at level 35–39 as Fighter: 152K EXP/h (typical), you: 140K" for the map you're on, at your level band, as the class of
    /// the character in the status bar (else its branch, else all classes). Nothing when everyone's totals have no row for it.
    /// </summary>
    private void ShowVersus(SessionHistory.Result history, SessionRecord current, DateTimeOffset now, Core.GameData.GameDataStore? data)
    {
        var map = _host.Session().MapName;
        var level = _host.Level.Level;
        var compare = _host.Shared.Training?.Compare(map, level, _host.Characters.CurrentJob);
        if (compare is null || map is null || level is null)
        {
            _mapVersus.Visibility = Visibility.Collapsed;
            return;
        }
        // Your own EXP/h on this map in the same level band, as the list works it out.
        var band = compare.LevelBand;
        var mine = MapTierList.Build(history.Sessions, current, new MapTierQuery(LevelFrom: Math.Max(1, band), LevelTo: band + 4), now,
                data is null ? null : data.CorrectMapName)
            .Ranked.FirstOrDefault(r => Core.Parsing.MapNames.Same(r.Map, map));
        _mapVersus.Text = compare.Line(mine?.ExpPerHour, mine?.ExpApproximate == true);
        _mapVersus.ToolTip = compare.Details + (mine is null ? $" You need {MapTierList.MinPlayTime.TotalMinutes:0} minutes here at this level to compare." : "") +
                             $" Everyone's totals of {_host.Shared.Training!.GeneratedAt.ToLocalTime().ToString("d MMM", CultureInfo.InvariantCulture)}.";
        _mapVersus.Visibility = Visibility.Visible;
    }

    private static string Hours(TimeSpan t) => t.TotalHours.ToString(t.TotalHours < 10 ? "0.0" : "0", CultureInfo.InvariantCulture);

    private void AddMapRow(params FrameworkElement[] cells) => AddRow(_mapTable, cells);

    private static void AddRow(Grid table, params FrameworkElement[] cells)
    {
        var row = table.RowDefinitions.Count;
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (row > 0)
        {
            var line = new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0) };
            Grid.SetRow(line, row);
            Grid.SetColumnSpan(line, cells.Length);
            table.Children.Add(line);
        }
        for (var c = 0; c < cells.Length; c++)
        {
            cells[c].Margin = new Thickness(c == 0 ? 0 : 6, 7, 0, 7);
            Grid.SetRow(cells[c], row);
            Grid.SetColumn(cells[c], c);
            table.Children.Add(cells[c]);
        }
    }

    private static TextBlock Header(string text, bool right = false) => new()
    {
        Text = text,
        Foreground = Palette.TextMuted,
        FontWeight = FontWeights.SemiBold,
        TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
    };

    private static TextBlock Cell(string text, bool bold = false) => new()
    {
        Text = text,
        TextAlignment = TextAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
    };

    private static FrameworkElement TierBadge(Tier tier)
    {
        Brush color = tier switch
        {
            Tier.S => Palette.Accent,
            Tier.A => Palette.Good,
            Tier.B => Palette.SectionAccent("profit"),
            Tier.C => Palette.TextDim,
            _ => Palette.TextMuted,
        };
        return new Border
        {
            Width = 30,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            Background = Palette.Input,
            BorderBrush = color,
            BorderThickness = new Thickness(1.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = tier.ToString(), Foreground = color, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }
}
