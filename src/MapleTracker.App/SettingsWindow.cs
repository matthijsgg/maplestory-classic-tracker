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
using MapleTracker.App.Overlay;
using MapleTracker.Core;
using MapleTracker.Core.CozyMarkets;
using MapleTracker.Core.Hotkeys;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using MapleTracker.Core.Updates;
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
/// <param name="Actions">The same actions as the tray menu and the hotkeys.</param>
/// <param name="Refresh">A setting that changes the numbers was changed: show them again now.</param>
/// <param name="ApplyDisplay">Settings that change the panels or the stats window were saved.</param>
/// <param name="ApplyHotkeys">The hotkeys were saved: register them again.</param>
/// <param name="HotkeysInUse">Actions whose hotkey another program already has.</param>
/// <param name="SuspendHotkeys">While a hotkey box has focus, the hotkeys are off so it can record any combination.</param>
/// <param name="GoalsChanged">A goal was added or removed, or an item excluded: save goals.json.</param>
/// <param name="GameData">The game data, once loaded.</param>
/// <param name="LoadGameData">Load the game data (in the background), e.g. once downloading is switched on.</param>
/// <param name="History">The saved sessions (read once, again after a session ends).</param>
/// <param name="CozyMarkets">Free Market prices from Cozy Markets: its world, switch and status.</param>
/// <param name="SetCozyKey">Store a new Cozy Markets key (encrypted) and try it; null removes it.</param>
/// <param name="RefreshFreeMarket">Download Cozy Markets' prices if due (true: now).</param>
internal sealed record SettingsHost(
    AppActions Actions,
    PriceBook Prices,
    Func<GameDataStore?> GameData,
    GameDataClient GameDataClient,
    Action LoadGameData,
    CozyMarketsClient CozyMarkets,
    Action<string?> SetCozyKey,
    Action<bool> RefreshFreeMarket,
    Func<TrackerSession> Session,
    Action Save,
    Action Refresh,
    Action ApplyDisplay,
    Action<IReadOnlyList<TimerSlot>> ArrangeTimers,
    CharacterLevel Level,
    Action ApplyHotkeys,
    Func<IReadOnlySet<string>> HotkeysInUse,
    Action<bool> SuspendHotkeys,
    GoalBook Goals,
    Action GoalsChanged,
    Func<SessionHistory.Result> History,
    UpdateClient Updates,
    Action CheckForUpdates,
    Action OfferUpdate);

/// <summary>What changes every second: shown live on the Overview, Maps, History and Goals tabs.</summary>
internal sealed record LiveView(
    SessionSnapshot Snapshot,
    DateTimeOffset SessionStarted,
    IReadOnlyList<StatTimerSnapshot> Timers,
    EngineStatus? Status,
    LevelEta Eta,
    RateHistory Trends,
    IReadOnlyList<GoalProgress> Goals,
    string? Accuracy = null);

