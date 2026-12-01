using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using MapleTracker.App.Overlay;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App;

/// <summary>What the tray menu can do. Supplied by <see cref="TrackerApp"/>.</summary>
internal sealed record TrayActions(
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
    Action OpenSettings,
    Action OpenDataFolder,
    Func<bool> Diagnostics,
    Action<bool> SetDiagnostics,
    Action Exit);

/// <summary>The tray icon and its menu: the main way to control the tracker.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;

    public TrayIcon(TrayActions a, string arrangeKey, string resetKey)
    {
        var menu = new ContextMenuStrip();

        // First in the menu: the action used most while playing.
        menu.Items.Add(new ToolStripMenuItem("Reset session" + (resetKey.Length > 0 ? $" ({resetKey})" : ""), null,
            (_, _) => a.ResetSession())
        {
            Font = new Font(menu.Font, System.Drawing.FontStyle.Bold),
            ToolTipText = "Saves this session to sessions.jsonl and starts a new one. The timers are not affected.",
        });
        menu.Items.Add(new ToolStripSeparator());

        var arrange = new ToolStripMenuItem($"Arrange panels ({arrangeKey})", null, (_, _) => a.ToggleEdit());
        menu.Items.Add(arrange);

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
        menu.Items.Add(new ToolStripMenuItem("Open stats window", null, (_, _) => a.OpenStatsWindow()));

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

        var timers = new ToolStripMenuItem("Timers");
        var timerItems = new List<(ToolStripMenuItem Toggle, ToolStripMenuItem Reset)>();
        for (var i = 0; i < 2; i++)
        {
            var index = i;
            if (i > 0) timers.DropDownItems.Add(new ToolStripSeparator());
            var toggle = new ToolStripMenuItem("", null, (_, _) => a.ToggleTimer(index));
            var reset = new ToolStripMenuItem("", null, (_, _) => a.ResetTimer(index));
            timers.DropDownItems.Add(toggle);
            timers.DropDownItems.Add(reset);
            timerItems.Add((toggle, reset));
        }
        menu.Items.Add(timers);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Settings…", null, (_, _) => a.OpenSettings()));
        menu.Items.Add(new ToolStripMenuItem("Open data folder", null, (_, _) => a.OpenDataFolder()));
        var diag = new ToolStripMenuItem("Diagnostics: save log and screenshots")
        {
            CheckOnClick = true,
            ToolTipText = "Saves what the tracker reads, and screenshots of the game window at useful moments (pickups, inventory, potions, new map, level-up), in the data folder. Stays on until you untick it. Nothing is sent anywhere.",
        };
        diag.Click += (_, _) => a.SetDiagnostics(diag.Checked);
        menu.Items.Add(diag);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => a.Exit()));

        // Refresh every check mark and label when the menu opens: the stats window and Settings change them too.
        menu.Opening += (_, _) =>
        {
            var mode = a.Display();
            arrange.Checked = a.EditMode();
            arrange.Enabled = mode != StatsDisplay.Window;
            foreach (var (m, item) in modes) item.Checked = m == mode;
            foreach (var (id, item) in sectionItems) item.Checked = a.IsVisible(id);
            var snapshots = a.Timers();
            for (var i = 0; i < timerItems.Count && i < snapshots.Count; i++)
            {
                var t = snapshots[i];
                var verb = t.Running ? "Pause" : t.Elapsed > TimeSpan.Zero ? "Resume" : "Start";
                timerItems[i].Toggle.Text = $"{verb} {t.Name} ({Format.Clock(t.Elapsed)})";
                timerItems[i].Reset.Text = $"Reset {t.Name}";
            }
            diag.Checked = a.Diagnostics();
        };

        _icon = new NotifyIcon
        {
            Icon = MakeIcon(),
            Text = "MapleTracker",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => a.OpenStatsWindow();
    }

    public void SetStatus(string text) => _icon.Text = ("MapleTracker — " + text) is { Length: > 63 } t ? t[..63] : "MapleTracker — " + text;

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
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
