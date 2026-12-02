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
using MapleTracker.Vision.Ocr;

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
    private CharacterLevel _level = null!;
    private DispatcherTimer? _autosave;
    private TrackerEngine? _engine; // created once the main window shows: setting up OCR takes a moment
    private OverlayManager _overlay = null!;
    private TrayIcon _tray = null!;
    private HotkeyListener? _hotkey;
    private bool _arrangeHotkey, _resetHotkey;
    private DispatcherTimer? _refresh;
    private SettingsWindow _mainWindow = null!;
    private StatsWindow? _statsWindow;
    private StatTimers _timers = null!;
    private EngineStatus? _lastStatus;
    private int _diagTick;
    private bool _diagnostics;
    private bool _exiting;
    private bool _mainWindowClosed;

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
        Theme.Install(this);

        _store = SettingsStore.Default();
        _settings = _store.Load();
        _diagnostics |= _settings.Diagnostics;
        Start();
    }

    /// <summary>
    /// Shows the main window and the tray icon first, so something is visible right away, then starts the
    /// screen reader (the slower part) once the window is up.
    /// </summary>
    private void Start()
    {
        _pricesPath = Path.Combine(AppInfo.SettingsDirectory, "prices.json");
        _prices = PriceBook.Load(_pricesPath);
        _http = new GatedHttpClient();
        _meowDb = new MeowDbClient(_settings.MeowDb, _http,
            new PageCache(Path.Combine(AppInfo.CacheDirectory, "meowdb"), CacheMaxAge.Default, TimeProvider.System),
            saveSettings: _ => Save());
        _level = new CharacterLevel(_settings.Character);
        _level.Changed += () => Dispatcher.BeginInvoke(Save); // level-ups come from the engine's thread
        RecoverSession();
        _session = NewSession();
        _timers = new StatTimers(_settings.Overlay.TimerNames);

        _overlay = new OverlayManager(_settings, Save);
        if (_settings.Overlay.HotkeyEnabled)
        {
            _hotkey = new HotkeyListener();
            _arrangeHotkey = _hotkey.Register(HotkeyListener.VK_F10, ToggleEdit);
            _resetHotkey = _hotkey.Register(HotkeyListener.VK_F9, ResetSessionFromHotkey);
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
            ToggleTimer: ToggleTimer,
            ResetTimer: ResetTimer,
            ResetSession: ResetSession,
            OpenMainWindow: tab => _mainWindow.ShowAndActivate(tab),
            OpenDataFolder: OpenDataFolder,
            AutoPause: () => _settings.AutoPause.Enabled,
            SetAutoPause: on =>
            {
                _settings.AutoPause.Enabled = on;
                Save();
                RefreshStats();
                _mainWindow.SyncState();
            },
            Diagnostics: () => _diagnostics,
            SetDiagnostics: on =>
            {
                _settings.Diagnostics = on;
                Save();
                SetDiagnostics(on);
            },
            Recording: () => _engine?.PickupRecording is not null,
            SetRecording: SetRecording,
            Exit: RequestExit), HotkeyText, ResetHotkeyText);

        // The main window: closing it exits MapleTracker.
        _mainWindow = new SettingsWindow(_settings, new SettingsHost(
            MeowDb: _meowDb,
            Prices: _prices,
            Session: () => _session,
            Save: Save,
            IsVisible: _overlay.IsVisible,
            SetVisible: SetSectionVisible,
            ApplyDisplay: () => ApplyDisplay(activateWindow: false),
            Timers: TimerSnapshots,
            ArrangeTimers: slots =>
            {
                _timers.Arrange(slots);
                RefreshStats();
            },
            OpenStatsWindow: OpenStatsWindow,
            ToggleArrange: ToggleEdit,
            Arranging: () => _overlay.EditMode,
            OpenDataFolder: OpenDataFolder,
            HotkeyText: HotkeyText,
            ResetSession: ResetSession,
            ResetHotkeyText: ResetHotkeyText,
            Level: _level));
        _mainWindow.Closed += (_, _) =>
        {
            _mainWindowClosed = true;
            RequestExit();
        };
        MainWindow = _mainWindow;
        _mainWindow.Show();
        ApplyDisplay(activateWindow: false);

        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(StartEngine));
    }

    private string HotkeyText => _arrangeHotkey ? "Ctrl+Shift+F10" : "tray menu only";

    /// <summary>The reset-session hotkey, or "" if it couldn't be registered.</summary>
    private string ResetHotkeyText => _resetHotkey ? "Ctrl+Shift+F9" : "";

    private void StartEngine()
    {
        if (_exiting) return;
        TrackerEngine engine;
        try
        {
            engine = new TrackerEngine(_settings, () => _session);
        }
        catch (InvalidOperationException ex)
        {
            _exiting = true;
            MessageBox.Show(_mainWindow, ex.Message, "MapleTracker could not start", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        _engine = engine;
        engine.Suspended = _overlay.EditMode;
        engine.PickupRecordingStopped += r => Dispatcher.BeginInvoke(() => RecordingStopped(r));
        SetDiagnostics(_diagnostics);

        engine.StatusChanged += status => Dispatcher.BeginInvoke(() =>
        {
            _lastStatus = status;
            _overlay.OnStatus(status);
            _tray.SetStatus(status.Detail);
            _mainWindow.SetStatus(status);
        });
        _refresh = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
            (_, _) => RefreshStats(), Dispatcher);
        _refresh.Start();
        _autosave = new DispatcherTimer(SessionLog.AutosaveInterval, DispatcherPriority.Background,
            (_, _) => SaveSession(end: false), Dispatcher);
        _autosave.Start();
        _ = Task.Run(() => engine.RunAsync(_cts.Token));
    }

    /// <summary>
    /// Exit, from the tray menu or by closing the main window. The main window asks first when it has unsaved
    /// changes, and the user can cancel there.
    /// </summary>
    private void RequestExit()
    {
        if (_exiting) return;
        if (!_mainWindowClosed)
        {
            _mainWindow.Close(); // comes back here through Closed, unless cancelled
            return;
        }
        _exiting = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _cts.Cancel();
        _refresh?.Stop();
        _autosave?.Stop();
        if (_session is not null) SaveSession(end: true);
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
        if (_engine is null) return; // applied when the engine starts
        _engine.DiagnosticsDirectory = on ? DiagFramesDirectory : null;
        if (!on) return;
        AppendDiag(new
        {
            started = DateTimeOffset.Now,
            version = AppInfo.Version,
            os = Environment.OSVersion.VersionString,
            ocr = _engine.OcrLanguage,
            ocrInstalled = TextFinder.InstalledLanguages,
            gameWindow = _settings.GameWindow,
            hideFromCapture = _settings.Overlay.HideFromCapture,
        });
    }

    /// <summary>
    /// Records every read of the pickup log into recordings\&lt;start time&gt; (tray menu), for replaying and
    /// measuring the reading. Stops by itself after 3 minutes (or 200 MB). Local files only.
    /// </summary>
    private void SetRecording(bool on)
    {
        if (_engine is null) return;
        if (!on)
        {
            if (_engine.PickupRecording is { } running)
            {
                _engine.PickupRecording = null;
                running.Stop();
                RecordingStopped(running);
            }
            return;
        }
        if (_engine.PickupRecording is not null) return;
        var now = DateTimeOffset.Now;
        var dir = Path.Combine(AppInfo.SettingsDirectory, "recordings", $"{now:yyyyMMdd-HHmmss}");
        _engine.PickupRecording = new Vision.Diagnostics.PickupRecorder(dir, now.ToUniversalTime());
        if (_diagnostics) AppendDiag(new { at = now, recording = dir, state = "started" });
    }

    private void RecordingStopped(Vision.Diagnostics.PickupRecorder r)
    {
        if (!r.MarkReported()) return;
        if (_diagnostics) AppendDiag(new { at = DateTimeOffset.Now, recording = r.Directory, state = "stopped", reads = r.Reads });
        _tray.Notify("Pickup log recording stopped",
            r.Reads == 0 ? "Nothing was recorded: the pickup log wasn't read." : $"{r.Reads} reads saved in {r.Directory}");
    }

    private void WriteDiagnostics(SessionSnapshot s)
    {
        if (!_diagnostics || _engine is null || ++_diagTick % 5 != 0) return;
        var d = _engine.TakeDiagnostics();
        AppendDiag(new
        {
            at = s.At,
            state = _lastStatus?.State.ToString(),
            detail = _lastStatus?.Detail,
            window = _lastStatus?.Window is { } w ? $"{w.Window.ProcessName} '{w.Window.Title}' {w.ClientOnScreen}" : null,
            ocr = _engine.OcrLanguage,
            // Overlay windows that still show up in captures (and so can block what the tracker reads).
            overlayInCapture = OverlayWindows.NotHiddenFromCapture,
            read = d,
            exp = s.Exp,
            mesos = s.Mesos,
            drops = s.Drops,
            kills = s.Kills is { } k ? new { k.Seen, k.EstimatedMissed, k.Exp, k.OtherExp, k.OverCountedExp, k.Lines } : null,
            map = s.MapName,
            idle = s.Idle,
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
        if (_engine is not null) _engine.Suspended = on;
        _overlay.SetEditMode(on);
        _mainWindow.SyncState();
    }

    private void ToggleTimer(int i)
    {
        if (i >= _timers.Timers.Count) return;
        _timers.Timers[i].Toggle(DateTimeOffset.UtcNow);
        RefreshStats();
    }

    private void ResetTimer(int i)
    {
        if (i >= _timers.Timers.Count) return;
        _timers.Timers[i].Reset(DateTimeOffset.UtcNow);
        RefreshStats();
    }

    private TrackerSession NewSession() => new(_prices, _settings.PickupPatterns, level: _level, autoPause: _settings.AutoPause);

    /// <summary>
    /// A session that was running when MapleTracker last stopped without exiting (crash, shutdown) is in
    /// current-session.json: add it to sessions.jsonl.
    /// </summary>
    private static void RecoverSession()
    {
        try
        {
            SessionLog.Default().RecoverCurrent();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// end: the session is over (reset, exit): append it to sessions.jsonl. Otherwise the autosave: keep it in
    /// current-session.json, so a crash loses at most <see cref="SessionLog.AutosaveInterval"/>.
    /// </summary>
    private void SaveSession(bool end)
    {
        try
        {
            var log = SessionLog.Default();
            if (end) log.Append(_session.StartedAt, _session.Snapshot());
            else log.SaveCurrent(_session.StartedAt, _session.Snapshot());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Saves the session to sessions.jsonl and starts a new one. The timers keep running.</summary>
    private void ResetSession()
    {
        SaveSession(end: true);
        _session = NewSession();
        _timers.SessionReset();
        RefreshStats();
    }

    /// <summary>The reset hotkey works while playing, so show briefly that it happened.</summary>
    private void ResetSessionFromHotkey()
    {
        ResetSession();
        _tray.Notify("Session reset", "Saved to sessions.jsonl. A new session has started.");
    }

    /// <summary>Once a second, and right after a button: fill the panels and the stats window.</summary>
    private void RefreshStats()
    {
        if (_engine?.PickupRecording is { } recording && recording.IsOver(DateTimeOffset.UtcNow)) SetRecording(false);
        var snapshot = _session.Snapshot();
        _timers.Observe(snapshot, _settings.AutoPause.PauseTimers);
        var timers = TimerSnapshots();
        var meow = _meowDb.Status;
        _overlay.Refresh(StatsContent.Build(snapshot, meow, _lastStatus, timers, maxLines: 8));
        if (_statsWindow is { IsVisible: true } w)
            w.Refresh(StatsContent.Build(snapshot, meow, _lastStatus, timers, maxLines: 30), timers, _overlay.IsVisible);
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

    /// <summary>Panels, the stats window, or both, as chosen in the tray menu or the main window.</summary>
    private void ApplyDisplay(bool activateWindow)
    {
        var mode = _settings.Overlay.Display;
        if (mode == StatsDisplay.Window && _overlay.EditMode) ToggleEdit();
        _overlay.ShowPanels = mode != StatsDisplay.Window;
        if (mode == StatsDisplay.Panels) _statsWindow?.Hide();
        else ShowStatsWindow(activateWindow);
        _overlay.ApplyAppearance();
        if (_statsWindow is not null) _statsWindow.Topmost = _settings.Overlay.StatsWindow.Topmost;
        _mainWindow.SyncState();
        RefreshStats();
    }

    private void OpenStatsWindow() => ShowStatsWindow(activate: true);

    private void ShowStatsWindow(bool activate)
    {
        _statsWindow ??= new StatsWindow(_settings.Overlay.StatsWindow, _settings.Overlay.HideFromCapture,
            ResetSession, ToggleTimer, ResetTimer);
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

    private static void OpenDataFolder()
    {
        Directory.CreateDirectory(AppInfo.SettingsDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppInfo.SettingsDirectory}\"") { UseShellExecute = true });
    }
}
