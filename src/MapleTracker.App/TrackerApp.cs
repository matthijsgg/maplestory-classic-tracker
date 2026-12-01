using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using MapleTracker.App.Overlay;
using MapleTracker.Core;
using MapleTracker.Core.MeowDb;
using MapleTracker.Core.Network;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using MapleTracker.Vision;

namespace MapleTracker.App;

internal sealed class TrackerApp : Application
{
    private readonly CancellationTokenSource _cts = new();
    private SettingsStore _store = null!;
    private AppSettings _settings = null!;
    private PriceBook _prices = null!;
    private string _pricesPath = null!;
    private MeowDbClient _meowDb = null!;
    private GatedHttpClient _http = null!;
    private TrackerSession _session = null!;
    private TrackerEngine _engine = null!;
    private OverlayManager _overlay = null!;
    private TrayIcon _tray = null!;
    private HotkeyListener? _hotkey;
    private DispatcherTimer _refresh = null!;
    private SettingsWindow? _settingsWindow;
    private StatsWindow? _statsWindow;
    private StatTimers _timers = null!;
    private StartupNotice? _notice;
    private EngineStatus? _lastStatus;
    private int _diagTick;
    private bool _diagnostics;

    private static readonly string DiagPath = Path.Combine(AppInfo.SettingsDirectory, "diag.log");
    private static readonly string DiagFramesDirectory = Path.Combine(AppInfo.SettingsDirectory, "diag-frames");

