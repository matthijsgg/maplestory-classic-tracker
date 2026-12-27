using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using MapleTracker.App.Overlay;
using MapleTracker.Core.Hotkeys;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App;

/// <summary>
/// Everything the tray menu, the hotkeys and the main window can do, in one list so they can't drift apart.
/// Supplied by <see cref="TrackerApp"/>. A test checks that the main window has a control for every tray menu item.
/// </summary>
internal sealed record AppActions(
    Action ToggleEdit,
    Func<bool> EditMode,
    Func<StatsDisplay> Display,
    Action<StatsDisplay> SetDisplay,
    Action OpenStatsWindow,
    Func<string, bool> IsVisible,
    Action<string, bool> SetVisible,
    Func<IReadOnlyList<StatTimerSnapshot>> Timers,
    Action<int> ToggleTimer,
    Action<int> ResetTimer,
    Action ResetSession,
    Action<string?> OpenMainWindow,
    Action OpenDataFolder,
    Func<bool> AutoPause,
    Action<bool> SetAutoPause,
    Func<bool> FullLoot,
    Action<bool> SetFullLoot,
    Func<bool> Hud,
    Action<bool> SetHud,
    Func<bool> Compact,
    Action<bool> SetCompact,
    Func<RateWindow> RateWindow,
    Action<RateWindow> SetRateWindow,
    Action OpenStreamFolder,
    Func<bool> Diagnostics,
    Action<bool> SetDiagnostics,
    Func<bool> Recording,
    Action<bool> SetRecording,
    Func<string, string?> HotkeyText,
    Action Exit);