/// <summary>
/// The main window: opens when MapleTracker starts and shows whether the game is being read. Six tabs: Overview, Maps,
/// History and Goals show what is tracked and update live; Prices holds your prices and Cozy Markets' Free Market
/// prices; Settings holds everything else, in sections (<see cref="SettingsSections"/>). Privacy opens from the footer,
/// and a new version shows as a button in the header. Closing it
/// exits MapleTracker (the tray icon stays while it runs). Settings apply when saved, and closing with unsaved
/// changes asks first; the toggles that are also in the tray menu (where to show the stats, compact panels,
/// auto-pause, diagnostics) apply at once, like there.
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SettingsHost _host;
    private readonly ObservableCollection<PriceRow> _priceRows = new();
    private readonly TabControl _tabs = new();

    // Header and footer.
    private readonly Border _statusPill = new() { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 4, 12, 4), VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _statusDot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 };
    private readonly Button _arrangeButton = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 6) };
    private readonly TextBlock _footerText = new() { Foreground = Palette.TextMuted, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _saveButton = new() { Content = "Save", MinWidth = 96, IsDefault = true };
    private readonly Button _revertButton = new() { Content = "Revert", MinWidth = 86, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _updateBadge = new() { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };

    // Display.
    private readonly RadioButton _showPanels = new();
    private readonly RadioButton _showWindow = new();
    private readonly RadioButton _showBoth = new();
    private readonly CheckBox _windowTopmost = new() { Content = "Keep the stats window on top of other windows" };
    private readonly List<(string Id, CheckBox Box)> _sectionBoxes = new();
    private readonly Slider _opacity = new() { Minimum = 0.2, Maximum = 1, SmallChange = 0.05, LargeChange = 0.1, IsSnapToTickEnabled = true, TickFrequency = 0.05 };
    private readonly Slider _fontSize = new() { Minimum = 10, Maximum = 18, SmallChange = 1, LargeChange = 1, IsSnapToTickEnabled = true, TickFrequency = 1 };
    private readonly Slider _hudDrops = new()
    {
        Minimum = Core.Settings.OverlaySettings.MinHudDrops, Maximum = Core.Settings.OverlaySettings.MaxHudDrops,
        SmallChange = 1, LargeChange = 1, IsSnapToTickEnabled = true, TickFrequency = 1,
    };
    private readonly Segmented<bool> _hudStyle = new((true, "HUD: one card"), (false, "A panel per section"));
    private readonly Segmented<bool> _hudDropIcons = new((true, "Icons"), (false, "A list with names"));
    private readonly CheckBox _compact = new() { Content = "Compact panels: one short line each, no title", Margin = new Thickness(0, 10, 0, 6) };
    private readonly CheckBox _strip = new() { Content = "…all in one strip", Margin = new Thickness(28, 0, 0, 6) };
    private readonly CheckBox _trends = new() { Content = "Show trend lines (the last hour of EXP/h and mesos/h)", Margin = new Thickness(0, 10, 0, 8) };
    private readonly Segmented<LevelEtaBasis> _etaBasis = new(
        (LevelEtaBasis.Recent, "Last 5 minutes"), (LevelEtaBasis.Session, "Session"),
        (LevelEtaBasis.Timer1, "Timer 1"), (LevelEtaBasis.Timer2, "Timer 2"));
    private readonly Segmented<RateWindow> _rateWindow = new(
        (RateWindow.Recent, "Last 5 minutes"), (RateWindow.Hour, "Last hour"), (RateWindow.Session, "Session"));

    // Stream view.
    private readonly CheckBox _streamOn = new() { Content = "Write the stream view files", Margin = new Thickness(0, 4, 0, 8) };
    private readonly List<(string Id, CheckBox Box)> _streamBoxes = new();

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
    private readonly CheckBox _leaveOutConsumables = new() { Content = "Remove consumables from profit", Margin = new Thickness(0, 10, 0, 2) };

    // Game data and monsters.
    private readonly TextBlock _gameDataStatus = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly CheckBox _gameDataOn = new() { Content = "Download game data from maplestory.io (applies at once)", Margin = new Thickness(0, 0, 0, 6) };
    private readonly DataGrid _monsterGrid = new();
    private readonly TextBlock _monsterStatus = new() { Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap };

    private readonly TextBox _monsterFilter = new();

    // Settings: the sections' headings, to jump to.
    private readonly Dictionary<string, FrameworkElement> _sections = new();
    private ScrollViewer _settingsPage = null!;

    // Troubleshooting: diagnostics, applied at once like the tray menu.
    private readonly CheckBox _diag = new() { Content = "Diagnostics: save a log and screenshots (applies at once)", Margin = new Thickness(0, 4, 0, 6) };
    private readonly CheckBox _record = new() { Content = "Record the pickup log for 3 minutes (applies at once)", Margin = new Thickness(0, 6, 0, 6) };

    private readonly DispatcherTimer _watch;
    private EngineStatus? _status;
    private LiveView? _live;
    private bool _syncing;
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
        Theme.UseTabularNumbers(this);
        Foreground = Palette.Text;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        UseLayoutRounding = true;

        _tabs.Items.Add(new TabItem { Header = "Overview", Content = OverviewPage() });
        _tabs.Items.Add(new TabItem { Header = "Maps", Content = MapsPage() });
        _tabs.Items.Add(new TabItem { Header = "History", Content = HistoryPage() });
        _tabs.Items.Add(new TabItem { Header = "Goals", Content = GoalsPage() });
        _tabs.Items.Add(new TabItem { Header = "Prices", Content = PricesPage() });
        _tabs.Items.Add(new TabItem { Header = "Settings", Content = SettingsPage() });
        // Not in the menu: opened from the footer.
        _tabs.Items.Add(new TabItem { Header = "Privacy", Content = PrivacyPage(), Visibility = Visibility.Collapsed });
        Scrolling.EnableSwipe(this);

        var root = new DockPanel();
        var header = Header();
        var footer = Footer();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(footer);
        root.Children.Add(_tabs);
        Content = root;
        _tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != _tabs) return;
            UpdateFooter();
            if (_live is { } live) ShowLive(live, tabChanged: true);
        };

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
        if (tab is not null) SelectTab(tab);
        Activate();
    }

    /// <summary>What the tracker is doing; null while it starts.</summary>
    public void SetStatus(EngineStatus? status)
    {
        _status = status;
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
        _statusPill.ToolTip = status is { Window: { } w } ? $"{w.Window.ProcessName} — {w.Window.Title}" : "Pick the game's window in Settings → Game window if it isn't found.";
        SyncState();
    }

    /// <summary>
    /// The toggles that are also in the tray menu and on hotkeys (arrange mode, where to show the stats, compact,
    /// auto-pause, diagnostics) follow what was switched there.
    /// </summary>
    public void SyncState()
    {
        var a = _host.Actions;
        _syncing = true;
        var hud = a.Hud();
        foreach (var button in new[] { _arrangeButton, _ovArrange })
        {
            button.Content = a.EditMode() ? "Done" : hud ? "Move the HUD" : "Arrange panels";
            button.IsEnabled = a.Display() != StatsDisplay.Window;
            button.ToolTip = (hud ? "Drag the HUD" : "Drag the panels") + " over the game; it then stays put relative to the game window." +
                             (a.HotkeyText(HotkeyActions.Arrange) is { } key ? $" Hotkey: {key}." : "");
            if (a.EditMode()) button.Style = Theme.Style("AccentButton");
            else button.ClearValue(StyleProperty);
        }
        var display = a.Display();
        _showPanels.IsChecked = display == StatsDisplay.Panels;
        _showWindow.IsChecked = display == StatsDisplay.Window;
        _showBoth.IsChecked = display == StatsDisplay.Both;
        _ovDisplay.Value = display;
        _hudStyle.Value = _ovStyle.Value = hud;
        _hudStyle.IsEnabled = _ovStyle.IsEnabled = display != StatsDisplay.Window;
        _compact.IsChecked = _ovCompact.IsChecked = a.Compact();
        _compact.IsEnabled = _ovCompact.IsEnabled = display != StatsDisplay.Window;
        _compact.Content = hud ? "Fold the HUD to one line" : "Compact panels: one short line each, no title";
        _ovCompact.Content = hud ? "Fold" : "Compact";
        _ovCompact.ToolTip = hud ? "The HUD as one line: EXP/h, profit/h and drops." : "Each panel as one short line with its main number.";
        _strip.Visibility = hud ? Visibility.Collapsed : Visibility.Visible;
        _strip.IsEnabled = a.Compact() && display != StatsDisplay.Window;
        _rateWindow.Value = a.RateWindow();
        _autoPause.IsChecked = _ovAutoPause.IsChecked = a.AutoPause();
        _diag.IsChecked = a.Diagnostics();
        _record.IsChecked = a.Recording();
        _leaveOutConsumables.IsChecked = _settings.Profit.LeaveOutConsumables;
        _syncing = false;
        UpdateIdleControls();
    }

    /// <summary>Once a second: the live tabs show the latest numbers (only the one that is open is redrawn).</summary>
    public void ShowLive(LiveView live, bool tabChanged = false)
    {
        _live = live;
        // The level was read from the screen (or counted up): show it, unless something here is being edited.
        if (_host.Level.Level != _loadedLevel && !_level.IsKeyboardFocused && !IsDirty(commitGridEdit: false)) LoadValues();
        if (!IsVisible || WindowState == WindowState.Minimized) return;
        switch (SelectedTab)
        {
            case "Overview":
                RefreshOverview(live);
                break;
            case "Maps":
                RefreshMaps(live, force: tabChanged);
                break;
            case "History":
                RefreshHistory(live, force: tabChanged);
                break;
            case "Goals":
                RefreshGoals(live, rebuild: tabChanged);
                break;
        }
    }

    /// <summary>A session ended: the history (Maps, History tabs) is read again.</summary>
    public void HistoryChanged()
    {
        _mapsShownAt = DateTime.MinValue;
        _historyShownAt = DateTime.MinValue;
    }

    private string SelectedTab => (_tabs.SelectedItem as TabItem)?.Header as string ?? "";

    /// <summary>
    /// Open a tab, or a section of the Settings tab ("Timers", "Hotkeys", …). The old tab names still work: "FM prices"
    /// opens Prices, "Monsters" opens Maps, "Game data" and "Updates" open their sections in Settings.
    /// </summary>
    private void SelectTab(string header)
    {
        header = header switch
        {
            "FM prices" => "Prices",
            "Monsters" => "Maps",
            _ => header,
        };
        if (_tabs.Items.OfType<TabItem>().FirstOrDefault(t => (string)t.Header == header) is { } item)
        {
            _tabs.SelectedItem = item;
            return;
        }
        if (!_sections.ContainsKey(header)) return;
        SelectTab("Settings");
        // After the tab's page is laid out, so the section's place is known.
        Dispatcher.InvokeAsync(() => JumpTo(header), DispatcherPriority.Loaded);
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
        name.Children.Add(new TextBlock { Text = AppInfo.IsReleaseBuild ? $"Classic tracker · v{AppInfo.Version}" : "Classic tracker · development build", FontSize = 11.5, Foreground = Palette.TextMuted });
        brand.Children.Add(name);

        var pill = new StackPanel { Orientation = Orientation.Horizontal };
        pill.Children.Add(_statusDot);
        pill.Children.Add(_statusText);
        _statusPill.Child = pill;

        _updateBadge.Style = Theme.Style("AccentButton");
        _updateBadge.Click += (_, _) => _host.OfferUpdate();

        var row = new DockPanel();
        DockPanel.SetDock(brand, Dock.Left);
        DockPanel.SetDock(_updateBadge, Dock.Right);
        row.Children.Add(brand);
        row.Children.Add(_updateBadge);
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
        var privacy = new Button { Content = "Privacy & your data", Style = Theme.Style("QuietButton"), Margin = new Thickness(0, 0, 12, 0) };
        privacy.Click += (_, _) => SelectTab("Privacy");

        var row = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        DockPanel.SetDock(privacy, Dock.Left);
        row.Children.Add(buttons);
        row.Children.Add(privacy);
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

    /// <summary>The tabs that hold no settings: no Save there, unless another tab has unsaved changes.</summary>
    private static readonly HashSet<string> LiveTabs = ["Overview", "Maps", "History", "Goals", "Privacy"];

    private void UpdateFooter()
    {
        var dirty = IsDirty(commitGridEdit: false);
        var clash = HotkeyClash();
        _saveButton.IsEnabled = dirty && clash is null;
        _revertButton.IsEnabled = dirty;
        var buttons = LiveTabs.Contains(SelectedTab) && !dirty ? Visibility.Collapsed : Visibility.Visible;
        _saveButton.Visibility = _revertButton.Visibility = buttons;
        if (clash is not null && dirty)
        {
            _footerText.Text = clash;
            _footerText.Foreground = Palette.Bad;
        }
        else if (dirty)
        {
            _footerText.Text = LiveTabs.Contains(SelectedTab) ? "You have unsaved changes on the Prices or Settings tab." : "You have unsaved changes.";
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

    private UIElement[] DisplayCards()
    {
        RadioOption(_showPanels, "Panels over the game", "Small panels on top of the game window, shown only while the game is in front.");
        RadioOption(_showWindow, "Stats window", "A normal window you can put on a second screen. It stays visible when the game isn't in front.");
        RadioOption(_showBoth, "Both", "Panels over the game and the stats window.");
        foreach (var (radio, mode) in new[] { (_showPanels, StatsDisplay.Panels), (_showWindow, StatsDisplay.Window), (_showBoth, StatsDisplay.Both) })
            radio.Checked += (_, _) =>
            {
                if (!_syncing) _host.Actions.SetDisplay(mode);
            };
        _windowTopmost.Margin = new Thickness(28, 6, 0, 0);
        var where = Card("Where to show the stats", "Applies at once, like the tray menu.", _showPanels, _showWindow, _showBoth, _windowTopmost);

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

        _arrangeButton.Click += (_, _) => _host.Actions.ToggleEdit();
        _compact.Checked += (_, _) => { if (!_syncing) _host.Actions.SetCompact(true); };
        _compact.Unchecked += (_, _) => { if (!_syncing) _host.Actions.SetCompact(false); };
        _hudStyle.Changed += on => { if (!_syncing) _host.Actions.SetHud(on); };
        var look = Card("Over the game", null,
            Field("Show", _hudStyle),
            Field("HUD drops as", _hudDropIcons),
            SliderField("HUD drops", _hudDrops, v => $"{v:0} items"),
            Hint("The HUD shows EXP/h, profit, mesos and your drops in one card; kills and goals are in the stats window. " +
                 "Panels show every section, each in its own panel."),
            SliderField("Opacity", _opacity, v => $"{v * 100:0}%"),
            SliderField("Text size", _fontSize, v => $"{v:0} px"),
            _arrangeButton,
            Hint("Press it, drag, then press Done. Snaps to a grid and other panels; hold Alt to place freely."),
            _compact,
            _strip,
            Hint("Applies at once; also in the tray menu and on a hotkey. Compact panels keep their own places."),
            _trends,
            Field("Rates in the panels (EXP/h, mesos/h, profit/h)", _rateWindow),
            Hint("Applies at once (also on a hotkey). Last 5 minutes reacts fast but jumps with one good drop; the last " +
                 "hour is steadier and still follows a change of map; the session is the steadiest. Until an hour has " +
                 "been played, the last hour is the whole session. The stats window shows all three."),
            Field("Time to next level is based on", _etaBasis),
            Hint("Last 5 minutes reacts fast; the session is steadier; a timer uses the spot you are timing."));
        _rateWindow.Changed += w => { if (!_syncing) _host.Actions.SetRateWindow(w); };

        var streamSections = new UniformGrid { Columns = 2 };
        foreach (var (id, title) in Overlay.StatsContent.Sections)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Palette.SectionAccent(id), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            label.Children.Add(new TextBlock { Text = title });
            var box = new CheckBox { Content = label, Margin = new Thickness(0, 4, 12, 4) };
            _streamBoxes.Add((id, box));
            streamSections.Children.Add(box);
        }
        var openStream = new Button { Content = "Open stream folder", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 6) };
        openStream.Click += (_, _) => _host.Actions.OpenStreamFolder();
        var stream = Card("Stream view (OBS)",
            "Shows your stats on stream without capturing the panels: MapleTracker writes them to files in the data " +
            "folder's 'stream' folder once a second, and OBS reads them. Nothing is sent anywhere.",
            _streamOn, streamSections, openStream,
            Hint("OBS, styled: add a Browser source, tick \"Local file\" and pick stream.html (width 420, height 200). " +
                 "Add ?row to the file name for one line, ?size=20 for bigger text, ?bare for no background. The box " +
                 "fades when MapleTracker isn't running."),
            Hint("OBS, plain: add a Text (GDI+) source, tick \"Read from file\" and pick stream.txt."));

        _level.TextChanged += (_, _) => UpdateLevelNote();
        _levelConfirm.Click += (_, _) =>
        {
            _host.Level.Set(_host.Level.Level);
            _host.Save();
            UpdateLevelNote();
        };
        _autoPause.Checked += (_, _) => { if (!_syncing) _host.Actions.SetAutoPause(true); };
        _autoPause.Unchecked += (_, _) => { if (!_syncing) _host.Actions.SetAutoPause(false); };
        _idleMinutes.TextChanged += (_, _) => UpdateIdleControls();
        var autoPause = Card("Auto-pause", "When nothing happens in the game for a few minutes (no EXP, pickup or map " +
                                           "change), play time and the rates stop counting, back to the last thing that " +
                                           "happened, so standing AFK doesn't drag your EXP/h down. The next kill, pickup or " +
                                           "map change starts them again. On/off applies at once (also in the tray menu, " +
                                           "on the Overview tab and on a hotkey).",
            _autoPause,
            Field($"Idle after (minutes, {AutoPauseSettings.MinMinutes}–{AutoPauseSettings.MaxMinutes})", _idleMinutes), _idleNote,
            _pauseTimers,
            Hint("Off, AFK time counts as play time. Time with the game not in front never counts either way."));

        var character = Card("Character", null,
            Field("Your level", _level), _levelNote, _levelConfirm,
            Hint("Read from the game's status bar (the orange boxes next to \"LV.\") while the game is in front. If that " +
                 "can't be read, type it once: MapleTracker then adds one at every level-up it sees. Sessions are saved " +
                 "with the level, so maps can be compared at your level."),
            _splitByLevel,
            Hint("On: a level-up starts a new line for the map you're on, so each line is one level. Off: one line per " +
                 "map per session, at the level you had when you got there."));

        return [where, shown, look, stream, autoPause, character];
    }

    private UIElement TimersCard()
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
            "party quest separately from the session. Start, pause and reset them on the Overview tab, in the stats window, " +
            "in the tray menu or with hotkeys (see Hotkeys below). " +
            $"Resetting the session doesn't reset them. Up to {StatTimers.Max}; there are none until you add one.",
            _timerRows, add);
        return card;
    }

    private UIElement[] GameWindowCards()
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
        return [match, pick];
    }

    private UIElement PricesPage()
    {
        var add = new Button { Content = "Add items from this session", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        add.Click += (_, _) =>
        {
            foreach (var d in _host.Session().Drops.Entries.Where(d => d.Known))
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
        _priceGrid.Columns.Add(new DataGridTextColumn { Header = "Free Market", Binding = new Binding(nameof(PriceRow.FreeMarketPrice)) { TargetNullValue = "" }, Width = 110, EditingElementStyle = edit });

        var yours = Card("Your prices", null,
            Intro("Prices you type win over the game data and Cozy Markets.",
                "An NPC sell price typed here wins over the game data's, a Free Market price over Cozy Markets'. NPC buy " +
                "prices of potions give what they cost. Select a row and press Delete to remove it."),
            add, new Border { Height = 8 }, _priceGrid);

        var valued = Card("How items are valued", null, ValueChoices(), LeaveOutConsumables());

        var files = Card("Import and export", null,
            CsvImportExport(),
            Hint("Import CSV adds items from a file (columns Name, NpcSell, NpcBuy, FmPrice; all but Name optional) or " +
                 "updates the ones already here; Export CSV saves the list in the same format."),
            ConsumablesImportExport(),
            Hint("The potion & food CSV (columns Name, Type, HP, MP, Buffs, Minutes, NpcSell, Shops) fills in what this " +
                 "list leaves empty; it's saved right away. An item sold in several shops costs what the shop you last " +
                 "restocked at asks."));

        var cozy = SectionHeading("Free Market prices (Cozy Markets)");
        var cozyIntro = Hint("What items usually sell for, worked out from real player shops. Everything here applies at once.");

        // The page scrolls; each table is about as tall as the window, so on a small screen it still shows a
        // screenful of rows (Scrolling.Nest).
        var page = Page("Prices", (UIElement?)null, [yours, valued, files, cozy, cozyIntro, .. FreeMarketCards()]);
        Scrolling.Nest(page, _priceGrid, reserve: 90);
        Scrolling.Nest(page, _fmGrid, reserve: 150);
        return page;
    }

    /// <summary>
    /// "Remove consumables from profit": applies at once (profit, overlay, goals and the map list follow it), like the
    /// toggles that are also in the tray menu.
    /// </summary>
    private UIElement LeaveOutConsumables()
    {
        void Set(bool on)
        {
            if (_syncing) return;
            _settings.Profit.LeaveOutConsumables = on;
            _host.Save();
            _host.Refresh();
        }
        _leaveOutConsumables.Checked += (_, _) => Set(true);
        _leaveOutConsumables.Unchecked += (_, _) => Set(false);
        _leaveOutConsumables.IsChecked = _settings.Profit.LeaveOutConsumables;
        var panel = new StackPanel();
        panel.Children.Add(_leaveOutConsumables);
        panel.Children.Add(Hint("Potions and food you pick up don't count as income. They still show under Drops. Applies at once."));
        return panel;
    }

    /// <summary>
    /// What each kind of item counts for in profit, goals and the map list: NPC, FM or Best (FM when it pays more),
    /// per category (docs/MAPLESTORY-IO-PLAN.md, 10b). Applies at once. An item the game data doesn't know counts at NPC;
    /// with FM chosen and no FM price known, NPC.
    /// </summary>
    private UIElement ValueChoices()
    {
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var category in ItemValuation.Categories)
        {
            var choice = new Segmented<ValueChoice>((ValueChoice.Npc, "NPC"), (ValueChoice.FreeMarket, "FM"), (ValueChoice.Best, "Best"))
            {
                Value = _settings.Profit.Choice(category),
            };
            choice.Changed += value =>
            {
                if (value == ItemValuation.Default(category)) _settings.Profit.ValueBy.Remove(category);
                else _settings.Profit.ValueBy[category] = value;
                _host.Save();
                _host.Refresh();
            };
            var row = new DockPanel { Margin = new Thickness(0, 0, 16, 4) };
            DockPanel.SetDock(choice, Dock.Right);
            row.Children.Add(choice);
            row.Children.Add(new TextBlock { Text = ItemValuation.Label(category), VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.TextDim, TextTrimming = TextTrimming.CharacterEllipsis });
            grid.Children.Add(row);
        }
        var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(new TextBlock { Text = "Count items at", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(grid);
        panel.Children.Add(Hint("Best: the Free Market price when it pays more than an NPC. With FM chosen and no FM price known, the NPC price counts. Applies at once."));
        return panel;
    }

    /// <summary>
    /// Items and their NPC prices from a CSV file (<see cref="PriceCsv"/>): a new name is added to the grid, a name
    /// already there gets the prices the file fills in (an empty cell keeps the price it had). Like "Add items from
    /// this session", nothing is kept until Save. Export writes the grid as such a file, as a starting point.
    /// </summary>
    private UIElement CsvImportExport()
    {
        var status = new TextBlock { Foreground = Palette.TextDim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
        var separator = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ListSeparator is ";" ? ';' : ',';

        var import = new Button { Content = "Import CSV…", Margin = new Thickness(0, 0, 8, 0) };
        import.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Items and prices (CSV with columns Name, NpcSell, NpcBuy, FmPrice)",
                Filter = "CSV or text (*.csv;*.txt;*.tsv)|*.csv;*.txt;*.tsv|All files|*.*",
            };
            if (dialog.ShowDialog(this) != true) return;
            PriceCsvResult result;
            try
            {
                result = PriceCsv.Parse(System.IO.File.ReadAllText(dialog.FileName));
            }
            catch (System.IO.IOException ex)
            {
                MessageBox.Show(this, ex.Message, "MapleTracker", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _priceGrid.CommitEdit(DataGridEditingUnit.Row, true);
            int added = 0, updated = 0;
            foreach (var r in result.Rows)
            {
                var row = _priceRows.LastOrDefault(p => string.Equals(p.Item.Trim(), r.Name, StringComparison.OrdinalIgnoreCase));
                if (row is null)
                {
                    _priceRows.Add(new PriceRow { Item = r.Name, NpcSellPrice = r.NpcSellPrice, NpcBuyPrice = r.NpcBuyPrice, FreeMarketPrice = r.FreeMarketPrice });
                    added++;
                    continue;
                }
                if ((r.NpcSellPrice is { } sell && sell != row.NpcSellPrice) || (r.NpcBuyPrice is { } buy && buy != row.NpcBuyPrice) ||
                    (r.FreeMarketPrice is { } fm && fm != row.FreeMarketPrice))
                    updated++;
                row.NpcSellPrice = r.NpcSellPrice ?? row.NpcSellPrice;
                row.NpcBuyPrice = r.NpcBuyPrice ?? row.NpcBuyPrice;
                row.FreeMarketPrice = r.FreeMarketPrice ?? row.FreeMarketPrice;
            }
            _priceGrid.Items.Refresh();
            UpdateFooter();

            var file = System.IO.Path.GetFileName(dialog.FileName);
            status.Text = result.Rows.Count == 0
                ? $"Nothing read from {file}."
                : $"{file}: {added} added, {updated} updated, {result.Rows.Count - added - updated} unchanged. Press Save to keep them.";
            if (result.Problems.Count > 0)
            {
                const int shown = 15;
                var lines = string.Join("\n", result.Problems.Take(shown)) +
                            (result.Problems.Count > shown ? $"\n… and {result.Problems.Count - shown} more" : "");
                MessageBox.Show(this, $"Some of {file} couldn't be read:\n\n{lines}\n\n" +
                                      $"Expected a first line naming the columns, e.g. {PriceCsv.NameColumn}{separator}{PriceCsv.SellColumn}{separator}{PriceCsv.BuyColumn}, " +
                                      "then one item per line with whole mesos.",
                    "MapleTracker", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };

        var export = new Button { Content = "Export CSV…" };
        export.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save the item list as CSV",
                Filter = "CSV (*.csv)|*.csv",
                FileName = "maple-prices.csv",
            };
            if (dialog.ShowDialog(this) != true) return;
            _priceGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var prices = _priceRows.Where(r => !string.IsNullOrWhiteSpace(r.Item))
                .Select(r => new ItemPrice(r.Item.Trim(), r.NpcSellPrice, r.NpcBuyPrice, r.FreeMarketPrice, PriceSource.Manual));
            try
            {
                // With a BOM, so Excel reads names with accents or apostrophes right.
                System.IO.File.WriteAllText(dialog.FileName, PriceCsv.Write(prices, separator), new System.Text.UTF8Encoding(true));
                status.Text = $"Saved {System.IO.Path.GetFileName(dialog.FileName)}.";
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex.Message, "MapleTracker", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };

        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(import, Dock.Left);
        DockPanel.SetDock(export, Dock.Left);
        row.Children.Add(import);
        row.Children.Add(export);
        row.Children.Add(status);
        return row;
    }

    /// <summary>
    /// The potion and food list (<see cref="ConsumableCsv"/>): name, type, HP/MP, buffs, NPC sell price and the shops
    /// selling it. Imported straight into consumables.json (saved at once, no grid to stage it in); Export writes it
    /// back as a starting point for editing. Prices typed in the grid above win over it.
    /// </summary>
    private UIElement ConsumablesImportExport()
    {
        var status = new TextBlock { Foreground = Palette.TextDim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
        var separator = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ListSeparator is ";" ? ';' : ',';
        string Known()
        {
            var items = _host.Prices.Consumables?.Items ?? [];
            if (items.Count == 0) return "No potions or food imported yet.";
            var shops = items.Count(i => i.Shops.Count > 0);
            return $"{items.Count(i => i.Kind == ConsumableKind.Potion)} potions and {items.Count(i => i.Kind == ConsumableKind.Food)} food known, " +
                   $"{shops} with shops.";
        }

        var import = new Button { Content = "Import potions & food CSV…", Margin = new Thickness(0, 0, 8, 0) };
        import.Click += (_, _) =>
        {
            if (_host.Prices.Consumables is not { } catalog) return;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Potions and food (CSV with columns Name, Type, HP, MP, Buffs, Minutes, NpcSell, Shops)",
                Filter = "CSV or text (*.csv;*.txt;*.tsv)|*.csv;*.txt;*.tsv|All files|*.*",
            };
            if (dialog.ShowDialog(this) != true) return;
            ConsumableCsvResult result;
            try
            {
                result = ConsumableCsv.Parse(System.IO.File.ReadAllText(dialog.FileName));
            }
            catch (System.IO.IOException ex)
            {
                MessageBox.Show(this, ex.Message, "MapleTracker", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var file = System.IO.Path.GetFileName(dialog.FileName);
            var (added, updated) = result.Rows.Count > 0 ? catalog.Import(result.Rows) : (0, 0);
            status.Text = result.Rows.Count == 0
                ? $"Nothing read from {file}."
                : $"{file}: {added} added, {updated} updated, {result.Rows.Count - added - updated} unchanged. {Known()}";
            if (result.Problems.Count > 0)
            {
                const int shown = 15;
                var lines = string.Join("\n", result.Problems.Take(shown)) +
                            (result.Problems.Count > shown ? $"\n… and {result.Problems.Count - shown} more" : "");
                MessageBox.Show(this, $"Some of {file} couldn't be read:\n\n{lines}\n\n" +
                                      $"Expected a first line naming the columns, e.g. {ConsumableCsv.NameColumn}{separator}{ConsumableCsv.TypeColumn}{separator}" +
                                      $"{ConsumableCsv.HpColumn}{separator}{ConsumableCsv.MpColumn}{separator}{ConsumableCsv.SellColumn}{separator}{ConsumableCsv.ShopsColumn}, " +
                                      "then one item per line. Shops are \"map: price\" separated by |.",
                    "MapleTracker", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };

        var export = new Button { Content = "Export…" };
        export.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save the potion and food list as CSV",
                Filter = "CSV (*.csv)|*.csv",
                FileName = "maple-potions-food.csv",
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                // With a BOM, so Excel reads names with apostrophes right.
                System.IO.File.WriteAllText(dialog.FileName,
                    ConsumableCsv.Write(_host.Prices.Consumables?.Items ?? [], separator), new System.Text.UTF8Encoding(true));
                status.Text = $"Saved {System.IO.Path.GetFileName(dialog.FileName)}.";
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex.Message, "MapleTracker", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };

        status.Text = Known();
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(import, Dock.Left);
        DockPanel.SetDock(export, Dock.Left);
        row.Children.Add(import);
        row.Children.Add(export);
        row.Children.Add(status);
        return row;
    }

    /// <summary>
    /// The monsters in the game data (<see cref="GameDataStore"/>), to look up, at the bottom of the Maps tab. Kills are
    /// named from the monsters that spawn on the map you're on; nothing to import. EXP shows for monsters whose details
    /// are on this PC already.
    /// </summary>
    private UIElement MonstersCard()
    {
        _monsterGrid.AutoGenerateColumns = false;
        _monsterGrid.IsReadOnly = true;
        _monsterGrid.CanUserAddRows = false;
        _monsterGrid.HeadersVisibility = DataGridHeadersVisibility.Column;
        _monsterGrid.Columns.Add(new DataGridTextColumn { Header = "Monster", Binding = new Binding(nameof(MonsterRow.Name)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _monsterGrid.Columns.Add(new DataGridTextColumn { Header = "Level", Binding = new Binding(nameof(MonsterRow.Level)), Width = 70 });
        _monsterGrid.Columns.Add(new DataGridTextColumn { Header = "EXP", Binding = new Binding(nameof(MonsterRow.Exp)) { TargetNullValue = "" }, Width = 80 });
        _monsterFilter.TextChanged += (_, _) => ShowMonsters();
        _monsterStatus.Margin = new Thickness(0, 0, 0, 8);
        ShowMonsters();
        return Card("Monsters",
            "Kills are named from the monsters that spawn on the map you're on, with the EXP each gives a solo player. " +
            "They come from the game data (Settings → Game data); there is nothing to import. EXP shows here for the " +
            "monsters of maps you have visited.",
            Field("Find a monster", _monsterFilter), _monsterStatus, _monsterGrid);
    }

    /// <summary>A line of the monster list.</summary>
    public sealed record MonsterRow(string Name, int Level, long? Exp);

    private void ShowMonsters()
    {
        if (_host.GameData() is not { } data)
        {
            _monsterGrid.ItemsSource = null;
            _monsterStatus.Text = "No game data loaded yet.";
            return;
        }
        var find = _monsterFilter.Text.Trim();
        _monsterGrid.ItemsSource = data.Mobs
            .Where(m => find.Length == 0 || m.Name.Contains(find, StringComparison.OrdinalIgnoreCase))
            .Select(m => new MonsterRow(m.Name, m.Level, data.KnownMob(m.Id)?.Exp))
            .OrderBy(m => m.Level).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        _monsterStatus.Text = $"{data.Mobs.Count} monsters in Classic World {data.Version}. {GameDataClient.Attribution}";
    }

    /// <summary>The game data was loaded, or its status changed (switched, blocked).</summary>
    public void GameDataChanged()
    {
        ShowMonsters();
        UpdateGameDataControls();
    }

    /// <summary>
    /// maplestory.io: the switch (applies at once, nothing is sent while off), which build is used and since when, and
    /// what happens on the network.
    /// </summary>
    private UIElement[] GameDataCards()
    {
        _gameDataOn.Checked += (_, _) => SetGameData(true);
        _gameDataOn.Unchecked += (_, _) => SetGameData(false);
        var status = Card(null, null, _gameDataStatus, _gameDataOn, Hint(
            "Monsters and their EXP per map (to name your kills), what NPCs pay for items, real item names (to fix " +
            "misread pickups) and potion data come from maplestory.io, which serves the Classic World game files. " +
            "MapleTracker picks the newest release build at every start (never a beta). Off, nothing is sent; what is " +
            "already on this PC is still used."));
        var network = Card("What is sent", null, Bullets(
            "only GET requests to https://maplestory.io/api/, one at a time, at least a second apart",
            $"a User-Agent naming this program and its project page ({AppInfo.ProjectUrl}); no email or anything about you",
            "a first start sends a handful of requests (the build list and three lists); a map, monster or item the first time it's met, one each",
            "every answer is kept on this PC for good (a build's data never changes) and never asked for again",
            "if maplestory.io answers 429 or 403, MapleTracker stops asking until it starts again"));
        var open = new Button { Content = "Open cache folder", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        open.Click += (_, _) =>
        {
            System.IO.Directory.CreateDirectory(GameDataClient.DefaultCacheRoot);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{GameDataClient.DefaultCacheRoot}\"") { UseShellExecute = true });
        };
        var cache = Card("Cache", "Each build has its own folder; an older build's is removed once a newer one has loaded.",
            new TextBox { Text = GameDataClient.DefaultCacheRoot, IsReadOnly = true }, open);
        UpdateGameDataControls();
        return [status, Details("What is sent, and the cache", network, cache), Hint($"{GameDataClient.Attribution} — {GameDataClient.AttributionUrl}")];
    }

    private void SetGameData(bool on)
    {
        if (_syncing) return;
        _host.GameDataClient.SetEnabled(on);
        if (on) _host.LoadGameData();
        UpdateGameDataControls();
    }

    private void UpdateGameDataControls()
    {
        var client = _host.GameDataClient;
        var data = _host.GameData();
        var version = data?.Version ?? _settings.GameData.Version;
        var checkedAt = _settings.GameData.VersionCheckedAt;
        var build = version is null ? "no build picked yet"
            : $"Classic World {version}" + (checkedAt is { } at ? $", checked {Format.Ago(at)}" : "");
        _gameDataStatus.Text = client.Status switch
        {
            GameDataStatus.Blocked => $"Game data: {build}. maplestory.io answered {client.BlockedStatusCode}: paused until MapleTracker starts again.",
            GameDataStatus.Off => $"Game data: {build}. Downloading is off; what is on this PC is used.",
            _ when data is null => $"Game data: {build}. Loading…",
            _ => $"Game data: {build}.",
        };
        _gameDataStatus.Foreground = client.Status == GameDataStatus.Blocked ? Palette.Bad : Palette.Text;
        var was = _syncing;
        _syncing = true;
        _gameDataOn.IsChecked = _settings.GameData.Enabled;
        _syncing = was;
    }

    /// <summary>The Settings tab's sections, in order: each is also a place the tray menu and SelectTab can open.</summary>
    private static readonly string[] SettingsSections =
        ["Display", "Timers", "Hotkeys", "Game window", "Game data", "Updates", "Troubleshooting"];

    /// <summary>
    /// Everything that is set once, on one page: the sections that used to be tabs of their own. A row of buttons at
    /// the top jumps to each.
    /// </summary>
    private UIElement SettingsPage()
    {
        var parts = new Dictionary<string, (string? Intro, UIElement[] Cards)>
        {
            ["Display"] = ("How and where MapleTracker shows what it tracks.", DisplayCards()),
            ["Timers"] = (null, new[] { TimersCard() }),
            ["Hotkeys"] = ("Click a box and press the combination you want, then Save.", HotkeysCards()),
            ["Game window"] = ("Only needed when the game isn't found.", GameWindowCards()),
            ["Game data"] = (null, GameDataCards()),
            ["Updates"] = (null, UpdatesCards()),
            ["Troubleshooting"] = (null, new[] { DiagnosticsCard() }),
        };

        var jump = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var children = new List<UIElement> { jump };
        foreach (var name in SettingsSections)
        {
            var button = new Button { Content = name, Style = Theme.Style("QuietButton"), Margin = new Thickness(0, 0, 6, 6) };
            button.Click += (_, _) => JumpTo(name);
            jump.Children.Add(button);

            var heading = SectionHeading(name);
            _sections[name] = heading;
            children.Add(heading);
            var (intro, cards) = parts[name];
            if (intro is not null) children.Add(Hint(intro));
            children.AddRange(cards);
        }

        _settingsPage = Page("Settings", "Changes apply when you press Save, unless they say they apply at once.", children.ToArray());
        Scrolling.Nest(_settingsPage, _windows);
        return _settingsPage;
    }

    /// <summary>Scroll the Settings tab so a section's heading is at the top.</summary>
    private void JumpTo(string section)
    {
        if (!_sections.TryGetValue(section, out var heading) || _settingsPage.Content is not UIElement content) return;
        var y = heading.TranslatePoint(new Point(), content).Y;
        _settingsPage.ScrollToVerticalOffset(Math.Max(0, y - 8));
    }

    private UIElement PrivacyPage()
    {
        var never = Card("What MapleTracker never does", null, Bullets(
            "read or change game memory or files, or inject anything into the game",
            "send keystrokes, clicks or any other input to the game",
            "upload anything: it only downloads game data from maplestory.io (Settings → Game data; can be switched off), " +
            "Free Market prices from cozy.markets with your own key (Prices tab), and new versions of itself from " +
            "GitHub (Settings → Updates; only when you choose to update)"));
        var does = Card("What it does", null, Hint(
            "It copies the game window's pixels from the screen about once a second while the game is in front, and " +
            "reads text from them with Windows' built-in OCR, on this PC."));
        var open = new Button { Content = "Open data folder", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        open.Click += (_, _) => _host.Actions.OpenDataFolder();
        var data = Card("Your data", "Settings, prices, goals and the session log stay on this PC, in:",
            new TextBox { Text = AppInfo.SettingsDirectory, IsReadOnly = true }, open);
        var back = new Button { Content = "Diagnostics are in Settings → Troubleshooting", Style = Theme.Style("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left };
        back.Click += (_, _) => SelectTab("Troubleshooting");
        return Page("Privacy", "What MapleTracker does and doesn't do on your PC and on the network.", never, does, data, back);
    }

    /// <summary>Diagnostics, for Settings → Troubleshooting. Applies at once, like the tray menu.</summary>
    private UIElement DiagnosticsCard()
    {
        _diag.Checked += (_, _) => { if (!_syncing) _host.Actions.SetDiagnostics(true); };
        _diag.Unchecked += (_, _) => { if (!_syncing) _host.Actions.SetDiagnostics(false); };
        _record.Checked += (_, _) => { if (!_syncing) _host.Actions.SetRecording(true); };
        _record.Unchecked += (_, _) => { if (!_syncing) _host.Actions.SetRecording(false); };
        var diagnostics = Card("Diagnostics", "For finding out why something isn't read right. Both write local files in " +
                                              "the data folder; nothing is sent anywhere. Also in the tray menu.",
            _diag,
            Hint("Writes what MapleTracker reads to diag.log every 5 seconds, and saves screenshots of the game window at " +
                 "useful moments (pickups, inventory, potions, new map, level-up) to diag-frames. Each start begins a new " +
                 "diag.log; the one before is kept as diag.previous.log (also when it passes 5 MB). Stays on until you untick it."),
            _record,
            Hint("Saves every read of the pickup log (the picture and what was read) in the 'recordings' folder, to " +
                 "measure and improve reading. Stops by itself after 3 minutes."));
        return diagnostics;
    }

    // ── Values ─────────────────────────────────────────────────────────────────────────────────────────────

    private void LoadValues()
    {
        var o = _settings.Overlay;
        _windowTopmost.IsChecked = o.StatsWindow.Topmost;
        foreach (var (id, box) in _sectionBoxes) box.IsChecked = _host.Actions.IsVisible(id);
        _opacity.Value = o.Opacity;
        _fontSize.Value = o.FontSize;
        _hudDrops.Value = o.HudDrops;
        _hudDropIcons.Value = o.HudDropIcons;
        _strip.IsChecked = o.CompactStrip;
        _trends.IsChecked = o.ShowTrends;
        _etaBasis.Value = o.LevelEta;
        _streamOn.IsChecked = _settings.Stream.Enabled;
        foreach (var (id, box) in _streamBoxes) box.IsChecked = _settings.Stream.Sections.Contains(id);
        var ap = _settings.AutoPause;
        _idleMinutes.Text = ap.IdleMinutes.ToString();
        _pauseTimers.IsChecked = ap.PauseTimers;
        UpdateIdleControls();
        _splitByLevel.IsChecked = _settings.Character.SplitMapsByLevel;
        _loadedLevel = _host.Level.Level;
        _level.Text = _loadedLevel?.ToString() ?? "";
        UpdateLevelNote();

        _timerRows.Children.Clear();
        _timerSlots.Clear();
        var timers = _host.Actions.Timers();
        for (var i = 0; i < timers.Count; i++) AddTimerRow(i, timers[i].Name);
        UpdateTimerControls();
        LoadHotkeys();

        _processNames.Text = string.Join(", ", _settings.GameWindow.ProcessNames);
        _titlePrefixes.Text = string.Join(", ", _settings.GameWindow.TitlePrefixes);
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
        o.StatsWindow.Topmost = _windowTopmost.IsChecked == true;
        o.Opacity = Math.Round(_opacity.Value, 2);
        o.FontSize = Math.Round(_fontSize.Value);
        o.HudDrops = (int)Math.Round(_hudDrops.Value);
        o.HudDropIcons = _hudDropIcons.Value;
        o.CompactStrip = _strip.IsChecked == true;
        o.ShowTrends = _trends.IsChecked == true;
        o.LevelEta = _etaBasis.Value;
        _settings.Stream.Enabled = _streamOn.IsChecked == true;
        _settings.Stream.Sections = _streamBoxes.Where(b => b.Box.IsChecked == true).Select(b => b.Id).ToList();
        foreach (var (id, box) in _sectionBoxes)
            if (_host.Actions.IsVisible(id) != (box.IsChecked == true)) _host.Actions.SetVisible(id, box.IsChecked == true);

        var slots = _timerSlots.Select((s, i) => new TimerSlot(s.From, s.Name.Text.Trim() is { Length: > 0 } n ? n : $"Timer {i + 1}")).ToList();
        o.TimerNames = slots.Select(s => s.Name).ToList();
        _host.ArrangeTimers(slots);

        if (ParseLevel(_level.Text) is { Valid: true, Level: var level } && level != _loadedLevel)
            _host.Level.Set(level);
        _settings.Character.SplitMapsByLevel = _splitByLevel.IsChecked == true;
        if (ParseIdleMinutes(_idleMinutes.Text) is { } minutes) _settings.AutoPause.IdleMinutes = minutes;
        _settings.AutoPause.PauseTimers = _pauseTimers.IsChecked == true;

        _settings.GameWindow.ProcessNames = Split(_processNames.Text).ToList();
        _settings.GameWindow.TitlePrefixes = Split(_titlePrefixes.Text).ToList();

        var prices = _host.Prices;
        foreach (var existing in prices.All.ToList()) prices.Remove(existing.Item);
        foreach (var row in _priceRows.Where(r => !string.IsNullOrWhiteSpace(r.Item)))
            prices.Set(new ItemPrice(row.Item.Trim(), row.NpcSellPrice, row.NpcBuyPrice, row.FreeMarketPrice, PriceSource.Manual));
        var hotkeysChanged = !SameHotkeys(_settings.Hotkeys, _hotkeyEdits);
        _settings.Hotkeys = new Dictionary<string, string?>(_hotkeyEdits);
        _host.Save();
        _host.ApplyDisplay();
        if (hotkeysChanged) _host.ApplyHotkeys();
        LoadPrices();
        LoadValues(); // the timers now have their new positions
        SyncState();
    }

    /// <summary>Everything editable as one string, to tell whether anything changed since the last load or save.</summary>
    private string Fingerprint() => string.Join("\u001f", new object?[]
        {
            _windowTopmost.IsChecked, Math.Round(_opacity.Value, 2), Math.Round(_fontSize.Value), Math.Round(_hudDrops.Value), _hudDropIcons.Value,
            _strip.IsChecked, _trends.IsChecked, _etaBasis.Value,
            _level.Text.Trim(), _splitByLevel.IsChecked, _idleMinutes.Text.Trim(), _pauseTimers.IsChecked,
            HotkeysFingerprint(),
            string.Join(",", _sectionBoxes.Select(b => b.Box.IsChecked)),
            _streamOn.IsChecked, string.Join(",", _streamBoxes.Select(b => b.Box.IsChecked)),
            string.Join("\u001e", _timerSlots.Select(s => $"{s.From}:{s.Name.Text}")),
            _processNames.Text, _titlePrefixes.Text,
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
            : typed is null ? ("Not set yet: it is read from the status bar once the game is in front.", Palette.TextMuted)
            : unchanged && _host.Level.FromScreen ? ("✓ Read from the game's status bar.", Palette.Good)
            : !unchanged && _host.Level.FromScreen ? ("The game's status bar shows another level; it will set it back " +
                                                      "while it can be read.", Palette.Warn)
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

    /// <summary>A tab's page: it scrolls (also by swiping).</summary>
    private static ScrollViewer Page(string title, string? intro, params UIElement[] children) =>
        Page(title, intro is null ? null : Hint(intro), children);

    private static ScrollViewer Page(string title, UIElement? intro, params UIElement[] children)
    {
        var stack = new StackPanel { Margin = new Thickness(28, 22, 28, 28), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        stack.Children.Add(PageTitle(title));
        if (intro is not null) stack.Children.Add(intro);
        stack.Children.Add(new Border { Height = 10 });
        foreach (var c in children) stack.Children.Add(c);
        return Scrolling.Page(stack);
    }

    /// <summary>The heading of a part of a page (a section of Settings, Free Market prices on Prices).</summary>
    private static TextBlock SectionHeading(string text) =>
        new() { Text = text, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 8) };

    /// <summary>
    /// What most people never need to read (what is sent, how a thing works): hidden behind a button that shows it.
    /// </summary>
    private static UIElement Details(string label, params UIElement[] children)
    {
        var body = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var c in children) body.Children.Add(c);
        var toggle = new Button
        {
            Content = "▸  " + label,
            Style = Theme.Style("QuietButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        toggle.Click += (_, _) =>
        {
            var open = body.Visibility != Visibility.Visible;
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = (open ? "▾  " : "▸  ") + label;
        };
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        panel.Children.Add(toggle);
        panel.Children.Add(body);
        return panel;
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

    /// <summary>
    /// One short line, with the rest behind an ⓘ: hover over the line to read it. Keeps the pages' tops short, since
    /// the explanation is only needed once.
    /// </summary>
    private static TextBlock Intro(string line, string more)
    {
        var text = Hint(line);
        text.Inlines.Add(new System.Windows.Documents.Run("  ⓘ") { Foreground = Palette.TextMuted });
        text.ToolTip = new TextBlock { Text = more, TextWrapping = TextWrapping.Wrap, MaxWidth = 380 };
        text.Cursor = System.Windows.Input.Cursors.Help;
        ToolTipService.SetInitialShowDelay(text, 150);
        ToolTipService.SetShowDuration(text, 60_000);
        return text;
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        Foreground = Palette.TextDim,
        TextWrapping = TextWrapping.Wrap,
        LineHeight = 19,
        Margin = new Thickness(0, 0, 0, 4),
    };

    private static UIElement Field(string label, FrameworkElement input)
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