    public TrackerApp(bool diagnostics)
    {
        _diagnostics = diagnostics;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += OnUnhandled;

        _store = SettingsStore.Default();
        _settings = _store.Load();
        _diagnostics |= _settings.Diagnostics;

        // Show that the tracker is starting before doing the slower setup (OCR engine, overlay).
        _notice = new StartupNotice(_settings.Overlay.HideFromCapture);
        _notice.Show();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(Start));
    }

    private void Start()
    {
        _pricesPath = Path.Combine(AppInfo.SettingsDirectory, "prices.json");
        _prices = PriceBook.Load(_pricesPath);
        _http = new GatedHttpClient();
        _meowDb = new MeowDbClient(_settings.MeowDb, _http,
            new PageCache(Path.Combine(AppInfo.CacheDirectory, "meowdb"), CacheMaxAge.Default, TimeProvider.System),
            saveSettings: _ => Save());
        _session = new TrackerSession(_prices, _settings.PickupPatterns);
        _timers = new StatTimers(_settings.Overlay.TimerNames);

        try
        {
            _engine = new TrackerEngine(_settings, () => _session);
        }
        catch (InvalidOperationException ex)
        {
            _notice?.ShowError(ex.Message);
            MessageBox.Show(ex.Message, "MapleTracker", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _overlay = new OverlayManager(_settings, Save);
        string arrangeKey = "tray only", resetKey = "";
        if (_settings.Overlay.HotkeyEnabled)
        {
            _hotkey = new HotkeyListener();
            if (_hotkey.Register(HotkeyListener.VK_F10, ToggleEdit)) arrangeKey = "Ctrl+Shift+F10";
            if (_hotkey.Register(HotkeyListener.VK_F9, ResetSessionFromHotkey)) resetKey = "Ctrl+Shift+F9";
        }

        _tray = new TrayIcon(new TrayActions(
            ToggleEdit: ToggleEdit,
            EditMode: () => _overlay.EditMode,
            Display: () => _settings.Overlay.Display,
            SetDisplay: SetDisplay,
            OpenStatsWindow: OpenStatsWindow,
            IsVisible: _overlay.IsVisible,
            SetVisible: SetSectionVisible,
            Timers: TimerSnapshots,
            ToggleTimer: i => { _timers.Timers[i].Toggle(DateTimeOffset.UtcNow); RefreshStats(); },
            ResetTimer: i => { _timers.Timers[i].Reset(DateTimeOffset.UtcNow); RefreshStats(); },
            ResetSession: ResetSession,
            OpenSettings: OpenSettings,
            OpenDataFolder: OpenDataFolder,
            Diagnostics: () => _diagnostics,
            SetDiagnostics: on =>
            {
                _settings.Diagnostics = on;
                Save();
                SetDiagnostics(on);
            },
            Exit: () => Shutdown()), arrangeKey, resetKey);
        SetDiagnostics(_diagnostics);
        ApplyDisplay(activateWindow: false);

        _engine.StatusChanged += status => Dispatcher.BeginInvoke(() =>
        {
            if (_notice is { } notice)
            {
                notice.ShowGameStatus(status.Window is not null, status.Detail);
                _notice = null;
            }
            _lastStatus = status;
            _overlay.OnStatus(status);
            _tray.SetStatus(status.Detail);
        });
        _refresh = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
            (_, _) => RefreshStats(), Dispatcher);
        _refresh.Start();

        _notice?.ShowRunning(arrangeKey, resetKey, _diagnostics);
        _ = Task.Run(() => _engine.RunAsync(_cts.Token));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _cts.Cancel();
        _refresh?.Stop();
        if (_session is not null) SessionLog.Default().Append(_session.StartedAt, _session.Snapshot());
        _statsWindow?.CloseForGood(); // remembers its position before settings are saved
        if (_settings is not null) Save();
        _hotkey?.Dispose();
        _tray?.Dispose();
        _overlay?.CloseAll();
        _http?.Dispose();
        base.OnExit(e);
    }

    /// <summary>
    /// Diagnostics (tray menu, --diag, or MAPLETRACKER_DIAG=1): every 5 s, writes what the tracker sees to
    /// diag.log, and saves screenshots of the game window at useful moments to diag-frames. Local files only.
    /// </summary>
    private void SetDiagnostics(bool on)
    {
        _diagnostics = on;
        _engine.DiagnosticsDirectory = on ? DiagFramesDirectory : null;
        if (!on) return;
        AppendDiag(new
        {
            started = DateTimeOffset.Now,
            version = AppInfo.Version,
            os = Environment.OSVersion.VersionString,
            ocr = _engine.OcrLanguage,
            gameWindow = _settings.GameWindow,
        });
    }

    private void WriteDiagnostics(SessionSnapshot s)
    {
        if (!_diagnostics || ++_diagTick % 5 != 0) return;
        var d = _engine.TakeDiagnostics();
        AppendDiag(new
        {
            at = s.At,
            state = _lastStatus?.State.ToString(),
            detail = _lastStatus?.Detail,
            window = _lastStatus?.Window is { } w ? $"{w.Window.ProcessName} '{w.Window.Title}' {w.ClientOnScreen}" : null,
            ocr = _engine.OcrLanguage,
            read = d,
            exp = s.Exp,
            mesos = s.Mesos,
            drops = s.Drops,
            kills = s.Kills is { } k ? new { k.Seen, k.EstimatedMissed, k.Exp, k.OtherExp, k.Lines } : null,
            map = s.MapName,
            hp = $"{s.Hp}/{s.HpMax}",
            mp = $"{s.Mp}/{s.MpMax}",
        });
    }

    private static void AppendDiag(object entry)
    {
        try
        {
            Directory.CreateDirectory(AppInfo.SettingsDirectory);
            File.AppendAllText(DiagPath, System.Text.Json.JsonSerializer.Serialize(entry) + Environment.NewLine);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Unexpected errors are written to error.log (local only) instead of closing the overlay.</summary>
    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppInfo.SettingsDirectory);
            File.AppendAllText(Path.Combine(AppInfo.SettingsDirectory, "error.log"),
                $"{DateTimeOffset.Now:u} {e.Exception}{Environment.NewLine}");
        }
        catch (IOException)
        {
        }
        e.Handled = true;
    }

    private void Save()
    {
        _store.Save(_settings);
        _prices.Save(_pricesPath);
    }

    private void ToggleEdit()
    {
        // Arranging is for the panels; with only the stats window there is nothing to arrange.
        if (!_overlay.EditMode && _settings.Overlay.Display == StatsDisplay.Window) return;
        var on = !_overlay.EditMode;
        _engine.Suspended = on;
        _overlay.SetEditMode(on);
    }

    /// <summary>Saves the session to sessions.jsonl and starts a new one. The timers keep running.</summary>
    private void ResetSession()
    {
        SessionLog.Default().Append(_session.StartedAt, _session.Snapshot());
        _session = new TrackerSession(_prices, _settings.PickupPatterns);
        _timers.SessionReset();
        RefreshStats();
    }

    /// <summary>The reset hotkey works while playing, so show briefly that it happened.</summary>
    private void ResetSessionFromHotkey()
    {
        ResetSession();
        var notice = new StartupNotice(_settings.Overlay.HideFromCapture);
        notice.ShowMessage("Session reset", "Saved to sessions.jsonl. A new session has started.");
        notice.Show();
    }

    /// <summary>Once a second, and right after a button: fill the panels and the stats window.</summary>
    private void RefreshStats()
    {
        var snapshot = _session.Snapshot();
        _timers.Observe(snapshot);
        var timers = TimerSnapshots();
        var meow = _meowDb.Status;
        _overlay.Refresh(StatsContent.Build(snapshot, meow, _lastStatus, timers, maxDrops: 8));
        if (_statsWindow is { IsVisible: true } w)
            w.Refresh(StatsContent.Build(snapshot, meow, _lastStatus, timers, maxDrops: 30), timers, _overlay.IsVisible);
        WriteDiagnostics(snapshot);
    }

    private IReadOnlyList<StatTimerSnapshot> TimerSnapshots()
    {
        var now = DateTimeOffset.UtcNow;
        return _timers.Timers.Select(t => t.Snapshot(now)).ToList();
    }

    private void SetDisplay(StatsDisplay mode)
    {
        _settings.Overlay.Display = mode;
        Save();
        ApplyDisplay(activateWindow: false);
    }

    /// <summary>Panels, the stats window, or both, as chosen in the tray menu or Settings.</summary>
    private void ApplyDisplay(bool activateWindow)
    {
        var mode = _settings.Overlay.Display;
        if (mode == StatsDisplay.Window && _overlay.EditMode) ToggleEdit();
        _overlay.ShowPanels = mode != StatsDisplay.Window;
        if (mode == StatsDisplay.Panels) _statsWindow?.Hide();
        else ShowStatsWindow(activateWindow);
        for (var i = 0; i < _timers.Timers.Count && i < _settings.Overlay.TimerNames.Count; i++)
            _timers.Timers[i].Name = _settings.Overlay.TimerNames[i];
        if (_statsWindow is not null) _statsWindow.Topmost = _settings.Overlay.StatsWindow.Topmost;
        RefreshStats();
    }

    private void OpenStatsWindow() => ShowStatsWindow(activate: true);

    private void ShowStatsWindow(bool activate)
    {
        _statsWindow ??= new StatsWindow(_settings.Overlay.StatsWindow, _settings.Overlay.HideFromCapture,
            ResetSession,
            i => { _timers.Timers[i].Toggle(DateTimeOffset.UtcNow); RefreshStats(); },
            i => { _timers.Timers[i].Reset(DateTimeOffset.UtcNow); RefreshStats(); });
        if (!_statsWindow.IsVisible)
        {
            _statsWindow.Show();
            RefreshStats();
        }
        if (activate) _statsWindow.Activate();
    }

    private void SetSectionVisible(string id, bool visible)
    {
        _overlay.SetVisible(id, visible);
        RefreshStats();
    }

    private void OpenSettings()
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(_settings, _meowDb, _prices, () => _session, Save,
            _overlay.IsVisible, SetSectionVisible, () => ApplyDisplay(activateWindow: false));
        _settingsWindow.Show();
    }

    private static void OpenDataFolder()
    {
        Directory.CreateDirectory(AppInfo.SettingsDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppInfo.SettingsDirectory}\"") { UseShellExecute = true });
    }
}
