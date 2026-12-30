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
using MapleTracker.Core.CozyMarkets;
using MapleTracker.Core.Diagnostics;
using MapleTracker.Core.Hotkeys;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Network;
using MapleTracker.Core.Characters;
using MapleTracker.Core.Party;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Sharing.Pool;
using MapleTracker.Core.Tracking;
using MapleTracker.Core.Updates;
using MapleTracker.Vision;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

namespace MapleTracker.App;

internal sealed class TrackerApp : Application
{
    private readonly CancellationTokenSource _cts = new();
    private SettingsStore _store = null!;
    private AppSettings _settings = null!;
    private PriceBook _prices = null!;
    private string _pricesPath = null!;
    private string _consumablesPath = null!;
    private GameDataClient _gameDataClient = null!;
    private GameDataStore? _gameData; // once loaded, in the background after start
    private bool _gameDataLoading;
    private ItemIcons _icons = null!;
    private CozyMarketsClient _cozy = null!;
    private string? _cozyKey; // decrypted once; only ever sent to cozy.markets, never logged
    private CozyPriceFile? _fmApplied; // the price file now in _prices.FreeMarket
    private DispatcherTimer? _fmTimer;
    private GatedHttpClient _http = null!;
    private PoolSharing _pool = null!;
    private Core.Sharing.Totals.SharedTotals _shared = null!;
    private SharingQuestionWindow? _sharingQuestion;
    private UpdateClient _updates = null!;
    private DispatcherTimer? _updateTimer;
    private UpdateWindow? _updateWindow;
    private readonly HashSet<AppVersion> _updatesOffered = []; // asked once per run; "Check now" asks again
    private TrackerSession _session = null!;
    private CharacterLevel _level = null!;
    private DispatcherTimer? _autosave;
    private TrackerEngine? _engine; // created once the main window shows: setting up OCR takes a moment
    private OverlayManager _overlay = null!;
    private TrayIcon _tray = null!;
    private HotkeyManager _hotkeys = null!;
    private readonly RateHistory _trends = new();
    private readonly HudDropList _hudDrops = new(); // which drop was just counted, for the HUD's +1
    private readonly AccuracyWatch _accuracy = new();
    private readonly Core.Streaming.StreamFiles _stream = new(Core.Streaming.StreamFiles.DefaultFolder);
    private bool _streamFailed; // told once that the stream files can't be written
    private GoalBook _goals = null!;
    private LearnedDrops _learned = null!;
    private PartyRoster _party = null!;
    private CharacterBook _characters = null!;
    private CharacterImages _characterImages = null!;
    private string? _sessionCharacter; // the character playing this session (its id); null until seen
    private bool _sessionCharacters; // more than one played it: the session has none
    private IReadOnlyList<GoalProgress> _goalProgress = [];
    private SessionHistory.Result? _history;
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
    private static readonly string DiagPreviousPath = Path.Combine(AppInfo.SettingsDirectory, "diag.previous.log");
    /// <summary>diag.log rolls over to diag.previous.log past this size, so the two never pass twice this.</summary>
    private const long MaxDiagBytes = 5 * 1024 * 1024;
    private static bool _diagRotatedThisRun;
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
        _consumablesPath = Path.Combine(AppInfo.SettingsDirectory, "consumables.json");
        _prices.Consumables = ConsumableCatalog.Load(_consumablesPath);
        _prices.Consumables.Changed += () => Dispatcher.BeginInvoke(Save); // restocks come from the engine's thread
        _prices.FreeMarket = new FreeMarketPrices(() => TimeSpan.FromDays(Math.Max(1, _settings.Profit.FmMaxAgeDays)));
        // An old monsters.json (the monster CSV, replaced by the game data) is left on disk, but no longer read.
        _http = new GatedHttpClient();
        _gameDataClient = new GameDataClient(_settings.GameData, _http, GameDataClient.DefaultCacheRoot,
            saveSettings: () => Dispatcher.BeginInvoke(Save));
        _icons = new ItemIcons(() => _gameData);
        _cozyKey = ApiKeyProtection.Unprotect(_settings.CozyMarkets.ProtectedKey);
        _cozy = new CozyMarketsClient(_settings.CozyMarkets, () => _cozyKey, _http, CozyMarketsClient.DefaultCacheDirectory,
            saveSettings: () => Dispatcher.BeginInvoke(Save));
        _cozy.Changed += () => Dispatcher.BeginInvoke(FreeMarketChanged); // downloads finish on another thread
        ApplyFreeMarketPrices();
        _gameDataClient.StatusChanged += () => Dispatcher.BeginInvoke(() => _mainWindow.GameDataChanged());
        // Sharing counts: no client (so nothing can be sent) until the server is live (PoolEndpoint.Host).
        _pool = new PoolSharing(_settings.Pool, new ApiKeyProtection.PoolSecret(_settings),
            PoolClient.Create($"{AppInfo.Name}/{AppInfo.Version} (+{AppInfo.ProjectUrl})"), PoolSharing.DefaultQueueDirectory,
            mapNames: () => _gameData?.MapNameIndex, // maps go by the game data's names: sessions wait until it is loaded
            saveSettings: () => Dispatcher.BeginInvoke(Save),
            jobOf: character => _characters?.Get(character)?.Job); // the book is safe from any thread; loaded just below
        _pool.Changed += () => Dispatcher.BeginInvoke(() => _mainWindow?.SharingChanged()); // sends finish on another thread
        // Everyone's totals: needs no opt-in, but no host means no client, so nothing is asked or read (every Release build until live).
        _shared = new Core.Sharing.Totals.SharedTotals(PoolClient.Create($"{AppInfo.Name}/{AppInfo.Version} (+{AppInfo.ProjectUrl})"),
            Core.Sharing.Totals.SharedTotals.DefaultCacheDirectory);
        _shared.Changed += () => Dispatcher.BeginInvoke(() => _mainWindow?.SharedTotalsChanged()); // downloads finish on another thread
        RemoveOldMeowDbCache();
        _updates = new UpdateClient(_settings.Updates, _http, AppInfo.Version,
            saveSettings: () => Dispatcher.BeginInvoke(Save));
        _updates.Changed += () => Dispatcher.BeginInvoke(() => _mainWindow?.UpdatesChanged()); // checks finish on another thread
        _level = new CharacterLevel(_settings.Character);
        _level.Changed += () => Dispatcher.BeginInvoke(Save); // level-ups come from the engine's thread
        _learned = LearnedDrops.Load(LearnedDrops.DefaultPath);
        _party = PartyRoster.Load(PartyRoster.DefaultPath, PartyNameReader.Match);
        _party.Changed += () => Dispatcher.BeginInvoke(SaveParty); // from the engine's thread
        _characters = CharacterBook.Load(CharacterBook.DefaultFolder, StatusName.Same);
        _characters.Changed += () => Dispatcher.BeginInvoke(SaveCharacters); // from the engine's thread
        _characterImages = new CharacterImages(_characters);
        RecoverSession();
        _session = NewSession();
        _timers = new StatTimers(_settings.Overlay.TimerNames);

