using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MapleTracker.Core;
using MapleTracker.Core.MeowDb;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using MapleTracker.Vision;
using MapleTracker.Vision.Capture;

namespace MapleTracker.App;

/// <summary>Editable row for the price list.</summary>
public sealed class PriceRow
{
    public string Item { get; set; } = "";
    public long? NpcSellPrice { get; set; }
    public long? NpcBuyPrice { get; set; }
    public long? FreeMarketPrice { get; set; }
}

/// <summary>What the main window can see and do. Supplied by <see cref="TrackerApp"/>.</summary>
internal sealed record SettingsHost(
    MeowDbClient MeowDb,
    PriceBook Prices,
    Func<TrackerSession> Session,
    Action Save,
    Func<string, bool> IsVisible,
    Action<string, bool> SetVisible,
    Action ApplyDisplay,
    Func<IReadOnlyList<StatTimerSnapshot>> Timers,
    Action<IReadOnlyList<TimerSlot>> ArrangeTimers,
    Action OpenStatsWindow,
    Action ToggleArrange,
    Func<bool> Arranging,
    Action OpenDataFolder,
    string HotkeyText,
    Action ResetSession,
    string ResetHotkeyText,
    CharacterLevel Level);

/// <summary>
/// The main window: opens when MapleTracker starts, shows whether the game is being read, and holds all
/// settings. Closing it exits MapleTracker (the tray icon stays while it runs). Changes apply when saved;
/// closing with unsaved changes asks first.
/// </summary>
internal sealed class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SettingsHost _host;
    private readonly ObservableCollection<PriceRow> _priceRows = new();
    private readonly TabControl _tabs = new();

    // Header and footer.
    private readonly Border _statusPill = new() { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 4, 12, 4), VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _statusDot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 };
    private readonly Button _arrangeButton = new();
    private readonly TextBlock _footerText = new() { Foreground = Palette.TextMuted, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _saveButton = new() { Content = "Save", MinWidth = 96, IsDefault = true };
    private readonly Button _revertButton = new() { Content = "Revert", MinWidth = 86, Margin = new Thickness(0, 0, 8, 0) };

    // Display.
    private readonly RadioButton _showPanels = new();
    private readonly RadioButton _showWindow = new();
    private readonly RadioButton _showBoth = new();
    private readonly CheckBox _windowTopmost = new() { Content = "Keep the stats window on top of other windows" };
    private readonly List<(string Id, CheckBox Box)> _sectionBoxes = new();
    private readonly Slider _opacity = new() { Minimum = 0.2, Maximum = 1, SmallChange = 0.05, LargeChange = 0.1, IsSnapToTickEnabled = true, TickFrequency = 0.05 };
    private readonly Slider _fontSize = new() { Minimum = 10, Maximum = 18, SmallChange = 1, LargeChange = 1, IsSnapToTickEnabled = true, TickFrequency = 1 };

    // Auto-pause.
    private readonly CheckBox _autoPause = new() { Content = "Pause when idle", Margin = new Thickness(0, 4, 0, 6) };
    private readonly TextBox _idleMinutes = new() { Width = 60, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _idleNote = new() { Foreground = Palette.Bad, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -4, 0, 8) };
    private readonly CheckBox _pauseTimers = new() { Content = "Also pause running timers", Margin = new Thickness(0, 0, 0, 6) };

    // Character.
    private readonly TextBox _level = new() { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _levelNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -4, 0, 8) };
    private readonly CheckBox _splitByLevel = new() { Content = "Keep each map's stats per level", Margin = new Thickness(0, 4, 0, 4) };
    private int? _loadedLevel; // as shown when loaded: a level-up since then must not be undone by saving
    private readonly Button _levelConfirm = new() { Content = "My level is right", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };

    // Timers.
    private readonly StackPanel _timerRows = new();
    private readonly List<TimerRow> _timerSlots = new();
    private readonly Button _addTimer = new() { Content = "+  Add timer", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _timerCount = new() { Foreground = Palette.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };

    // Game window.
    private readonly TextBox _processNames = new();
    private readonly TextBox _titlePrefixes = new();
    private readonly ListBox _windows = new() { Height = 170 };

    // Prices.
    private readonly DataGrid _priceGrid = new();

    // meowdb.
    private readonly TextBlock _meowStatus = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _contact = new();
    private readonly TextBlock _contactError = new() { Foreground = Palette.Bad, Margin = new Thickness(0, -4, 0, 8), TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _approved = new() { Content = "NiaDB has approved my permission request (I have their reply)" };
    private readonly CheckBox _enabled = new() { Content = "Use meowdb lookups" };

    private readonly DispatcherTimer _watch;
    private string _saved = "";
    private DateTime _savedFlashUntil;

    public SettingsWindow(AppSettings settings, SettingsHost host)
    {
        _settings = settings;
        _host = host;

        Title = "MapleTracker";
        Icon = Theme.AppIcon;
        Width = 860;
        Height = 640;
        MinWidth = 720;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Window;
        Foreground = Palette.Text;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        UseLayoutRounding = true;

        _tabs.Items.Add(new TabItem { Header = "Display", Content = DisplayPage() });
        _tabs.Items.Add(new TabItem { Header = "Timers", Content = TimersPage() });
        _tabs.Items.Add(new TabItem { Header = "Game window", Content = GamePage() });
        _tabs.Items.Add(new TabItem { Header = "Prices", Content = PricesPage() });
        _tabs.Items.Add(new TabItem { Header = "meowdb", Content = MeowPage() });
        _tabs.Items.Add(new TabItem { Header = "Privacy", Content = PrivacyPage() });

        var root = new DockPanel();
        var header = Header();
        var footer = Footer();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(footer);
        root.Children.Add(_tabs);
        Content = root;

        LoadPrices();
        LoadValues();
        SetStatus(null);

        SourceInitialized += (_, _) => Theme.UseDarkTitleBar(this);
        // The tray menu and the stats window change some of these too: pick that up when nothing here is unsaved.
        Activated += (_, _) =>
        {
            if (!IsDirty(commitGridEdit: false)) LoadValues();
            SyncState();
        };
        _watch = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => UpdateFooter(), Dispatcher);
        _watch.Start();
        Closed += (_, _) => _watch.Stop();
    }

    /// <summary>Bring the window to the front, also when minimized.</summary>
    public void ShowAndActivate(string? tab = null)
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (tab is not null && _tabs.Items.OfType<TabItem>().FirstOrDefault(t => (string)t.Header == tab) is { } item)
            _tabs.SelectedItem = item;
        Activate();
    }

    /// <summary>What the tracker is doing; null while it starts.</summary>
    public void SetStatus(EngineStatus? status)
    {
        var (brush, text) = status switch
        {
            null => (Palette.TextMuted, "Starting…"),
            { State: EngineState.Reading } => (Palette.Good, "Tracking"),
            { State: EngineState.Searching } => (Palette.Warn, status.Detail),
            { State: EngineState.Paused } => (Palette.TextDim, status.Detail),
            _ => (Palette.Bad, status.Detail),
        };
        _statusDot.Fill = brush;
        _statusText.Text = text;
        _statusText.Foreground = brush == Palette.TextMuted ? Palette.TextDim : Palette.Text;
        _statusPill.Background = Palette.Input;
        _statusPill.ToolTip = status is { Window: { } w } ? $"{w.Window.ProcessName} — {w.Window.Title}" : "Pick the game's window in Game window if it isn't found.";
        SyncState();
    }

    /// <summary>Arrange mode can also be switched with the hotkey or the tray menu.</summary>
    public void SyncState()
    {
        _arrangeButton.Content = _host.Arranging() ? "Done arranging" : "Arrange panels";
        _arrangeButton.IsEnabled = _settings.Overlay.Display != StatsDisplay.Window;
        if (_host.Arranging()) _arrangeButton.Style = Theme.Style("AccentButton");
        else _arrangeButton.ClearValue(StyleProperty);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (IsDirty(commitGridEdit: true))
        {
            var answer = MessageBox.Show(this, "Save your changes before MapleTracker closes?", "MapleTracker",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) e.Cancel = true;
            else if (answer == MessageBoxResult.Yes) Apply();
        }
        base.OnClosing(e);
    }

    // ── Layout ─────────────────────────────────────────────────────────────────────────────────────────────

    private UIElement Header()
    {
        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(Theme.Logo(34));
        var name = new StackPanel { Margin = new Thickness(12, 0, 22, 0), VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = "MapleTracker", FontSize = 17, FontWeight = FontWeights.SemiBold });
        name.Children.Add(new TextBlock { Text = $"Classic tracker · v{AppInfo.Version}", FontSize = 11.5, Foreground = Palette.TextMuted });
        brand.Children.Add(name);

        var pill = new StackPanel { Orientation = Orientation.Horizontal };
        pill.Children.Add(_statusDot);
        pill.Children.Add(_statusText);
        _statusPill.Child = pill;

        var stats = new Button { Content = "Stats window" };
        stats.Click += (_, _) => _host.OpenStatsWindow();
        _arrangeButton.Margin = new Thickness(8, 0, 0, 0);
        _arrangeButton.ToolTip = $"Drag the panels over the game; they then stay put relative to the game window. Hotkey: {_host.HotkeyText}.";
        _arrangeButton.Click += (_, _) =>
        {
            _host.ToggleArrange();
            SyncState();
        };
        var reset = new Button
        {
            Content = "Reset session",
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "Saves this session to sessions.jsonl and starts a new one. The timers are not affected." +
                      (_host.ResetHotkeyText.Length > 0 ? $" Hotkey: {_host.ResetHotkeyText}." : ""),
        };
        reset.Click += (_, _) => _host.ResetSession();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(reset);
        actions.Children.Add(stats);
        actions.Children.Add(_arrangeButton);

        var row = new DockPanel();
        DockPanel.SetDock(brand, Dock.Left);
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(brand);
        row.Children.Add(actions);
        row.Children.Add(new ContentControl { Content = _statusPill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
        return new Border
        {
            Background = Palette.Window,
            BorderBrush = Palette.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(18, 14, 18, 14),
            Child = row,
        };
    }

    private UIElement Footer()
    {
        _saveButton.Style = Theme.Style("AccentButton");
        _saveButton.Click += (_, _) =>
        {
            Apply();
            _savedFlashUntil = DateTime.UtcNow.AddSeconds(2.5);
            UpdateFooter();
        };
        _revertButton.Click += (_, _) =>
        {
            LoadPrices();
            LoadValues();
            UpdateFooter();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_revertButton);
        buttons.Children.Add(_saveButton);

        var row = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(_footerText);
        return new Border
        {
            Background = Palette.Sidebar,
            BorderBrush = Palette.Line,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 10, 18, 10),
            Child = row,
        };
    }

    private void UpdateFooter()
    {
        var dirty = IsDirty(commitGridEdit: false);
        _saveButton.IsEnabled = _revertButton.IsEnabled = dirty;
        if (dirty)
        {
            _footerText.Text = "You have unsaved changes.";
            _footerText.Foreground = Palette.Warn;
        }
        else if (DateTime.UtcNow < _savedFlashUntil)
        {
            _footerText.Text = "✓  Saved";
            _footerText.Foreground = Palette.Good;
        }
        else
        {
            _footerText.Text = "Closing this window exits MapleTracker. Minimize it to keep tracking.";
            _footerText.Foreground = Palette.TextMuted;
        }
    }

    private UIElement DisplayPage()
    {
        RadioOption(_showPanels, "Panels over the game", "Small panels on top of the game window, shown only while the game is in front.");
        RadioOption(_showWindow, "Stats window", "A normal window you can put on a second screen. It stays visible when the game isn't in front.");
        RadioOption(_showBoth, "Both", "Panels over the game and the stats window.");
        _windowTopmost.Margin = new Thickness(28, 6, 0, 0);
        var mode = Card("Where to show the stats", null, _showPanels, _showWindow, _showBoth, _windowTopmost);

        var sections = new UniformGrid { Columns = 2 };
        foreach (var (id, title) in Overlay.StatsContent.Sections)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Palette.SectionAccent(id), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            label.Children.Add(new TextBlock { Text = title });
            var box = new CheckBox { Content = label, Margin = new Thickness(0, 4, 12, 4) };
            _sectionBoxes.Add((id, box));
            sections.Children.Add(box);
        }
        var shown = Card("Sections", "Which stats appear, in both the panels and the stats window.", sections);

        var look = Card("Panels over the game", null,
            SliderField("Opacity", _opacity, v => $"{v * 100:0}%"),
            SliderField("Text size", _fontSize, v => $"{v:0} px"),
            Hint($"To move the panels, press \"Arrange panels\" at the top (or {_host.HotkeyText}), drag them, then press " +
                 "\"Done arranging\". They snap to each other and to a grid (hold Alt to place freely). A panel dropped " +
                 "under another one stays right below it, and panels move down when one above them grows."));

        _level.TextChanged += (_, _) => UpdateLevelNote();
        _levelConfirm.Click += (_, _) =>
        {
            _host.Level.Set(_host.Level.Level);
            _host.Save();
            UpdateLevelNote();
        };
        _autoPause.Checked += (_, _) => UpdateIdleControls();
        _autoPause.Unchecked += (_, _) => UpdateIdleControls();
        _idleMinutes.TextChanged += (_, _) => UpdateIdleControls();
        var autoPause = Card("Auto-pause", "When nothing happens in the game for a few minutes (no EXP, pickup or map " +
                                           "change), play time and the rates stop counting, back to the last thing that " +
                                           "happened, so standing AFK doesn't drag your EXP/h down. The next kill, pickup or " +
                                           "map change starts them again. Also in the tray menu.",
            _autoPause,
            Field($"Idle after (minutes, {AutoPauseSettings.MinMinutes}–{AutoPauseSettings.MaxMinutes})", _idleMinutes), _idleNote,
            _pauseTimers,
            Hint("Off, AFK time counts as play time. Time with the game not in front never counts either way."));

        var character = Card("Character", null,
            Field("Your level", _level), _levelNote, _levelConfirm,
            Hint("Type it once: MapleTracker adds one at every level-up it sees. Sessions are saved with the level, " +
                 "so maps can be compared at your level."),
            _splitByLevel,
            Hint("On: a level-up starts a new line for the map you're on, so each line is one level. Off: one line per " +
                 "map per session, at the level you had when you got there."));

        return Page("Display", "How and where MapleTracker shows what it tracks.", mode, shown, look, autoPause, character);
    }

    private UIElement TimersPage()
    {
        _addTimer.Click += (_, _) =>
        {
            AddTimerRow(null, $"Timer {_timerSlots.Count + 1}");
            _timerSlots[^1].Name.Focus();
            _timerSlots[^1].Name.SelectAll();
        };
        var add = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        add.Children.Add(_addTimer);
        add.Children.Add(_timerCount);

        var card = Card("Your timers",
            "Each timer counts EXP, kills, mesos, items and profit only while it runs: time a training spot, a buff or a " +
            "party quest separately from the session. Start, pause and reset them from the stats window or the tray menu. " +
            "Resetting the session doesn't reset them.",
            _timerRows, add);
        return Page("Timers", $"Up to {StatTimers.Max} timers. There are none until you add one.", card);
    }

    private UIElement GamePage()
    {
        var match = Card("Recognise the game by",
            "The tracker reads only the window that matches, and only while it is in front. Steam and Nexon Launcher " +
            "builds may use different program names; add yours here.",
            Field("Program names (comma separated)", _processNames),
            Field("…or exact window titles (comma separated)", _titlePrefixes));

        var refresh = new Button { Content = "Refresh list", Margin = new Thickness(0, 0, 8, 0) };
        refresh.Click += (_, _) => RefreshWindows();
        var use = new Button { Content = "Use this window" };
        use.Click += (_, _) =>
        {
            if (_windows.SelectedItem is ListBoxItem { Tag: WindowInfo w } && w.ProcessName.Length > 0)
            {
                var names = Split(_processNames.Text).ToList();
                if (!names.Contains(w.ProcessName, StringComparer.OrdinalIgnoreCase)) names.Add(w.ProcessName);
                _processNames.Text = string.Join(", ", names);
            }
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(refresh);
        row.Children.Add(use);
        var pick = Card("Pick from open windows", "Select the game and press \"Use this window\", then Save.", _windows, row);
        RefreshWindows();
        return Page("Game window", null, match, pick);
    }

    private UIElement PricesPage()
    {
        var add = new Button { Content = "Add items from this session", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        add.Click += (_, _) =>
        {
            foreach (var d in _host.Session().Drops.Entries)
                if (!_priceRows.Any(r => string.Equals(r.Item, d.Item, StringComparison.OrdinalIgnoreCase)))
                    _priceRows.Add(new PriceRow { Item = d.Item });
            foreach (var potion in _host.Session().Potions.Used.Keys)
                if (!_priceRows.Any(r => string.Equals(r.Item, potion, StringComparison.OrdinalIgnoreCase)))
                    _priceRows.Add(new PriceRow { Item = potion });
        };

        _priceGrid.ItemsSource = _priceRows;
        _priceGrid.AutoGenerateColumns = false;
        _priceGrid.CanUserAddRows = true;
        _priceGrid.CanUserDeleteRows = true;
        var edit = Theme.Style("GridEditBox");
        _priceGrid.Columns.Add(new DataGridTextColumn { Header = "Item", Binding = new Binding(nameof(PriceRow.Item)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), EditingElementStyle = edit });
        _priceGrid.Columns.Add(new DataGridTextColumn { Header = "NPC sell", Binding = new Binding(nameof(PriceRow.NpcSellPrice)) { TargetNullValue = "" }, Width = 100, EditingElementStyle = edit });
        _priceGrid.Columns.Add(new DataGridTextColumn { Header = "NPC buy", Binding = new Binding(nameof(PriceRow.NpcBuyPrice)) { TargetNullValue = "" }, Width = 100, EditingElementStyle = edit });
        _priceGrid.Columns.Add(new DataGridTextColumn { Header = "Free Market", Binding = new Binding(nameof(PriceRow.FreeMarketPrice)) { TargetNullValue = "" }, Width = 110, IsReadOnly = true });

        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        top.Children.Add(Hint("NPC sell price per item gives the drops' value; NPC buy price of potions gives what they cost. " +
                              "Free Market prices are only filled in from meowdb once access is approved. Select a row and press Delete to remove it."));
        top.Children.Add(add);

        // The grid scrolls itself, so this page fills the window instead of scrolling.
        var body = new DockPanel { Margin = new Thickness(28, 22, 28, 22) };
        var title = PageTitle("Prices");
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(title);
        body.Children.Add(top);
        body.Children.Add(_priceGrid);
        return body;
    }

    private UIElement MeowPage()
    {
        _approved.Checked += (_, _) => UpdateMeowControls();
        _approved.Unchecked += (_, _) => UpdateMeowControls();
        _contact.TextChanged += (_, _) => UpdateMeowControls();
        _enabled.Margin = new Thickness(0, 8, 0, 0);

        var status = Card(null, null, _meowStatus, Hint(
            "meowdb.com (NiaDB) only allows automated lookups with their permission. Until you have their approval, " +
            "this program never contacts meowdb. When switched on, it makes at most one request every 10 seconds, " +
            "identifies itself with the details below, caches pages on this PC, and stops by itself if meowdb answers " +
            "429 or 403. Data shown from meowdb is credited to NiaDB."));
        var details = Card("Your details", null,
            Field("Your email address (required; sent only to meowdb.com, in the User-Agent, as NiaDB requires)", _contact),
            _contactError,
            Field("Project URL (sent with it; fixed)", new TextBox { Text = AppInfo.ProjectUrl, IsReadOnly = true, Foreground = Palette.TextDim }));
        var permission = Card("Permission", null, _approved, _enabled);

        var clear = new Button { Content = "Clear 429/403 block", Margin = new Thickness(0, 0, 8, 0) };
        clear.Click += (_, _) => { _host.MeowDb.ClearBlock(); UpdateMeowControls(); };
        var recheck = new Button { Content = "Re-check cached prices" };
        recheck.Click += (_, _) => _host.MeowDb.RefreshCachedPages();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(clear);
        buttons.Children.Add(recheck);
        var cache = Card("Cache",
            "Item pages (NPC prices) are kept on this PC for 90 days, monster and map pages for 7 days. \"Re-check\" " +
            "fetches nothing now: each page is looked up again the next time it is needed.", buttons);

        return Page("meowdb", null, status, details, permission, cache,
            Hint($"{MeowDbClient.Attribution} — {MeowDbClient.AttributionUrl}"));
    }

    private UIElement PrivacyPage()
    {
        var never = Card("What MapleTracker never does", null, Bullets(
            "read or change game memory or files, or inject anything into the game",
            "send keystrokes, clicks or any other input to the game",
            "upload anything: the only network access is the meowdb lookup, off until NiaDB approves"));
        var does = Card("What it does", null, Hint(
            "It copies the game window's pixels from the screen about once a second while the game is in front, and " +
            "reads text from them with Windows' built-in OCR, on this PC."));
        var open = new Button { Content = "Open data folder", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        open.Click += (_, _) => _host.OpenDataFolder();
        var data = Card("Your data", "Settings, prices and the session log stay on this PC, in:",
            new TextBox { Text = AppInfo.SettingsDirectory, IsReadOnly = true }, open);
        return Page("Privacy", null, never, does, data);
    }

    // ── Values ─────────────────────────────────────────────────────────────────────────────────────────────

    private void LoadValues()
    {
        var o = _settings.Overlay;
        _showPanels.IsChecked = o.Display == StatsDisplay.Panels;
        _showWindow.IsChecked = o.Display == StatsDisplay.Window;
        _showBoth.IsChecked = o.Display == StatsDisplay.Both;
        _windowTopmost.IsChecked = o.StatsWindow.Topmost;
        foreach (var (id, box) in _sectionBoxes) box.IsChecked = _host.IsVisible(id);
        _opacity.Value = o.Opacity;
        _fontSize.Value = o.FontSize;
        var ap = _settings.AutoPause;
        _autoPause.IsChecked = ap.Enabled;
        _idleMinutes.Text = ap.IdleMinutes.ToString();
        _pauseTimers.IsChecked = ap.PauseTimers;
        UpdateIdleControls();
        _splitByLevel.IsChecked = _settings.Character.SplitMapsByLevel;
        _loadedLevel = _host.Level.Level;
        _level.Text = _loadedLevel?.ToString() ?? "";
        UpdateLevelNote();

        _timerRows.Children.Clear();
        _timerSlots.Clear();
        var timers = _host.Timers();
        for (var i = 0; i < timers.Count; i++) AddTimerRow(i, timers[i].Name);
        UpdateTimerControls();

        _processNames.Text = string.Join(", ", _settings.GameWindow.ProcessNames);
        _titlePrefixes.Text = string.Join(", ", _settings.GameWindow.TitlePrefixes);
        var m = _settings.MeowDb;
        _contact.Text = m.Contact;
        _approved.IsChecked = m.PermissionGranted;
        _enabled.IsChecked = m.Enabled && m.PermissionGranted;
        UpdateMeowControls();
        _saved = Fingerprint();
    }

    private void LoadPrices()
    {
        _priceGrid.CancelEdit();
        _priceRows.Clear();
        foreach (var p in _host.Prices.All)
            _priceRows.Add(new PriceRow { Item = p.Item, NpcSellPrice = p.NpcSellPrice, NpcBuyPrice = p.NpcBuyPrice, FreeMarketPrice = p.FreeMarketPrice });
    }

    private void Apply()
    {
        _priceGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var o = _settings.Overlay;
        o.Display = _showWindow.IsChecked == true ? StatsDisplay.Window
            : _showBoth.IsChecked == true ? StatsDisplay.Both
            : StatsDisplay.Panels;
        o.StatsWindow.Topmost = _windowTopmost.IsChecked == true;
        o.Opacity = Math.Round(_opacity.Value, 2);
        o.FontSize = Math.Round(_fontSize.Value);
        foreach (var (id, box) in _sectionBoxes)
            if (_host.IsVisible(id) != (box.IsChecked == true)) _host.SetVisible(id, box.IsChecked == true);

        var slots = _timerSlots.Select((s, i) => new TimerSlot(s.From, s.Name.Text.Trim() is { Length: > 0 } n ? n : $"Timer {i + 1}")).ToList();
        o.TimerNames = slots.Select(s => s.Name).ToList();
        _host.ArrangeTimers(slots);

        if (ParseLevel(_level.Text) is { Valid: true, Level: var level } && level != _loadedLevel)
            _host.Level.Set(level);
        _settings.Character.SplitMapsByLevel = _splitByLevel.IsChecked == true;
        _settings.AutoPause.Enabled = _autoPause.IsChecked == true;
        if (ParseIdleMinutes(_idleMinutes.Text) is { } minutes) _settings.AutoPause.IdleMinutes = minutes;
        _settings.AutoPause.PauseTimers = _pauseTimers.IsChecked == true;

        _settings.GameWindow.ProcessNames = Split(_processNames.Text).ToList();
        _settings.GameWindow.TitlePrefixes = Split(_titlePrefixes.Text).ToList();

        var meow = _host.MeowDb;
        if (_approved.IsChecked == true)
            meow.ConfirmPermission(_contact.Text);
        else
            meow.RevokePermission();
        meow.TrySetEnabled(_enabled.IsChecked == true);

        var prices = _host.Prices;
        foreach (var existing in prices.All.ToList()) prices.Remove(existing.Item);
        foreach (var row in _priceRows.Where(r => !string.IsNullOrWhiteSpace(r.Item)))
            prices.Set(new ItemPrice(row.Item.Trim(), row.NpcSellPrice, row.NpcBuyPrice, row.FreeMarketPrice,
                row.FreeMarketPrice is null ? PriceSource.Manual : PriceSource.MeowDb));
        _host.Save();
        _host.ApplyDisplay();
        LoadPrices();
        LoadValues(); // the timers now have their new positions
        SyncState();
    }

    /// <summary>Everything editable as one string, to tell whether anything changed since the last load or save.</summary>
    private string Fingerprint() => string.Join("\u001f", new object?[]
        {
            _showPanels.IsChecked, _showWindow.IsChecked, _showBoth.IsChecked, _windowTopmost.IsChecked,
            Math.Round(_opacity.Value, 2), Math.Round(_fontSize.Value), _level.Text.Trim(), _splitByLevel.IsChecked,
            _autoPause.IsChecked, _idleMinutes.Text.Trim(), _pauseTimers.IsChecked,
            string.Join(",", _sectionBoxes.Select(b => b.Box.IsChecked)),
            string.Join("\u001e", _timerSlots.Select(s => $"{s.From}:{s.Name.Text}")),
            _processNames.Text, _titlePrefixes.Text, _contact.Text,
            _approved.IsChecked, _enabled.IsChecked,
            string.Join("\u001e", _priceRows.Select(r => $"{r.Item}|{r.NpcSellPrice}|{r.NpcBuyPrice}|{r.FreeMarketPrice}")),
        });

    private bool IsDirty(bool commitGridEdit)
    {
        if (commitGridEdit) _priceGrid.CommitEdit(DataGridEditingUnit.Row, true);
        return Fingerprint() != _saved;
    }

    private static int? ParseIdleMinutes(string text) =>
        int.TryParse(text.Trim(), out var n) && n is >= AutoPauseSettings.MinMinutes and <= AutoPauseSettings.MaxMinutes ? n : null;

    private void UpdateIdleControls()
    {
        var on = _autoPause.IsChecked == true;
        _idleMinutes.IsEnabled = on;
        _pauseTimers.IsEnabled = on;
        _idleNote.Text = on && ParseIdleMinutes(_idleMinutes.Text) is null
            ? $"Enter whole minutes from {AutoPauseSettings.MinMinutes} to {AutoPauseSettings.MaxMinutes}."
            : "";
        _idleNote.Visibility = _idleNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The level box: empty is "not set" (valid), otherwise a whole number from 1 to 250.</summary>
    private static (bool Valid, int? Level) ParseLevel(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return (true, null);
        return int.TryParse(t, out var n) && n is >= 1 and <= 250 ? (true, n) : (false, null);
    }

    private void UpdateLevelNote()
    {
        var (valid, typed) = ParseLevel(_level.Text);
        var unchanged = valid && typed == _loadedLevel;
        _levelConfirm.Visibility = unchanged && _host.Level.NeedsCheck ? Visibility.Visible : Visibility.Collapsed;
        (_levelNote.Text, _levelNote.Foreground) =
            !valid ? ("Enter a level from 1 to 250, or leave it empty.", Palette.Bad)
            : unchanged && _host.Level.NeedsCheck
                ? ("Check your level: the EXP needed for it doesn't match what MapleTracker saw before, so a level-up " +
                   "may have happened while it wasn't running. Correct it and save, or confirm it.", Palette.Bad)
            : typed is null ? ("Not set: sessions are saved without a level.", Palette.TextMuted)
            : ("", Palette.TextMuted);
        _levelNote.Visibility = _levelNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>One timer in the list being edited. <see cref="From"/>: its position before editing, null when new.</summary>
    private sealed record TimerRow(int? From, TextBox Name, TextBlock Number, UIElement Row);

    private void AddTimerRow(int? from, string name)
    {
        if (_timerSlots.Count >= StatTimers.Max) return;
        var box = new TextBox { Text = name, VerticalAlignment = VerticalAlignment.Center };
        var number = new TextBlock
        {
            Foreground = Palette.SectionAccent("timers"),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var badge = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = Palette.Input,
            Margin = new Thickness(0, 0, 10, 0),
            Child = number,
        };
        var remove = new Button { Content = "Remove", Style = Theme.Style("QuietButton"), Margin = new Thickness(8, 0, 0, 0) };
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(badge, Dock.Left);
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(badge);
        row.Children.Add(remove);
        row.Children.Add(box);
        var slot = new TimerRow(from, box, number, row);
        remove.Click += (_, _) =>
        {
            _timerSlots.Remove(slot);
            _timerRows.Children.Remove(row);
            UpdateTimerControls();
        };
        _timerSlots.Add(slot);
        _timerRows.Children.Add(row);
        UpdateTimerControls();
    }

    private void UpdateTimerControls()
    {
        for (var i = 0; i < _timerSlots.Count; i++) _timerSlots[i].Number.Text = (i + 1).ToString();
        _addTimer.IsEnabled = _timerSlots.Count < StatTimers.Max;
        _timerCount.Text = _timerSlots.Count == 0 ? "No timers yet." : $"{_timerSlots.Count} of {StatTimers.Max}";
    }

    private void UpdateMeowControls()
    {
        var approved = _approved.IsChecked == true;
        var email = MeowDbStatusRules.IsEmail(_contact.Text);
        _enabled.IsEnabled = approved && email;
        _contactError.Text = email ? "" : _contact.Text.Trim().Length == 0
            ? "An email address is required before meowdb lookups can be switched on."
            : "This doesn't look like an email address.";
        _contactError.Visibility = email ? Visibility.Collapsed : Visibility.Visible;
        if (!_enabled.IsEnabled) _enabled.IsChecked = false;
        _meowStatus.Text = "Status: " + _host.MeowDb.Status switch
        {
            MeowDbStatus.NotApproved => "off — waiting for NiaDB's approval",
            MeowDbStatus.MissingContactDetails => "approved, but your email address is missing",
            MeowDbStatus.Blocked => $"paused — meowdb answered {_settings.MeowDb.BlockedStatusCode}",
            MeowDbStatus.Off => "approved, switched off",
            MeowDbStatus.On => "on",
            _ => "",
        };
    }

    private void RefreshWindows()
    {
        _windows.Items.Clear();
        foreach (var w in GameWindowLocator.ListWindows().OrderBy(w => w.ProcessName))
        {
            var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
            text.Inlines.Add(new System.Windows.Documents.Run(w.ProcessName) { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new System.Windows.Documents.Run("   " + w.Title) { Foreground = Palette.TextDim });
            _windows.Items.Add(new ListBoxItem { Content = text, Tag = w });
        }
    }

    // ── Building blocks ────────────────────────────────────────────────────────────────────────────────────

    private static string[] Split(string s) =>
        s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static TextBlock PageTitle(string title) =>
        new() { Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };

    private static UIElement Page(string title, string? intro, params UIElement[] children)
    {
        var stack = new StackPanel { Margin = new Thickness(28, 22, 28, 28), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        stack.Children.Add(PageTitle(title));
        if (intro is not null) stack.Children.Add(Hint(intro));
        stack.Children.Add(new Border { Height = 10 });
        foreach (var c in children) stack.Children.Add(c);
        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static Border Card(string? heading, string? description, params UIElement[] children)
    {
        var stack = new StackPanel();
        if (heading is not null)
            stack.Children.Add(new TextBlock { Text = heading, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        if (description is not null) stack.Children.Add(Hint(description));
        if (heading is not null || description is not null) stack.Children.Add(new Border { Height = 8 });
        foreach (var c in children) stack.Children.Add(c);
        return new Border
        {
            Background = Palette.Surface,
            BorderBrush = Palette.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 16, 18, 16),
            Margin = new Thickness(0, 0, 0, 14),
            Child = stack,
        };
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        Foreground = Palette.TextDim,
        TextWrapping = TextWrapping.Wrap,
        LineHeight = 19,
        Margin = new Thickness(0, 0, 0, 4),
    };

    private static UIElement Field(string label, Control input)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 4, 0, 10) };
        stack.Children.Add(new TextBlock { Text = label, Foreground = Palette.TextDim, Margin = new Thickness(0, 0, 0, 6) });
        stack.Children.Add(input);
        return stack;
    }

    private static UIElement SliderField(string label, Slider slider, Func<double, string> format)
    {
        var value = new TextBlock { Foreground = Palette.Text, FontWeight = FontWeights.SemiBold, Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) => value.Text = format(e.NewValue);
        value.Text = format(slider.Value);
        var name = new TextBlock { Text = label, Foreground = Palette.TextDim, Width = 90, VerticalAlignment = VerticalAlignment.Center };
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 8) };
        DockPanel.SetDock(name, Dock.Left);
        DockPanel.SetDock(value, Dock.Right);
        row.Children.Add(name);
        row.Children.Add(value);
        row.Children.Add(slider);
        return row;
    }

    private static void RadioOption(RadioButton radio, string title, string description)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
        content.Children.Add(new TextBlock { Text = description, Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        radio.Content = content;
        radio.GroupName = "display";
        radio.Margin = new Thickness(0, 4, 0, 8);
    }

    private static UIElement Bullets(params string[] lines)
    {
        var stack = new StackPanel();
        foreach (var line in lines)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 4) };
            var dot = new Ellipse { Width = 6, Height = 6, Fill = Palette.Accent, Margin = new Thickness(2, 7, 12, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            row.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Text });
            stack.Children.Add(row);
        }
        return stack;
    }
}
