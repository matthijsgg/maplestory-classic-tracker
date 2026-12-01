using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using MapleTracker.Core;
using MapleTracker.Core.MeowDb;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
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

internal sealed class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly MeowDbClient _meowDb;
    private readonly PriceBook _prices;
    private readonly Func<TrackerSession> _session;
    private readonly Action _save;
    private readonly ObservableCollection<PriceRow> _priceRows;

    private readonly TextBox _processNames = new() { MinWidth = 320 };
    private readonly TextBox _titlePrefixes = new() { MinWidth = 320 };
    private readonly ListBox _windows = new() { Height = 140 };

    private readonly TextBlock _meowStatus = new() { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox _contact = new() { MinWidth = 320 };
    private readonly TextBox _projectUrl = new() { MinWidth = 320 };
    private readonly TextBox _note = new() { MinWidth = 320 };
    private readonly CheckBox _approved = new() { Content = "NiaDB has approved my permission request (I have their reply)" };
    private readonly CheckBox _enabled = new() { Content = "Use meowdb lookups" };

    private readonly Func<string, bool> _isVisible;
    private readonly Action<string, bool> _setVisible;
    private readonly Action _applyDisplay;
    private readonly RadioButton _showPanels = new() { Content = "Panels over the game (hidden when the game is not in front)" };
    private readonly RadioButton _showWindow = new() { Content = "Stats window: a normal window you can put on a second screen" };
    private readonly RadioButton _showBoth = new() { Content = "Both" };
    private readonly List<(string Id, CheckBox Box)> _sectionBoxes = new();
    private readonly TextBox _timer1 = new() { MinWidth = 200 };
    private readonly TextBox _timer2 = new() { MinWidth = 200 };
    private readonly CheckBox _windowTopmost = new() { Content = "Keep the stats window on top of other windows" };

    public SettingsWindow(AppSettings settings, MeowDbClient meowDb, PriceBook prices, Func<TrackerSession> session, Action save,
        Func<string, bool> isVisible, Action<string, bool> setVisible, Action applyDisplay)
    {
        _isVisible = isVisible;
        _setVisible = setVisible;
        _applyDisplay = applyDisplay;
        _settings = settings;
        _meowDb = meowDb;
        _prices = prices;
        _session = session;
        _save = save;
        _priceRows = new ObservableCollection<PriceRow>(prices.All.Select(p => new PriceRow
        {
            Item = p.Item, NpcSellPrice = p.NpcSellPrice, NpcBuyPrice = p.NpcBuyPrice, FreeMarketPrice = p.FreeMarketPrice,
        }));

        Title = "MapleTracker settings";
        Width = 640;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var tabs = new TabControl { Margin = new Thickness(8) };
        tabs.Items.Add(new TabItem { Header = "Display", Content = DisplayTab() });
        tabs.Items.Add(new TabItem { Header = "Game window", Content = GameTab() });
        tabs.Items.Add(new TabItem { Header = "Prices", Content = PricesTab() });
        tabs.Items.Add(new TabItem { Header = "meowdb", Content = MeowTab() });
        tabs.Items.Add(new TabItem { Header = "Privacy", Content = PrivacyTab() });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        var saveButton = new Button { Content = "Save", Width = 90, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        saveButton.Click += (_, _) => { Apply(); Close(); };
        var cancel = new Button { Content = "Cancel", Width = 90, IsCancel = true };
        buttons.Children.Add(saveButton);
        buttons.Children.Add(cancel);

        var root = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(tabs);
        Content = root;

        LoadValues();
    }

    private UIElement DisplayTab()
    {
        var p = Panel();
        p.Children.Add(Label("Show the stats as"));
        foreach (var r in new[] { _showPanels, _showWindow, _showBoth })
        {
            r.GroupName = "display";
            r.Margin = new Thickness(0, 2, 0, 2);
            p.Children.Add(r);
        }
        _windowTopmost.Margin = new Thickness(18, 4, 0, 0);
        p.Children.Add(_windowTopmost);

        p.Children.Add(Label("Show these stats (in the panels and the stats window)"));
        foreach (var (id, title) in Overlay.StatsContent.Sections)
        {
            var box = new CheckBox { Content = title, Margin = new Thickness(0, 2, 0, 2) };
            _sectionBoxes.Add((id, box));
            p.Children.Add(box);
        }

        p.Children.Add(Label("Timer names"));
        var names = new StackPanel { Orientation = Orientation.Horizontal };
        _timer2.Margin = new Thickness(8, 0, 0, 0);
        names.Children.Add(_timer1);
        names.Children.Add(_timer2);
        p.Children.Add(names);
        p.Children.Add(Text("\nThe two timers count EXP, mesos, items and profit only while they run. Start, pause and reset " +
                            "them from the tray menu or the stats window. Resetting the session does not reset them."));
        return p;
    }

    private UIElement GameTab()
    {
        var p = Panel();
        p.Children.Add(Text("The tracker reads only the window that matches below, and only while it is in front. " +
                            "Steam and Nexon Launcher builds may use different program names; add yours here."));
        p.Children.Add(Label("Program names (comma separated)"));
        p.Children.Add(_processNames);
        p.Children.Add(Label("…or window titles starting with (comma separated)"));
        p.Children.Add(_titlePrefixes);
        p.Children.Add(Label("Open windows (pick the game and press \"Use this window\")"));
        p.Children.Add(_windows);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var refresh = new Button { Content = "Refresh list", Width = 110, Margin = new Thickness(0, 0, 8, 0) };
        refresh.Click += (_, _) => RefreshWindows();
        var use = new Button { Content = "Use this window", Width = 130 };
        use.Click += (_, _) =>
        {
            if (_windows.SelectedItem is ListBoxItem { Tag: WindowInfo w } && w.ProcessName.Length > 0)
            {
                var names = Split(_processNames.Text).ToList();
                if (!names.Contains(w.ProcessName, StringComparer.OrdinalIgnoreCase)) names.Add(w.ProcessName);
                _processNames.Text = string.Join(", ", names);
            }
        };
        row.Children.Add(refresh);
        row.Children.Add(use);
        p.Children.Add(row);
        RefreshWindows();
        return p;
    }

    private UIElement PricesTab()
    {
        var p = new DockPanel { Margin = new Thickness(10) };
        var top = Panel();
        top.Margin = new Thickness(0, 0, 0, 6);
        top.Children.Add(Text("NPC sell price per item (for drop value) and NPC buy price for potions (for potion cost). " +
                              "Free Market prices are only filled in from meowdb once access is approved."));
        var add = new Button { Content = "Add items dropped this session", Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) =>
        {
            foreach (var d in _session().Drops.Entries)
                if (!_priceRows.Any(r => string.Equals(r.Item, d.Item, StringComparison.OrdinalIgnoreCase)))
                    _priceRows.Add(new PriceRow { Item = d.Item });
            foreach (var potion in _session().Potions.Used.Keys)
                if (!_priceRows.Any(r => string.Equals(r.Item, potion, StringComparison.OrdinalIgnoreCase)))
                    _priceRows.Add(new PriceRow { Item = potion });
        };
        top.Children.Add(add);
        DockPanel.SetDock(top, Dock.Top);
        p.Children.Add(top);

        var grid = new DataGrid
        {
            ItemsSource = _priceRows,
            AutoGenerateColumns = false,
            CanUserAddRows = true,
            CanUserDeleteRows = true,
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "Item", Binding = new Binding(nameof(PriceRow.Item)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "NPC sell", Binding = new Binding(nameof(PriceRow.NpcSellPrice)) { TargetNullValue = "" } });
        grid.Columns.Add(new DataGridTextColumn { Header = "NPC buy", Binding = new Binding(nameof(PriceRow.NpcBuyPrice)) { TargetNullValue = "" } });
        grid.Columns.Add(new DataGridTextColumn { Header = "Free Market (meowdb)", Binding = new Binding(nameof(PriceRow.FreeMarketPrice)) { TargetNullValue = "" }, IsReadOnly = true });
        p.Children.Add(grid);
        return p;
    }

    private UIElement MeowTab()
    {
        var p = Panel();
        p.Children.Add(_meowStatus);
        p.Children.Add(Text("meowdb.com (NiaDB) only allows automated lookups with their permission. Until you have " +
                            "their approval, this program never contacts meowdb. When switched on, it makes at most one " +
                            "request every 10 seconds, identifies itself with the details below, caches pages on this PC, " +
                            "and stops by itself if meowdb answers 429 or 403. Data shown from meowdb is credited to NiaDB."));
        p.Children.Add(Label("Your contact (sent only to meowdb.com, in the User-Agent, as NiaDB requires)"));
        p.Children.Add(_contact);
        p.Children.Add(Label("Public project URL (e.g. your GitHub repo)"));
        p.Children.Add(_projectUrl);
        p.Children.Add(Label("Approval note (e.g. date of NiaDB's reply)"));
        p.Children.Add(_note);
        _approved.Margin = new Thickness(0, 10, 0, 4);
        _enabled.Margin = new Thickness(0, 4, 0, 4);
        _approved.Checked += (_, _) => UpdateMeowControls();
        _approved.Unchecked += (_, _) => UpdateMeowControls();
        p.Children.Add(_approved);
        p.Children.Add(_enabled);
        var clear = new Button { Content = "Clear 429/403 block", Width = 160, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        clear.Click += (_, _) => { _meowDb.ClearBlock(); UpdateMeowControls(); };
        p.Children.Add(clear);
        var refresh = new Button { Content = "Re-check cached prices", Width = 160, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        refresh.Click += (_, _) => _meowDb.RefreshCachedPages();
        p.Children.Add(refresh);
        p.Children.Add(Text("Item pages (NPC prices) are kept on this PC for 90 days, monster and map pages for 7 days. " +
                            "\"Re-check\" fetches nothing now: each page is looked up again the next time it is needed."));
        p.Children.Add(Text($"\n{MeowDbClient.Attribution} — {MeowDbClient.AttributionUrl}"));
        return p;
    }

    private UIElement PrivacyTab()
    {
        var p = Panel();
        p.Children.Add(Text(
            "What this program never does:\n" +
            "• read or change game memory or files, or inject anything into the game\n" +
            "• send keystrokes, clicks or any other input to the game\n" +
            "• upload anything: the only network access is the meowdb lookup above, off until NiaDB approves\n\n" +
            "What it does: copies the game window's pixels from the screen about once a second while the game is " +
            "in front, and reads text from them with Windows' built-in OCR, on this PC.\n\n" +
            $"Your data (settings, prices, session log) stays in:\n{AppInfo.SettingsDirectory}"));
        return p;
    }

    private void LoadValues()
    {
        var o = _settings.Overlay;
        _showPanels.IsChecked = o.Display == StatsDisplay.Panels;
        _showWindow.IsChecked = o.Display == StatsDisplay.Window;
        _showBoth.IsChecked = o.Display == StatsDisplay.Both;
        _windowTopmost.IsChecked = o.StatsWindow.Topmost;
        foreach (var (id, box) in _sectionBoxes) box.IsChecked = _isVisible(id);
        _timer1.Text = o.TimerNames.ElementAtOrDefault(0) ?? "Timer 1";
        _timer2.Text = o.TimerNames.ElementAtOrDefault(1) ?? "Timer 2";

        _processNames.Text = string.Join(", ", _settings.GameWindow.ProcessNames);
        _titlePrefixes.Text = string.Join(", ", _settings.GameWindow.TitlePrefixes);
        var m = _settings.MeowDb;
        _contact.Text = m.Contact;
        _projectUrl.Text = m.ProjectUrl;
        _note.Text = m.PermissionNote ?? "";
        _approved.IsChecked = m.PermissionGranted;
        _enabled.IsChecked = m.Enabled && m.PermissionGranted;
        UpdateMeowControls();
    }

    private void UpdateMeowControls()
    {
        var approved = _approved.IsChecked == true;
        _enabled.IsEnabled = approved && _contact.Text.Trim().Length > 0 && _projectUrl.Text.Trim().Length > 0;
        if (!_enabled.IsEnabled) _enabled.IsChecked = false;
        _meowStatus.Text = "Status: " + _meowDb.Status switch
        {
            MeowDbStatus.NotApproved => "off — waiting for NiaDB's approval",
            MeowDbStatus.MissingContactDetails => "approved, but contact or project URL is missing",
            MeowDbStatus.Blocked => $"paused — meowdb answered {_settings.MeowDb.BlockedStatusCode}",
            MeowDbStatus.Off => "approved, switched off",
            MeowDbStatus.On => "on",
            _ => "",
        };
    }

    private void Apply()
    {
        var o = _settings.Overlay;
        o.Display = _showWindow.IsChecked == true ? StatsDisplay.Window
            : _showBoth.IsChecked == true ? StatsDisplay.Both
            : StatsDisplay.Panels;
        o.StatsWindow.Topmost = _windowTopmost.IsChecked == true;
        o.TimerNames =
        [
            _timer1.Text.Trim() is { Length: > 0 } t1 ? t1 : "Timer 1",
            _timer2.Text.Trim() is { Length: > 0 } t2 ? t2 : "Timer 2",
        ];
        foreach (var (id, box) in _sectionBoxes)
            if (_isVisible(id) != (box.IsChecked == true)) _setVisible(id, box.IsChecked == true);

        _settings.GameWindow.ProcessNames = Split(_processNames.Text).ToList();
        _settings.GameWindow.TitlePrefixes = Split(_titlePrefixes.Text).ToList();

        if (_approved.IsChecked == true)
            _meowDb.ConfirmPermission(_contact.Text, _projectUrl.Text, _note.Text.Trim().Length > 0 ? _note.Text.Trim() : null);
        else
            _meowDb.RevokePermission();
        _meowDb.TrySetEnabled(_enabled.IsChecked == true);

        foreach (var existing in _prices.All.ToList()) _prices.Remove(existing.Item);
        foreach (var row in _priceRows.Where(r => !string.IsNullOrWhiteSpace(r.Item)))
            _prices.Set(new ItemPrice(row.Item.Trim(), row.NpcSellPrice, row.NpcBuyPrice, row.FreeMarketPrice,
                row.FreeMarketPrice is null ? PriceSource.Manual : PriceSource.MeowDb));
        _save();
        _applyDisplay();
    }

    private void RefreshWindows()
    {
        _windows.Items.Clear();
        foreach (var w in GameWindowLocator.ListWindows().OrderBy(w => w.ProcessName))
            _windows.Items.Add(new ListBoxItem { Content = $"{w.ProcessName} — {w.Title}", Tag = w });
    }

    private static string[] Split(string s) =>
        s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static StackPanel Panel() => new() { Margin = new Thickness(10) };

    private static TextBlock Label(string s) => new() { Text = s, Margin = new Thickness(0, 10, 0, 3), FontWeight = FontWeights.SemiBold };

    private static TextBlock Text(string s) => new() { Text = s, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
}