        _goals = GoalBook.Load(GoalBook.DefaultPath);
        if (_goals.RemoveDone() > 0) SaveGoals();

        _overlay = new OverlayManager(_settings, Save);
        _hotkeys = new HotkeyManager(HotkeyAction);
        _hotkeys.Apply(_settings.Hotkeys!);

        var actions = new AppActions(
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
            SetAutoPause: SetAutoPause,
            FullLoot: () => _session.FullLoot,
            SetFullLoot: on => _session.FullLoot = on,
            Hud: () => _settings.Overlay.Hud,
            SetHud: SetHud,
            Compact: () => _settings.Overlay.Compact,
            SetCompact: SetCompact,
            RateWindow: () => _settings.Overlay.RateWindow,
            SetRateWindow: SetRateWindow,
            OpenStreamFolder: OpenStreamFolder,
            Diagnostics: () => _diagnostics,
            SetDiagnostics: on =>
            {
                _settings.Diagnostics = on;
                Save();
                SetDiagnostics(on);
            },
            Recording: () => _engine?.PickupRecording is not null,
            SetRecording: on =>
            {
                SetRecording(on);
                _mainWindow.SyncState();
            },
            HotkeyText: _hotkeys.TextFor,
            Exit: RequestExit);
        _tray = new TrayIcon(actions);