/// <summary>
/// The tray icon and its menu, there for as long as MapleTracker runs: quick control while the main window is
/// minimized or behind the game.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;

    public TrayIcon(AppActions a)
    {
        var menu = new ContextMenuStrip();

        var open = new ToolStripMenuItem("Open MapleTracker", null, (_, _) => a.OpenMainWindow(null));
        open.Font = new Font(open.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add(open);
        menu.Items.Add(new ToolStripMenuItem("Open stats window", null, (_, _) => a.OpenStatsWindow()));
        var reset = new ToolStripMenuItem("Reset session", null, (_, _) => a.ResetSession())
        {
            ToolTipText = "Saves this session to sessions.jsonl and starts a new one. The timers are not affected.",
        };
        menu.Items.Add(reset);
        menu.Items.Add(new ToolStripSeparator());

        var arrange = new ToolStripMenuItem("Arrange panels", null, (_, _) => a.ToggleEdit());
        menu.Items.Add(arrange);
        var compact = new ToolStripMenuItem("Compact panels") { CheckOnClick = true };
        compact.Click += (_, _) => a.SetCompact(compact.Checked);
        menu.Items.Add(compact);

        var display = new ToolStripMenuItem("Show stats as");
        var modes = new (StatsDisplay Mode, ToolStripMenuItem Item)[]
        {
            (StatsDisplay.Panels, new ToolStripMenuItem("Panels over the game")),
            (StatsDisplay.Window, new ToolStripMenuItem("Stats window (e.g. second screen)")),
            (StatsDisplay.Both, new ToolStripMenuItem("Both")),
        };
        foreach (var (mode, item) in modes)
        {
            item.Click += (_, _) => a.SetDisplay(mode);
            display.DropDownItems.Add(item);
        }
        menu.Items.Add(display);

        var shown = new ToolStripMenuItem("Show these stats");
        var sectionItems = new List<(string Id, ToolStripMenuItem Item)>();
        foreach (var (id, title) in StatsContent.Sections)
        {
            var item = new ToolStripMenuItem(title) { CheckOnClick = true };
            item.Click += (_, _) => a.SetVisible(id, item.Checked);
            shown.DropDownItems.Add(item);
            sectionItems.Add((id, item));
        }
        menu.Items.Add(shown);

        // Filled when the menu opens: timers can be added and removed in the main window.
        var timers = new ToolStripMenuItem("Timers");
        menu.Items.Add(timers);
        var autoPause = new ToolStripMenuItem("Auto-pause when idle")
        {
            CheckOnClick = true,
            ToolTipText = "Stops counting play time (and the timers) when nothing happens in the game for a few minutes, " +
                          "and starts again at the next kill, pickup or map change. The minutes are in MapleTracker → Settings.",
        };
        autoPause.Click += (_, _) => a.SetAutoPause(autoPause.Checked);
        menu.Items.Add(autoPause);
        var fullLoot = new ToolStripMenuItem("I'm picking up everything")
        {
            CheckOnClick = true,
            ToolTipText = "Marks this play as giving true drop rates (MapleTracker → Maps → Drop rates). Off again in a new session.",
        };
        fullLoot.Click += (_, _) => a.SetFullLoot(fullLoot.Checked);
        menu.Items.Add(fullLoot);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Open data folder", null, (_, _) => a.OpenDataFolder()));
        var diag = new ToolStripMenuItem("Diagnostics: save log and screenshots")
        {
            CheckOnClick = true,
            ToolTipText = "Saves what the tracker reads, and screenshots of the game window at useful moments (pickups, inventory, potions, new map, level-up), in the data folder. Stays on until you untick it. Nothing is sent anywhere.",
        };
        diag.Click += (_, _) => a.SetDiagnostics(diag.Checked);
        menu.Items.Add(diag);
        var record = new ToolStripMenuItem("Record pickup log (3 minutes)")
        {
            CheckOnClick = true,
            ToolTipText = "Saves every read of the pickup log (the picture and what was read) in the data folder's 'recordings' folder, to measure and improve reading. Stops by itself after 3 minutes. Nothing is sent anywhere.",
        };
        record.Click += (_, _) => a.SetRecording(record.Checked);
        menu.Items.Add(record);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => a.Exit()));

        // Refresh every check mark and label when the menu opens: the stats window and main window change them too.
        menu.Opening += (_, _) =>
        {
            var mode = a.Display();
            // The hotkeys can be changed in the main window: show the current ones.
            arrange.Text = WithKey(a.Hud() ? "Move the HUD" : "Arrange panels", a.HotkeyText(HotkeyActions.Arrange));
            reset.Text = WithKey("Reset session", a.HotkeyText(HotkeyActions.ResetSession));
            compact.Text = WithKey(a.Hud() ? "Fold the HUD" : "Compact panels", a.HotkeyText(HotkeyActions.Compact));
            compact.ToolTipText = a.Hud()
                ? "The HUD as one line: EXP/h, profit/h and drops."
                : "Each panel as one short line with its main number. The single strip option is in MapleTracker → Settings.";
            autoPause.Text = WithKey("Auto-pause when idle", a.HotkeyText(HotkeyActions.AutoPause));
            arrange.Checked = a.EditMode();
            compact.Checked = a.Compact();
            compact.Enabled = mode != StatsDisplay.Window;
            arrange.Enabled = mode != StatsDisplay.Window;
            foreach (var (m, item) in modes) item.Checked = m == mode;
            foreach (var (id, item) in sectionItems) item.Checked = a.IsVisible(id);
            FillTimers(timers, a);
            autoPause.Checked = a.AutoPause();
            fullLoot.Checked = a.FullLoot();
            diag.Checked = a.Diagnostics();
            record.Checked = a.Recording();
        };

        _icon = new NotifyIcon
        {
            Icon = MakeIcon(),
            Text = "MapleTracker",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => a.OpenMainWindow(null);
    }

    private static string WithKey(string label, string? key) => key is null ? label : $"{label} ({key})";

    public void Notify(string title, string text) => _icon.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);

    public void SetStatus(string text) => _icon.Text = ("MapleTracker — " + text) is { Length: > 63 } t ? t[..63] : "MapleTracker — " + text;

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }

    private static void FillTimers(ToolStripMenuItem menu, AppActions a)
    {
        menu.DropDownItems.Clear();
        var snapshots = a.Timers();
        for (var i = 0; i < snapshots.Count; i++)
        {
            var index = i;
            var t = snapshots[i];
            if (i > 0) menu.DropDownItems.Add(new ToolStripSeparator());
            var verb = t.Running ? "Pause" : t.Elapsed > TimeSpan.Zero ? "Resume" : "Start";
            menu.DropDownItems.Add(new ToolStripMenuItem(WithKey($"{verb} {t.Name} ({Format.Clock(t.Elapsed)})", a.HotkeyText(HotkeyActions.ToggleTimer(i))), null, (_, _) => a.ToggleTimer(index)));
            menu.DropDownItems.Add(new ToolStripMenuItem(WithKey($"Reset {t.Name}", a.HotkeyText(HotkeyActions.ResetTimer(i))), null, (_, _) => a.ResetTimer(index)));
        }
        if (snapshots.Count > 0) menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(new ToolStripMenuItem(snapshots.Count == 0 ? "Add a timer…" : "Add or rename timers…", null,
            (_, _) => a.OpenMainWindow("Timers")));
    }

    /// <summary>A small orange "M" disc, drawn at runtime so the repo needs no binary icon file.</summary>
    private static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var fill = new SolidBrush(Color.FromArgb(0xF5, 0x8A, 0x1F));
            g.FillEllipse(fill, 1, 1, 30, 30);
            using var font = new Font("Segoe UI", 15, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            var size = g.MeasureString("M", font);
            g.DrawString("M", font, Brushes.White, (32 - size.Width) / 2, (32 - size.Height) / 2);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