        // The main window: closing it exits MapleTracker.
        _mainWindow = new SettingsWindow(_settings, new SettingsHost(
            Actions: actions,
            Prices: _prices,
            GameData: () => _gameData,
            Icons: _icons.For,
            GameDataClient: _gameDataClient,
            LoadGameData: () => _ = LoadGameDataAsync(),
            CozyMarkets: _cozy,
            SetCozyKey: SetCozyKey,
            RefreshFreeMarket: force => _ = RefreshFreeMarketAsync(force),
            Session: () => _session,
            Save: Save,
            Refresh: RefreshStats,
            ApplyDisplay: () => ApplyDisplay(activateWindow: false),
            ArrangeTimers: slots =>
            {
                _timers.Arrange(slots);
                RefreshStats();
            },
            Level: _level,
            ApplyHotkeys: () =>
            {
                _hotkeys.Apply(_settings.Hotkeys!);
                if (_hotkeys.InUse.Count > 0)
                    _tray.Notify("Some hotkeys are in use", "Another program already uses: " +
                                                           string.Join(", ", _hotkeys.InUse.Select(HotkeyActions.LabelOf)) + ".");
            },
            HotkeysInUse: () => _hotkeys.InUse,
            SuspendHotkeys: on => _hotkeys.Suspended = on,
            Goals: _goals,
            Party: _party,
            GoalsChanged: () =>
            {
                SaveGoals();
                RefreshStats();
            },
            History: () => _history ??= SessionHistory.Default().Read(),
            Updates: _updates,
            CheckForUpdates: () => _ = CheckForUpdatesAsync(manual: true),
            OfferUpdate: () =>
            {
                if (_updates.Latest is { } latest) OfferUpdate(latest, activate: true);
            },
            Characters: _characters,
            CharacterImage: _characterImages.For,
            DescribeCharacter: _characterImages.Describe,
            RetakeCharacter: id => _ = RetakeCharacterAsync(id),
            ForgetCharacter: ForgetCharacter,
            MapScene: map => _gameData?.SceneFor(map),
            MapSceneLoading: map => _gameData?.SceneLoading(map) == true,
            Pool: _pool,
            ShareNow: () => _ = ShareSessionsAsync(),
            Shared: _shared));
        _mainWindow.Closed += (_, _) =>
        {
            _mainWindowClosed = true;
            RequestExit();
        };
        MainWindow = _mainWindow;
        _mainWindow.Show();
        ApplyDisplay(activateWindow: false);
        if (_hotkeys.InUse.Count > 0)
            _tray.Notify("Some hotkeys are in use", "Another program already uses the hotkey for: " +
                                                   string.Join(", ", _hotkeys.InUse.Select(HotkeyActions.LabelOf)) +
                                                   ". Pick another one in MapleTracker → Hotkeys.");

        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(StartEngine));
        StartUpdateChecks();
        _ = ShareSessionsAsync(); // what was saved at the last exit, or recovered after a crash
    }

    /// <summary>
    /// After a session is saved (reset) and at start-up, in the background: while sharing is on, builds the sessions saved
    /// since last time and sends what is waiting; while it is off and never asked, asks once. Not live: does nothing.
    /// </summary>
    private async Task ShareSessionsAsync()
    {
        if (_pool.Status == PoolStatus.Unavailable) return;
        try
        {
            var history = await Task.Run(() => SessionHistory.Default().Read().Sessions);
            if (_exiting) return;
            if (_pool.IsOn)
            {
                await Task.Run(() => _pool.Enqueue(history));
                await Task.Run(() => _pool.SendAsync(_cts.Token));
            }
            else if (await Task.Run(() => _pool.QuestionDue(history)) is { } preview && !_exiting)
                AskToShare(preview);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The one-time question. It doesn't take the focus (the game may be in front); while the overlay is being arranged it
    /// waits for the next session.
    /// </summary>
    private void AskToShare(PoolPreview preview)
    {
        if (_sharingQuestion is not null || _overlay.EditMode) return;
        _sharingQuestion = new SharingQuestionWindow(preview,
            share: () =>
            {
                _pool.Enable(preview);
                _ = ShareSessionsAsync();
            },
            asked: () =>
            {
                _pool.MarkAsked();
                _sharingQuestion = null;
                _mainWindow.SharingChanged();
            }) { ShowActivated = false };
        _sharingQuestion.Show();
    }

    /// <summary>What each hotkey does. The same actions as the tray menu and the main window.</summary>
    private Action? HotkeyAction(string id)
    {
        if (HotkeyActions.Timer(id) is { } timer)
            return timer.Reset ? () => ResetTimer(timer.Index) : () => ToggleTimer(timer.Index);
        return id switch
        {
            HotkeyActions.Arrange => ToggleEdit,
            HotkeyActions.ResetSession => ResetSessionFromHotkey,
            HotkeyActions.TogglePanels => () => _overlay.Hidden = !_overlay.Hidden,
            HotkeyActions.Compact => () => SetCompact(!_settings.Overlay.Compact),
            HotkeyActions.AutoPause => () =>
            {
                SetAutoPause(!_settings.AutoPause.Enabled);
                // Nothing on screen may show it, so confirm it.
                _tray.Notify(_settings.AutoPause.Enabled ? "Auto-pause on" : "Auto-pause off",
                    _settings.AutoPause.Enabled ? "Idle time stops counting." : "AFK time counts as play time.");
            },
            HotkeyActions.StatsWindow => () => SetStatsWindowShown(_statsWindow is not { IsVisible: true }, activate: false),
            HotkeyActions.RateWindow => () => SetRateWindow(RateSet.Next(_settings.Overlay.RateWindow)),
            HotkeyActions.RecordPickupLog => () =>
            {
                SetRecording(_engine?.PickupRecording is null);
                // Stopping is confirmed by RecordingStopped; starting shows nowhere else while playing.
                if (_engine?.PickupRecording is not null)
                    _tray.Notify("Recording the pickup log", "For 3 minutes, into the 'recordings' folder.");
            },
            _ => null,
        };
    }

    private void SetAutoPause(bool on)
    {
        _settings.AutoPause.Enabled = on;
        Save();
        RefreshStats();
        _mainWindow.SyncState();
    }

    /// <summary>The rates in the panels: over the last 5 minutes, the last hour or the session.</summary>
    private void SetRateWindow(RateWindow window)
    {
        _settings.Overlay.RateWindow = window;
        Save();
        RefreshStats();
        _mainWindow.SyncState();
    }

    /// <summary>The HUD (one card) or a panel per section over the game.</summary>
    private void SetHud(bool on)
    {
        _settings.Overlay.Hud = on;
        Save();
        _overlay.ApplyMode();
        RefreshStats();
        _mainWindow.SyncState();
    }

    private void SetCompact(bool on)
    {
        _settings.Overlay.Compact = on;
        Save();
        _overlay.ApplyMode();
        RefreshStats();
        _mainWindow.SyncState();
    }

    private void StartEngine()
    {
        if (_exiting) return;
        TrackerEngine engine;
        try
        {
            engine = new TrackerEngine(_settings, () => _session) { Party = _party };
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
        WatchCharacters(engine.Characters);
        // A reading is the job of the name in its own frame, never of whoever the app thinks is playing. The book is safe from any thread.
        engine.Jobs.Read += reading =>
        {
            if (reading.Name is { } name) _characters.JobRead(name, reading.Key);
        };
        engine.SlotIcons = new Vision.Readers.SlotIconSource(() => _gameData);
        // Every name is drawn and compared, so the pixels say which is closest; one not expected where the character is
        // (DropVocabulary) is taken only when it fits for sure.
        engine.ItemNames = () => _gameData?.DropNamesByTab;
        engine.ExpectedItem = item =>
        {
            if (_gameData is not { } data) return true;
            var map = _session?.MapName;
            return data.Vocabulary.Expected(item, map, map is null ? null : data.MobsOnMap(map), _learned, _shared.DropRates);
        };
        engine.PickupRecordingStopped += r => Dispatcher.BeginInvoke(() => RecordingStopped(r));
        SetDiagnostics(_diagnostics);

        engine.StatusChanged += status => Dispatcher.BeginInvoke(() => OnEngineStatus(status));
        _refresh = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
            (_, _) => RefreshStats(), Dispatcher);
        _refresh.Start();
        _autosave = new DispatcherTimer(SessionLog.AutosaveInterval, DispatcherPriority.Background, (_, _) =>
        {
            SaveSession(end: false);
            SaveGoals();
            SaveLearned();
        }, Dispatcher);
        _autosave.Start();
        _ = Task.Run(() => engine.RunAsync(_cts.Token));
        _ = LoadGameDataAsync();
        // Free Market prices: asks only when a new file is due (every 6 hours), so checking often costs nothing.
        _ = RefreshFreeMarketAsync(force: false);
        _ = RefreshSharedTotalsAsync();
        // Both ask only when a file is due (prices every 6 hours, everyone's totals once a day), so checking often costs nothing.
        _fmTimer = new DispatcherTimer(TimeSpan.FromMinutes(5), DispatcherPriority.Background, (_, _) =>
        {
            _ = RefreshFreeMarketAsync(force: false);
            _ = RefreshSharedTotalsAsync();
        }, Dispatcher);
        _fmTimer.Start();
    }

    /// <summary>
    /// Downloads Cozy Markets' prices for the chosen world when a new file is due, or now (<paramref name="force"/>: the
    /// "Check now" button, a new key). <see cref="FreeMarketChanged"/> follows through the client's Changed event.
    /// </summary>
    private async Task RefreshFreeMarketAsync(bool force)
    {
        try
        {
            var result = await Task.Run(() => _cozy.RefreshAsync(force, _cts.Token));
            if (_diagnostics && result != CozyRefresh.NotNeeded)
                AppendDiag(new
                {
                    at = DateTimeOffset.Now,
                    fmPrices = "cozy.markets",
                    world = _cozy.World,
                    result = result.ToString(),
                    status = _cozy.Status.ToString(),
                    problem = _cozy.Problem,
                    items = _cozy.Prices?.Items.Count,
                    updated = _cozy.Prices?.UpdatedAt,
                });
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Everyone's totals (drop-rates.json, training.json) when a day has passed since they were last checked; nothing without a
    /// host. Shown through the totals' Changed event.
    /// </summary>
    private async Task RefreshSharedTotalsAsync()
    {
        if (!_shared.Available) return;
        try
        {
            var result = await Task.Run(() => _shared.RefreshAsync(_cts.Token));
            if (_diagnostics && result != Core.Sharing.Totals.SharedRefresh.NotNeeded)
                AppendDiag(new
                {
                    at = DateTimeOffset.Now, sharedTotals = result.ToString(), problem = _shared.Problem,
                    dropRates = _shared.DropRates?.GeneratedAt, training = _shared.Training?.GeneratedAt,
                });
            if (result != Core.Sharing.Totals.SharedRefresh.NotNeeded) _mainWindow?.SharedTotalsChanged();
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>A new key from the Prices tab's Free Market part (null: removed). Stored encrypted; a new key is tried at once.</summary>
    private void SetCozyKey(string? key)
    {
        key = string.IsNullOrWhiteSpace(key) ? null : key.Trim();
        _settings.CozyMarkets.ProtectedKey = key is null ? null : ApiKeyProtection.Protect(key);
        _cozyKey = key;
        Save();
        _cozy.KeyChanged();
        if (key is not null) _ = RefreshFreeMarketAsync(force: true);
    }

    /// <summary>The prices, world or status changed: use the new prices and show it.</summary>
    private void FreeMarketChanged()
    {
        ApplyFreeMarketPrices();
        _mainWindow?.FreeMarketChanged();
    }

    /// <summary>
    /// Fills the online Free Market prices from the chosen world's file (none when switched off). Prices typed in on the
    /// Prices tab ("Your prices") still win over these.
    /// </summary>
    private void ApplyFreeMarketPrices()
    {
        var file = _cozy.Status == CozyMarketsStatus.Off ? null : _cozy.Prices;
        if (ReferenceEquals(file, _fmApplied)) return; // a 304 or a status change keeps the same file
        _fmApplied = file;
        _prices.FreeMarket!.ReplaceAll(file?.ToFmPrices() ?? []);
    }

    /// <summary>
    /// In the background: picks the game data build (the newest release build of Classic World) and loads its lists,
    /// from the cache or maplestory.io. Without it the tracker works as before: kills unnamed, only typed-in prices.
    /// </summary>
    private async Task LoadGameDataAsync()
    {
        if (_gameData is not null || _gameDataLoading) return;
        _gameDataLoading = true;
        try
        {
            var (version, changed) = await Task.Run(() => _gameDataClient.PickVersionAsync(_cts.Token));
            if (version is null) return;
            if (changed && _diagnostics) AppendDiag(new { at = DateTimeOffset.Now, gameData = version, change = "new build" });
            var store = await Task.Run(() => GameDataStore.LoadAsync(_gameDataClient, version, ct: _cts.Token));
            if (store is null) return;
            _gameData = store;
            _prices.GameData = store;
            if (_diagnostics)
                AppendDiag(new { at = DateTimeOffset.Now, gameData = version, mobs = store.Mobs.Count, items = store.Items.Count, maps = store.Maps.Count });
            _mainWindow.GameDataChanged();
            RefreshStats();
            _ = ShareSessionsAsync(); // sessions waiting for the map names (sharing on), or the question
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _gameDataLoading = false;
        }
    }

    /// <summary>
    /// The game was found, lost, came to the front or went to the back. Only the overlay panels follow this: the main
    /// window and the stats window are never hidden, moved or minimized because of the game (a test checks this
    /// method never shows or hides them). While nothing is read, they say so instead.
    /// </summary>
    private void OnEngineStatus(EngineStatus status)
    {
        _lastStatus = status;
        _overlay.OnStatus(status);
        _tray.SetStatus(status.Detail);
        _mainWindow.SetStatus(status);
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
        _fmTimer?.Stop();
        _updateTimer?.Stop();
        if (_session is not null) SaveSession(end: true);
        // Sharing: exiting only queues this session (built once, sent at the next start); nothing is sent now.
        if (_pool is { IsOn: true }) QueueForSharing();
        if (_goals is not null) SaveGoals();
        if (_learned is not null) SaveLearned();
        if (_party is not null) SaveParty();
        if (_characters is not null) SaveCharacters();
        _statsWindow?.CloseForGood(); // remembers its position before settings are saved
        if (_settings is not null) Save();
        _hotkeys?.Dispose();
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
        // Each run starts its own diag.log; the run before is kept as diag.previous.log.
        if (!_diagRotatedThisRun)
        {
            _diagRotatedThisRun = true;
            RotateDiag();
        }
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
    /// Records every read of the pickup log, and every look at it in between, into recordings\&lt;start time&gt;
    /// (tray menu), for replaying and measuring the reading. Stops by itself after 3 minutes (or 500 MB). Local files only.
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
        if (_diagnostics) AppendDiag(new { at = DateTimeOffset.Now, recording = r.Directory, state = "stopped", reads = r.Reads, looks = r.Looks });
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
            kills = s.Kills is { } k
                ? new { k.Seen, k.EstimatedMissed, k.Exp, k.OtherExp, k.OverCountedExp, k.BonusUnread, k.MissedUnknown, k.Party, k.MobsDoNotFit, k.Lines }
                : null,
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
            if (new FileInfo(DiagPath) is { Exists: true, Length: > MaxDiagBytes }) RotateDiag();
            File.AppendAllText(DiagPath, System.Text.Json.JsonSerializer.Serialize(entry) + Environment.NewLine);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Moves diag.log to diag.previous.log (replacing it), so the next entry starts a new file.</summary>
    private static void RotateDiag()
    {
        try
        {
            if (File.Exists(DiagPath)) File.Move(DiagPath, DiagPreviousPath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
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
        _prices.Consumables?.Save(_consumablesPath);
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

    private TrackerSession NewSession()
    {
        var session = new TrackerSession(_prices, _settings.PickupPatterns, level: _level, autoPause: _settings.AutoPause,
            profit: _settings.Profit)
        {
            MobsForMap = map => _gameData?.MobsOnMap(map),
            CorrectMapName = map => _gameData?.CorrectMapName(map),
            Learned = _learned,
            SharedDrops = () => _shared.DropRates,
        };
        // A stack sold or dropped (a big fall in a quick slot count) isn't use: say so in diag.log.
        session.PotionNotUsed += (item, gone) =>
        {
            if (_diagnostics) AppendDiag(new { at = DateTimeOffset.Now, quickslot = "not-used", item, gone });
        };
        return session;
    }

    /// <summary>
    /// A session that was running when MapleTracker last stopped without exiting (crash, shutdown) is in
    /// current-session.json: add it to sessions.jsonl.
    /// </summary>
    /// <summary>
    /// meowdb lookups were removed (they were never switched on): its cache folder, if an older version made one, goes.
    /// </summary>
    private static void RemoveOldMeowDbCache()
    {
        try
        {
            var folder = Path.Combine(AppInfo.CacheDirectory, "meowdb");
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left for the next start.
        }
    }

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
            if (end) log.Append(_session.StartedAt, _session.Snapshot(), _session.DropStretches(), _session.PartySummary(_party, fresh: true), SessionCharacter);
            else log.SaveCurrent(_session.StartedAt, _session.Snapshot(), _session.DropStretches(), _session.PartySummary(_party, fresh: true), SessionCharacter);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void QueueForSharing()
    {
        try
        {
            _pool.Enqueue(SessionHistory.Default().Read().Sessions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Saves the session to sessions.jsonl and starts a new one. The timers keep running.</summary>
    private void ResetSession()
    {
        SaveSession(end: true);
        _ = ShareSessionsAsync();
        _history = null; // read again, with this session in it
        _session = NewSession();
        (_sessionCharacter, _sessionCharacters) = (_characters.Current?.Id, false); // the one playing now, until another is seen
        _timers.SessionReset();
        _trends.Clear();
        _accuracy.Reset();
        _mainWindow.HistoryChanged();
        RefreshStats();
        SaveGoals(); // goals move what this session added into what they carry
    }

    /// <summary>What was learned to drop where (learned-drops.json), when something was.</summary>
    private void SaveLearned()
    {
        if (!_learned.Dirty) return;
        try
        {
            _learned.Save(LearnedDrops.DefaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The character playing the running session; null before one is seen, or when more than one played it.</summary>
    private string? SessionCharacter => _sessionCharacters ? null : _sessionCharacter;

    /// <summary>
    /// The engine says which character is playing (from the status bar) and hands over its picture once taken. Both come from the engine's
    /// thread; the book is safe from any thread.
    /// </summary>
    private void WatchCharacters(CharacterWatch watch)
    {
        watch.WantsPicture = _characters.WantsPicture;
        watch.Seen += sighting =>
        {
            var c = _characters.Seen(sighting.Fingerprint, sighting.Name, DateTimeOffset.Now);
            Dispatcher.BeginInvoke(() =>
            {
                if (_sessionCharacter is null) _sessionCharacter = c.Id;
                else if (_sessionCharacter != c.Id) _sessionCharacters = true;
            });
        };
        watch.PictureTaken += async (fingerprint, picture) =>
        {
            if (_characters.ByFingerprint(fingerprint) is not { } c) return;
            var path = _characters.PicturePath(c.Id);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await picture.Picture.SavePngAsync(path, keepAlpha: true);
                _characters.PictureSaved(c.Id, DateTimeOffset.Now);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                // Not saved: the picture is taken again the next time the character stands still.
            }
        };
    }

    /// <summary>"Take again": a new picture of this character, in another pose than the one it has.</summary>
    private async Task RetakeCharacterAsync(string id)
    {
        if (_characters.Get(id) is not { } c) return;
        Vision.Imaging.Frame? old = null;
        try
        {
            if (c.PictureTaken is not null && File.Exists(_characters.PicturePath(id))) old = await Vision.Imaging.Frame.LoadAsync(_characters.PicturePath(id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
        }
        _characters.TakeAgain(id);
        _engine?.Characters.Retake(c.Fingerprint, old);
        _mainWindow.RefreshCharacters();
    }

    /// <summary>Forgets a character and its picture. If it is the one playing, it is seen again as somebody new.</summary>
    private void ForgetCharacter(string id)
    {
        _characters.Forget(id);
        if (_sessionCharacter == id) _sessionCharacter = null;
        _engine?.Characters.SeeAgain();
    }

    private void SaveCharacters()
    {
        if (!_characters.Dirty) return;
        try
        {
            _characters.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void SaveParty()
    {
        if (!_party.Dirty) return;
        try
        {
            _party.Save(PartyRoster.DefaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void SaveGoals()
    {
        try
        {
            _goals.Save(GoalBook.DefaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The reset hotkey works while playing, so show briefly that it happened.</summary>
    private void ResetSessionFromHotkey()
    {
        ResetSession();
        _tray.Notify("Session reset", "Saved to sessions.jsonl. A new session has started.");
    }

    /// <summary>
    /// Potion use is counted once quick slots can be named by their icons, which come with the game data. Without it,
    /// meso goals say potion cost isn't counted.
    /// </summary>
    private bool PotionUseTracked => _gameData is not null;

    /// <summary>
    /// Once a second, and right after a button: fill the panels, the stats window and the main window, follow the
    /// goals and sample the trend lines.
    /// </summary>
    private void RefreshStats()
    {
        if (_engine?.PickupRecording is { } recording && recording.IsOver(DateTimeOffset.UtcNow)) SetRecording(false);
        var snapshot = _session.Snapshot();
        _timers.Observe(snapshot, _settings.AutoPause.PauseTimers);
        var timers = TimerSnapshots();
        _trends.Observe(snapshot, reading: _lastStatus?.State == EngineState.Reading);
        var eta = LevelEtas.Compute(snapshot, _settings.Overlay.LevelEta, timers);
        _goalProgress = _goals.Update(snapshot, new GoalContext(_session.StartedAt, _level.Level, eta.Rate, PotionUseTracked));
        if (_goalProgress.Any(g => g.JustDone))
        {
            _overlay.Flash();
            SaveGoals();
        }

        var accuracy = ObserveAccuracy(snapshot);
        var party = _session.PartySummary(_party);
        var extras = new StatsExtras(eta, _trends.Exp, _trends.Mesos, _goalProgress, _icons.For,
            RateSet.From(snapshot, _trends), _settings.Overlay.RateWindow, accuracy, accuracy is null ? null : RecordHint(),
            party, _settings.Overlay.PartyLine);
        var mobs = snapshot.MapName is { } map ? _gameData?.MobsOnMap(map) : null;
        var mapMobs = StatsContent.MapMobs(mobs, _gameData is not null, snapshot.MapName is not null);
        var trends = _settings.Overlay.ShowTrends;
        var compactLines = StatsContent.CompactLines(snapshot, timers, extras);
        var hud = StatsContent.Hud(snapshot, _lastStatus, extras,
            _hudDrops.Update(snapshot.Drops, snapshot.At, _settings.Overlay.HudDrops));
        _overlay.Refresh(StatsContent.Build(snapshot, mapMobs, _lastStatus, timers, maxLines: 4, extras, trends && !_settings.Overlay.Compact),
            compactLines, hud);
        WriteStream(compactLines, snapshot.At);
        if (_statsWindow is { IsVisible: true } w)
            w.Refresh(StatsContent.Build(snapshot, mapMobs, _lastStatus, timers, maxLines: 30, extras, trends, window: true), timers, _overlay.IsVisible, _lastStatus);
        _mainWindow.ShowLive(new LiveView(snapshot, _session.StartedAt, timers, _lastStatus, eta, _trends, _goalProgress,
            StatsContent.AccuracyText(accuracy, accuracy is null ? null : RecordHint()), party, SessionCharacter));
        WriteDiagnostics(snapshot);
    }

    /// <summary>
    /// Whether the tracking is off now (<see cref="AccuracyWatch"/>): the panels then say so, so you know to record.
    /// With diagnostics on, diag.log notes when that starts and ends.
    /// </summary>
    private AccuracyAlert? ObserveAccuracy(SessionSnapshot s)
    {
        var before = _accuracy.Alert;
        var alert = _accuracy.Observe(s.At, AccuracyCounters.From(s), AccuracyWatch.MisfitMap(s));
        if (_diagnostics && (alert is null) != (before is null))
            AppendDiag(new { at = s.At, accuracy = alert?.Describe() ?? "ok again" });
        return alert;
    }

    /// <summary>How to record the pickup log now, after the alert: "recording…", "record: F7" or the tray menu.</summary>
    private string RecordHint() =>
        _engine?.PickupRecording is not null ? "recording…"
        : _hotkeys.TextFor(HotkeyActions.RecordPickupLog) is { } key ? $"record: {key}"
        : "record: tray menu";

    /// <summary>
    /// The stream view (Display → Stream view): the chosen sections' compact lines, written to files in the data
    /// folder for OBS. Only while it is on; a folder that can't be written is reported once, in the tray.
    /// </summary>
    private void WriteStream(IReadOnlyDictionary<string, string> compactLines, DateTimeOffset at)
    {
        if (!_settings.Stream.Enabled) return;
        var lines = _settings.Stream.Sections
            .Select(id => (id, Title: StatsContent.Sections.FirstOrDefault(s => s.Id == id).Title))
            .Where(s => s.Title is not null && compactLines.ContainsKey(s.id))
            .Select(s => new Core.Streaming.StreamLine(s.id, s.Title, compactLines[s.id], Palette.Hex(Palette.SectionAccent(s.id))))
            .ToList();
        try
        {
            _stream.Write(lines, at);
            _streamFailed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_streamFailed) return;
            _streamFailed = true;
            _tray.Notify("Stream view not written", ex.Message);
        }
    }

    private void OpenStreamFolder()
    {
        Directory.CreateDirectory(_stream.Folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_stream.Folder}\"") { UseShellExecute = true });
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
        SetStatsWindowShown(mode != StatsDisplay.Panels, activateWindow);
        _overlay.ApplyAppearance();
        _overlay.ApplyMode();
        if (_statsWindow is not null) _statsWindow.Topmost = _settings.Overlay.StatsWindow.Topmost;
        _mainWindow.SyncState();
        RefreshStats();
    }

    private void OpenStatsWindow() => SetStatsWindowShown(true, activate: true);

    /// <summary>
    /// The one place the stats window is shown or hidden: by the user (buttons, tray menu, hotkey) or by the choice
    /// of where to show the stats. Never because of what the game does.
    /// </summary>
    private void SetStatsWindowShown(bool shown, bool activate)
    {
        if (!shown)
        {
            _statsWindow?.Hide();
            return;
        }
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

    // ── Updates ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Looks for a new version 15 seconds after start, then every half hour asks the client, which only sends a request
    /// every 12 hours. A new version is offered in <see cref="UpdateWindow"/>: nothing is downloaded until the player
    /// chooses to update.
    /// </summary>
    private void StartUpdateChecks()
    {
        _ = FirstCheckAsync();
        _updateTimer = new DispatcherTimer(TimeSpan.FromMinutes(30), DispatcherPriority.Background,
            (_, _) => _ = CheckForUpdatesAsync(manual: false), Dispatcher);
        _updateTimer.Start();

        async Task FirstCheckAsync()
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), _cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await CheckForUpdatesAsync(manual: false);
        }
    }

    /// <summary>
    /// Asks GitHub for the newest release (when due, or now when <paramref name="manual"/>: "Check now"). A new version is
    /// offered once per run, unless the player skipped it; "Check now" offers it again, skipped or not.
    /// </summary>
    private async Task CheckForUpdatesAsync(bool manual)
    {
        UpdateCheck result;
        try
        {
            result = await Task.Run(() => _updates.CheckAsync(force: manual, _cts.Token));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (_exiting) return;
        _mainWindow.UpdatesChanged();
        if (_diagnostics && result != UpdateCheck.Unavailable)
            AppendDiag(new { at = DateTimeOffset.Now, kind = "UpdateCheck", result = result.ToString(), latest = _updates.Latest?.Version.ToString(), problem = _updates.Problem });

        if (result != UpdateCheck.Available || _updates.Latest is not { } release) return;
        if (!manual && (_updates.IsSkipped(release) || _updates.InstallsOnExit == release.Version || !_updatesOffered.Add(release.Version))) return;
        _updatesOffered.Add(release.Version);
        OfferUpdate(release, activate: manual);
    }

    /// <summary>
    /// Shows the update prompt. One found on its own doesn't take the focus (the game may be in front); while the overlay
    /// is being arranged, a tray message says so instead.
    /// </summary>
    private void OfferUpdate(ReleaseInfo release, bool activate)
    {
        if (_updateWindow is not null)
        {
            if (activate) _updateWindow.Activate();
            return;
        }
        if (!activate && _overlay.EditMode)
        {
            _tray.Notify($"MapleTracker v{release.Version} is out", "Open MapleTracker → Updates to update.");
            return;
        }

        var window = new UpdateWindow(_updates, release, ExitForUpdate) { ShowActivated = activate };
        // Asked for from the main window: on top of it. Found on its own: a window of its own, with a taskbar button, so
        // it shows even while the main window is minimized.
        if (activate && _mainWindow.IsVisible) window.Owner = _mainWindow;
        _updateWindow = window;
        window.Closed += (_, _) =>
        {
            _updateWindow = null;
            _mainWindow.UpdatesChanged();
        };
        window.Show();
    }

    /// <summary>
    /// "Update now": exits the usual way (the session is saved to History, settings are saved). False when the player
    /// cancelled (the main window asks first when it has unsaved changes): the update then installs at the next exit.
    /// </summary>
    private bool ExitForUpdate()
    {
        RequestExit();
        return _exiting;
    }

    private static void OpenDataFolder()
    {
        Directory.CreateDirectory(AppInfo.SettingsDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppInfo.SettingsDirectory}\"") { UseShellExecute = true });
    }
}
