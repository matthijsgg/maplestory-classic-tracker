using System.Diagnostics;
using MapleTracker.Core.Diagnostics;
using MapleTracker.Core.Parsing;
using MapleTracker.Core.Party;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Diagnostics;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision;

public enum EngineState
{
    /// <summary>No game window found.</summary>
    NoGame,

    /// <summary>The game is minimized or another window is in front: nothing is read.</summary>
    Paused,

    /// <summary>The game is in front but the status bar hasn't been found yet.</summary>
    Searching,

    Reading,
}

/// <param name="Display">How the game shows itself in its window; null while that isn't known.</param>
/// <param name="Advice">A line for the user about what keeps the tracker from reading (<see cref="FilterNotice"/>); null: nothing known.</param>
public sealed record EngineStatus(EngineState State, GameWindowState? Window, string Detail, UiDisplay? Display = null, string? Advice = null);

/// <summary>What the readers saw, for the local diagnostics log. Only produced while diagnostics are on.</summary>
public sealed record EngineDiagnostics(
    DateTimeOffset At,
    int FrameWidth,
    int FrameHeight,
    StatusBarLayout? StatusBar,
    string? RawExp,
    string? RawHp,
    string? RawMp,
    bool MinimapFound,
    string? MinimapRead,
    bool MesoLabelFound,
    long? InventoryMesos,
    IReadOnlyList<string> PickupText,
    IReadOnlyList<string> FramesSaved,
    IReadOnlyList<RegionStats>? Regions = null,
    IReadOnlyList<string>? PickupCounted = null,
    IReadOnlyList<string>? QuickSlots = null,
    IReadOnlyDictionary<string, long>? QuickSlotsUsed = null,
    string? StretchedFrom = null, // the window's size when the game stretches its picture to fill it
    string? Stretch = null, // how the stretch is undone, and what that leaves over (StretchChooser.Describe)
    string? Display = null, // the display setting seen (UiDisplay), or "Deciding"
    string? RawLevel = null,
    string? PartyPanel = null, // "2 rows, 1 lit", "none", or null when not read
    IReadOnlyList<string>? QuickSlotItems = null, // "r0c3 Meat", or "r1c3 ? (closest Lemon 31.2)"
    IReadOnlyList<string>? PickupNameFits = null, // per item line: the drawn names that fit best, and which was taken
    string? Character = null, // what the character's picture is waiting for ("collecting, 12 copies"); never the name
    string? PickupFade = null); // how the pickup log's lines fade, as measured (LineFade)

/// <summary>
/// The read loop: locate the game window → find UI elements (every few seconds, or when readings fail) →
/// every check, copy only the small areas that are read, and read each one only when its text changed (or
/// when it hasn't been read for a while) → feed the session. Reads only while the game is in front.
/// </summary>
public sealed class TrackerEngine
{
    private static readonly TimeSpan FindEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FindAfterFailing = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PartyPanelEvery = TimeSpan.FromSeconds(1);

    /// <summary>How often the kills are compared with the party's levels.</summary>
    private static readonly TimeSpan PartyLevelsEvery = TimeSpan.FromSeconds(30);
    private const int MaxFramesKept = 80;

    private readonly AppSettings _settings;
    private readonly Func<TrackerSession> _session;
    private readonly TimeProvider _time;
    private readonly GameWindowLocator _locator;
    private readonly TextFinder _ocr = new();
    private readonly StatusBarReader _status = new(GlyphClassifier.LoadDefault());
    private readonly PickupLogReader _pickups;
    private readonly MinimapReader _minimap;
    private readonly InventoryMesoReader _inventory;
    private readonly TimeSpan _checkEvery;

    // When to read each area. Status bar and inventory are read once more after a change, because their
    // trackers only accept a new value once it has been read twice.
    private readonly ChangeGate _statusGate, _pickupGate, _minimapGate, _inventoryGate, _quickSlotGate;

    // Quick slot counts per item once a slot's item is named by its icon, per slot ("r0c3") before; confirmed when read the
    // same twice, and a slot not named whose icon changes starts over. For diag.log; the session counts potion use.
    private readonly ConsumableTracker _slotCounts = new();
    private readonly Dictionary<string, int> _slotIcons = new();
    private readonly Dictionary<string, SlotName> _slotNames = new();
    private bool _slotUnknown;
    private bool _shopOpen, _shopOpened; // the shop window is open; it just opened (for a diagnostics frame)

    /// <summary>A slot's item as named from its icon, for the icon it had (hash) and the icons known then.</summary>
    private sealed record SlotName(int Hash, int IconsKnown, SlotIconMatch Match, bool Reported = false);

    /// <summary>
    /// The potions' and food's icons (from the game data), to name quick slots by. Null or empty: slots are only
    /// logged, and potion use isn't counted.
    /// </summary>
    public SlotIconSource? SlotIcons { get; set; }
    private QuickSlotPanel? _quickSlots;

    /// <summary>The game data's item names by tab, to read the pickup log's item names as (see <see cref="PickupLogReader.ItemNames"/>).</summary>
    public Func<IReadOnlyDictionary<string, IReadOnlyCollection<string>>?>? ItemNames
    {
        get => _pickups.ItemNames;
        set => _pickups.ItemNames = value;
    }

    /// <summary>Whether an item is expected to drop where the character is now (see <see cref="PickupLogReader.ExpectedItem"/>).</summary>
    public Func<string, bool>? ExpectedItem
    {
        get => _pickups.ExpectedItem;
        set => _pickups.ExpectedItem = value;
    }

    private StatusBarLayout? _layout;
    private TextLine? _minimapTitle;
    private TextWord? _mesoLabel;
    private DateTimeOffset _lastFind = DateTimeOffset.MinValue, _lastStatusOk;
    private (int W, int H) _frameSize, _windowSize; // the size the game draws at, and its window's size
    private StretchModel? _stretch; // how the game blurs its picture when it stretches it; null when it doesn't, or when that is undone
    private readonly StretchChooser _chooser = new(); // how the game shows itself in the window, and so how that is captured
    private readonly FilterNotice _filterNotice = new();
    private bool _logRead; // a line of the pickup log was read in this check
    private readonly HashSet<(int W, int H, UiDisplay?)> _rawSaved = new(); // what a raw diagnostics frame was saved of since the start
    private readonly StretchedCountCache _countCache = new();
    private StatusBarReading? _lastReading;

    private readonly object _diagLock = new();
    private EngineDiagnostics? _diag;
    private readonly List<string> _diagPickupText = new();
    private readonly List<string> _diagPickupCounted = new();
    private readonly List<string> _diagNameFits = new();
    private readonly List<string> _diagFramesSaved = new();
    private readonly ScreenshotPolicy _screenshots = new();
    private TrackerSession? _shotSession;
    private int? _prevHp, _prevMp;
    private string? _prevMap;

    /// <summary>The last minimap readings' keys, newest last (<see cref="MapNames.Confirmed"/>).</summary>
    private readonly List<string> _mapReadings = [];
    private int _prevLevelUps, _prevDeaths;
    private long _prevBonusUnread;
    private DateTimeOffset _lastPartyRead = DateTimeOffset.MinValue;
    private string? _partyRead;
    private readonly PartyNameReader _partyNames = new();

    /// <summary>Who is playing, and their picture (docs/tasks/08-character-picture.md).</summary>
    public CharacterWatch Characters { get; }

    /// <summary>The character's job, read in the status bar above its name (rarely: see <see cref="JobWatch"/>).</summary>
    public JobWatch Jobs { get; }
    private DateTimeOffset _lastLevelCheck = DateTimeOffset.MinValue;

    public TrackerEngine(AppSettings settings, Func<TrackerSession> session, TimeProvider? time = null)
    {
        _settings = settings;
        _session = session;
        _time = time ?? TimeProvider.System;
        _locator = new GameWindowLocator(settings.GameWindow);
        _pickups = new PickupLogReader(_ocr, new PickupLogParser(settings.PickupPatterns));
        _minimap = new MinimapReader(_ocr);
        _inventory = new InventoryMesoReader(_ocr);
        Characters = new CharacterWatch(_ocr);
        Jobs = new JobWatch(_ocr);

        _checkEvery = TimeSpan.FromMilliseconds(Math.Clamp(settings.ChangeCheckIntervalMs, 100, 1000));
        var readAtLeast = TimeSpan.FromMilliseconds(Math.Clamp(settings.ReadIntervalMs, 500, 5000));
        _statusGate = new ChangeGate("status bar", _checkEvery, readAtLeast, threshold: 3, readAgainAfterChange: true);
        _pickupGate = new ChangeGate("pickup log", _checkEvery, readAtLeast, threshold: 30, gainsOnly: true,
            backoffInterval: TimeSpan.FromMilliseconds(750), // busy scenery: don't OCR every check for nothing
            yellowText: true); // party lines are yellow: a partner's kill must wake the reader too
        _minimapGate = new ChangeGate("minimap", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), threshold: 10,
            readAgainAfterChange: true);
        _inventoryGate = new ChangeGate("inventory mesos", _checkEvery, TimeSpan.FromSeconds(5), threshold: 3,
            readAgainAfterChange: true);
        _quickSlotGate = QuickSlotGate(_checkEvery);
    }

    public event Action<EngineStatus>? StatusChanged;

    /// <summary>Set while the user is arranging panels: reading pauses.</summary>
    public volatile bool Suspended;

    /// <summary>
    /// The people the player was in a party with: recognised in the party panel, for the levels party EXP depends on. Null:
    /// only how many there are is read.
    /// </summary>
    public volatile PartyRoster? Party;

    public string OcrLanguage => _ocr.Language;

    /// <summary>
    /// While set, the engine records what it reads and saves screenshots of the game window into this folder
    /// at useful moments (see <see cref="ScreenshotPolicy"/>). Local files only. Null = off.
    /// </summary>
    public volatile string? DiagnosticsDirectory;

    /// <summary>
    /// While set, every read of the pickup log is saved (crop and result) for replaying later, and every look at it
    /// in between (crop only). The engine
    /// clears it and raises <see cref="PickupRecordingStopped"/> when the recorder reaches its limit.
    /// </summary>
    public volatile PickupRecorder? PickupRecording;

    public event Action<PickupRecorder>? PickupRecordingStopped;

    /// <summary>The latest diagnostics, plus the pickup text, screenshots and read counts since the previous call.</summary>
    public EngineDiagnostics? TakeDiagnostics()
    {
        var regions = new[] { _statusGate, _pickupGate, _minimapGate, _inventoryGate, _quickSlotGate }.Select(g => g.TakeStats()).ToArray();
        lock (_diagLock)
        {
            if (_diag is null) return null;
            var d = _diag with
            {
                PickupText = _diagPickupText.ToArray(), PickupCounted = _diagPickupCounted.ToArray(), PickupNameFits = _diagNameFits.ToArray(),
                FramesSaved = _diagFramesSaved.ToArray(), Regions = regions, PickupFade = _session().PickupFade,
            };
            _diagPickupText.Clear();
            _diagPickupCounted.Clear();
            _diagNameFits.Clear();
            _diagFramesSaved.Clear();
            return d;
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_checkEvery);
        do
        {
            try
            {
                StatusChanged?.Invoke(await TickAsync());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                StatusChanged?.Invoke(new EngineStatus(EngineState.Searching, null, "Read error: " + ex.Message));
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task<EngineStatus> TickAsync()
    {
        _logRead = false;
        var status = await ReadAsync();
        if (status.State is EngineState.NoGame or EngineState.Paused) return status;
        var percent = status.State == EngineState.Reading && _lastReading is { HasExp: true } r ? r.ExpPercent : null;
        return status with
        {
            Display = _chooser.Decided ? _chooser.Display : null,
            Advice = _filterNotice.Update(_time.GetUtcNow(), _chooser.FilterSeen, percent, _logRead),
        };
    }

    private async Task<EngineStatus> ReadAsync()
    {
        var window = _locator.Locate();
        if (window is null) return new EngineStatus(EngineState.NoGame, null, "Game window not found");
        if (Suspended || window.IsMinimized || !window.IsForeground)
            return new EngineStatus(EngineState.Paused, window, "Game not in front");

        var client = window.ClientOnScreen;
        if (client.IsEmpty) return new EngineStatus(EngineState.Searching, window, "Capture failed");
        var now = _time.GetUtcNow();
        var session = _session();
        // In the 1920×1080 mode the game stretches a 1366×768 picture: shrink every copy back to that.
        // Where that stretch can be undone exactly, the copies are the game's own pixels and read like a 1366×768 window's.
        // With UI Size "Ideal" there is no stretch: the copies are a larger picture with the interface at its own size.
        var chosen = _chooser.Update(client, now, GameView.For(client).Grab);
        var view = _chooser.View(client);
        if (chosen || (client.Width, client.Height) != _windowSize)
        {
            _windowSize = (client.Width, client.Height);
            if (_frameSize.H != 0 && _frameSize.H != view.Height)
                session.MovePickupLog(_pickups.Resized(_frameSize.H, view.Height)); // the same lines, on other rows
            _frameSize = (view.Width, view.Height);
            _stretch = view.Blur;
            _pickups.Stretch = _stretch;
            _layout = null; // resized, or read another way: find everything again
        }
        var (w, h) = _frameSize;
        if (_chooser.Switching) // for two seconds or so: numbers read at the wrong size could be taken for potions used or EXP
            return new EngineStatus(EngineState.Searching, window, "Checking the game's UI size");

        // Finding needs the whole window; reading only needs the small areas found here.
        Frame? full = null;
        if (_layout is null || now - _lastFind > FindEvery ||
            (now - _lastStatusOk > FindAfterFailing && now - _lastFind > FindAfterFailing))
        {
            full = view.CaptureAll();
            if (full is null) return new EngineStatus(EngineState.Searching, window, "Capture failed");
            await FindAsync(full, now);
        }
        if (_layout is null)
            return new EngineStatus(EngineState.Searching, window, "Looking for the status bar");

        // Status bar.
        StatusBarReading? reading = null;
        var statusArea = _layout.Bounds;
        var statusCopy = Copy(view, full, statusArea);
        if (statusCopy is not null && _statusGate.ShouldRead(statusCopy, now))
        {
            var sw = Stopwatch.StartNew();
            reading = _status.Read(statusCopy, _layout.RelativeTo(statusArea));
            _statusGate.ReadDone(sw.Elapsed);
            if (reading.HasExp) _lastStatusOk = now;
            _lastReading = reading;
            session.FeedStatus(reading.Exp, reading.ExpPercent, reading.Hp, reading.HpMax, reading.Mp, reading.MpMax);
            if (reading.Level is { Level: { } level }) session.FeedLevel(level);
        }

        // The character: who it is, and its picture while one is wanted. Not on a loading screen (the status bar doesn't read).
        if (statusCopy is not null && _lastReading?.HasExp == true)
        {
            await Characters.LookAsync(statusCopy, _layout.RelativeTo(statusArea), view, statusArea.Y, area => Copy(view, full, area), now);
            await Jobs.LookAsync(statusCopy, _layout.RelativeTo(statusArea), Characters.Fingerprint, now);
        }

        // Pickup log.
        IReadOnlyList<string> pickupSeen = [];
        IReadOnlyList<PickupEvent> pickupsCounted = [];
        IReadOnlyList<string> pickupsCountedText = [];
        int pickupsUnread = 0;
        var pickupArea = _pickups.SearchArea(w, h, _layout, now);
        var pickupCopy = Copy(view, full, pickupArea);
        if (pickupCopy is not null && _pickupGate.ShouldRead(pickupCopy, now))
        {
            var sw = Stopwatch.StartNew();
            var pickupLines = await _pickups.ReadAreaAsync(pickupCopy, pickupArea, w, h, now);
            pickupSeen = _pickups.LastSeen;
            _logRead = pickupLines.Count > 0;
            if (DiagnosticsDirectory is not null)
                lock (_diagLock)
                {
                    // The row's place ("324: ") changes as the log scrolls: the same fit is listed once.
                    foreach (var n in _pickups.LastSentences.Where(n => n.Contains(": name \"", StringComparison.Ordinal)))
                        if (n[(n.IndexOf(": ", StringComparison.Ordinal) + 2)..] is var fit && !_diagNameFits.Contains(fit) && _diagNameFits.Count < 100)
                            _diagNameFits.Add(fit);
                }
            pickupsUnread = _pickups.LastUnread;
            pickupsCounted = session.FeedPickupLog(pickupLines);
            var itemNotes = session.TakeItemNotes();
            if (DiagnosticsDirectory is not null) pickupsCountedText = DescribeCounted(session, pickupsCounted, itemNotes);
            // Lines on screen (counted now or before) mean the log is there: keep reading it closely.
            _pickupGate.ReadDone(sw.Elapsed, foundSomething: pickupLines.Count > 0);

            if (PickupRecording is { } recorder &&
                !await recorder.AddAsync(now, pickupArea, w, h, pickupCopy, pickupLines, pickupsCounted, blurred: _stretch is not null))
                RecordingEnded(recorder);
        }
        // A look that wasn't read: recorded too, to measure how the log moves between reads.
        else if (pickupCopy is not null && PickupRecording is { } recorder &&
                 !await recorder.AddLookAsync(now, pickupArea, w, h, pickupCopy, blurred: _stretch is not null))
            RecordingEnded(recorder);

        // Minimap name.
        string? mapRead = null;
        if (_minimapTitle is not null)
        {
            var area = MinimapReader.NameArea(_minimapTitle, w, h);
            if (Copy(view, full, area) is { } copy && _minimapGate.ShouldRead(copy, now))
            {
                var sw = Stopwatch.StartNew();
                if (await _minimap.ReadAreaAsync(copy, area, _minimapTitle) is { } map)
                {
                    mapRead = map.Region == map.Map ? map.Map : $"{map.Region}: {map.Map}";
                    if (MapNames.Confirmed(_mapReadings, session.MapReadingKey(mapRead))) session.FeedMapName(mapRead);
                }
                _minimapGate.ReadDone(sw.Elapsed);
            }
        }

        // Party panel, under the minimap. No panel means no party, so it is only read while nothing is likely to cover
        // it: the status bar reads (no loading screen) and the inventory is closed.
        if (_minimapTitle is not null && _mesoLabel is null && _lastReading?.HasExp == true &&
            now - _lastPartyRead >= PartyPanelEvery)
        {
            _lastPartyRead = now;
            var area = PartyPanelReader.SearchArea(_minimapTitle, w, h);
            if (Copy(view, full, area) is { } copy)
            {
                var party = PartyPanelReader.Read(copy);
                IReadOnlyList<PartyMemberState>? others = null;
                var unread = "";
                if (party is not null && Party is { } roster)
                {
                    var names = _partyNames.Read(copy, area.X, area.Y, party, view);
                    others = roster.Resolve(names.Select(n => new PartyRow(n.Fingerprint, n.Lit, n.Name)).ToList()).Others;
                    // Never the names: only how many were read, and why the others weren't.
                    unread = $", {names.Count(n => n.Fingerprint is not null)} names" +
                             string.Concat(names.Select(n => n.Why).OfType<string>().Distinct().Select(why => "; " + why));
                }
                session.FeedPartyPanel(party?.Members, party?.Lit ?? 0, others);
                _partyRead = party is null ? "none" : party + unread;
                if (others is not null && now - _lastLevelCheck >= PartyLevelsEvery)
                {
                    _lastLevelCheck = now;
                    if (session.CheckPartyLevels() is { } check) Party?.Apply(check);
                }
            }
        }

        // Inventory mesos (only while the inventory is open).
        long? inventoryMesos = null;
        if (_mesoLabel is not null)
        {
            var area = InventoryMesoReader.NumberArea(_mesoLabel, w, h);
            if (Copy(view, full, area) is { } copy && _inventoryGate.ShouldRead(copy, now))
            {
                var sw = Stopwatch.StartNew();
                inventoryMesos = await _inventory.ReadAreaAsync(copy);
                if (inventoryMesos is { } mesos) session.FeedInventoryMesos(mesos);
                _inventoryGate.ReadDone(sw.Elapsed);
            }
        }

        // Quick slot counts.
        IReadOnlyList<QuickSlotReading> slotReads = [];
        if (_quickSlots is { } panel && Copy(view, full, panel.Bounds) is { } slotCopy &&
            _quickSlotGate.ShouldRead(slotCopy, now))
        {
            var sw = Stopwatch.StartNew();
            var icons = SlotIcons is { } source ? await source.GetAsync() : [];
            slotReads = QuickSlotReader.Read(slotCopy, panel, _stretch, r => NameSlot(r, icons), _countCache);
            FeedQuickSlots(slotReads, icons, session);
            _quickSlotGate.ReadDone(sw.Elapsed);
        }

        if (DiagnosticsDirectory is { } diagDir)
            await RecordDiagnosticsAsync(diagDir, view, full, now, session, reading, pickupSeen, pickupsCounted,
                pickupsCountedText, pickupsUnread, mapRead, inventoryMesos, slotReads);

        var readable = _lastReading?.HasExp == true;
        return new EngineStatus(EngineState.Reading, window, readable ? "Reading" : "Status bar unreadable");
    }

    /// <summary>
    /// When to read the quick slots: at every check that sees them change, and once more right after. On controller the
    /// potions are on a page that only shows while a shoulder button is held, often for less than a second, and a count
    /// only counts once read the same twice (<see cref="ConsumableTracker"/>). With at most one read a second (before
    /// 2026-12-30) the area changed so often that nearly every second was read already (4–5 reads every 5 seconds), so a
    /// page shown that briefly was read once at best: in a 46-minute session with 84 Meat and 113 Lemons used, not one
    /// count was confirmed. Reads that see the same slots again come from a cache, so reading more often costs little.
    /// </summary>
    internal static ChangeGate QuickSlotGate(TimeSpan checkEvery) =>
        new("quick slots", checkEvery, TimeSpan.FromSeconds(10), threshold: 3, readAgainAfterChange: true);

    /// <summary>
    /// Each slot with a count: its item, named from its icon once per picture (<see cref="QuickSlotIconMatcher"/>),
    /// and its count fed to the session once per item. A slot shows the inventory's total, so two slots holding one
    /// item show the same number: it is fed once.
    /// </summary>
    private void FeedQuickSlots(IReadOnlyList<QuickSlotReading> reads, IReadOnlyList<SlotIcon> icons, TrackerSession session)
    {
        var fed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _slotUnknown = false;
        foreach (var r in reads)
        {
            var key = r.Slot.Key;
            var icon = IconHash(r);
            if (_slotIcons.TryGetValue(key, out var before) && before != icon) _slotCounts.Forget(key);
            _slotIcons[key] = icon;
            if (r.Count is not { } count) continue;
            var match = NameSlot(r, icons);
            // By item once named: a controller slot shows another page's skill between sightings of its potion, and
            // its count shouldn't start over each time. Once per item, as the session does.
            if (!fed.Add(match?.Item ?? key)) continue;
            _slotCounts.Feed(match?.Item ?? key, count);
            if (match is null) continue;
            if (match.Item is null && _slotNames[key].Reported is false)
            {
                _slotUnknown = true; // a slot with a count whose item no potion or food icon fits: a frame, once
                _slotNames[key] = _slotNames[key] with { Reported = true };
            }
            if (match.Item is { } item) session.FeedPotionCount(item, count);
        }
    }

    /// <summary>The slot's item from its icon, matched once per picture (and again when more icons have arrived).</summary>
    private SlotIconMatch? NameSlot(QuickSlotReading r, IReadOnlyList<SlotIcon> icons)
    {
        if (icons.Count == 0) return null;
        var key = r.Slot.Key;
        var hash = IconHash(r);
        if (_slotNames.TryGetValue(key, out var name) && name.Hash == hash && name.IconsKnown == icons.Count) return name.Match;
        name = new SlotName(hash, icons.Count, QuickSlotIconMatcher.Match(r, icons, stretched: _stretch is not null));
        _slotNames[key] = name;
        return name.Match;
    }

    private static int IconHash(QuickSlotReading r)
    {
        var hash = new HashCode();
        var px = r.Icon.Bgra;
        for (var i = 0; i < r.IconMask.Length && i * 4 + 2 < px.Length; i++)
            if (r.IconMask[i]) hash.Add(px[i * 4] | px[i * 4 + 1] << 8 | px[i * 4 + 2] << 16);
        return hash.ToHashCode();
    }

    /// <summary>A copy of one area of the game window: cut from the full copy if there is one, else copied on its own.</summary>
    private void RecordingEnded(PickupRecorder recorder)
    {
        if (ReferenceEquals(PickupRecording, recorder)) PickupRecording = null;
        PickupRecordingStopped?.Invoke(recorder);
    }

    private static Frame? Copy(GameView view, Frame? full, PixelRect area)
    {
        if (area.IsEmpty) return null;
        return full is not null ? full.Crop(area) : view.Capture(area);
    }

    private async Task RecordDiagnosticsAsync(string directory, GameView view, Frame? full, DateTimeOffset now,
        TrackerSession session, StatusBarReading? reading, IReadOnlyList<string> pickupSeen,
        IReadOnlyList<PickupEvent> pickupsCounted, IReadOnlyList<string> pickupsCountedText, int pickupsUnread,
        string? mapRead, long? inventoryMesos, IReadOnlyList<QuickSlotReading> slotReads)
    {
        if (!ReferenceEquals(session, _shotSession))
        {
            // New session: its counters start again from zero.
            _shotSession = session;
            _prevLevelUps = session.Exp.LevelUps;
            _prevDeaths = session.Exp.Deaths;
            _prevBonusUnread = session.BonusUnreadCount;
        }
        var bonusUnread = session.BonusUnreadCount;
        var signals = new ScreenshotSignals(
            StatusReadable: _lastReading?.HasExp == true,
            PickupLineUnread: pickupsUnread > 0,
            PickupRecognized: pickupsCounted.Count > 0,
            InventoryOpen: _mesoLabel is not null,
            HpOrMpJumped: reading is not null &&
                          (Jumped(_prevHp, reading.Hp, reading.HpMax) || Jumped(_prevMp, reading.Mp, reading.MpMax)),
            MapChanged: mapRead is not null && mapRead != _prevMap,
            LevelUp: session.Exp.LevelUps > _prevLevelUps,
            Death: session.Exp.Deaths > _prevDeaths,
            QuickSlotUnknownDigit: slotReads.Any(r => r.HasUnknownDigit),
            LevelUnknownDigit: reading?.Level?.HasUnknownDigit == true,
            ExpBonusUnread: bonusUnread > _prevBonusUnread,
            QuickSlotUnknownIcon: _slotUnknown,
            ShopWindowOpened: _shopOpened);
        _shopOpened = false;
        _prevBonusUnread = bonusUnread;
        if (reading?.Hp is not null) _prevHp = reading.Hp;
        if (reading?.Mp is not null) _prevMp = reading.Mp;
        if (mapRead is not null) _prevMap = mapRead;
        _prevLevelUps = session.Exp.LevelUps;
        _prevDeaths = session.Exp.Deaths;

        await SaveRawFrameAsync(directory, view, now);
        string? saved = null;
        if (_screenshots.Decide(now, signals) is { } reason && (full ?? view.CaptureAll()) is { } shot)
        {
            try
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"frame-{now.ToLocalTime():yyyyMMdd-HHmmss}-{reason}.png");
                await shot.SavePngAsync(path);
                saved = Path.GetFileName(path);
                foreach (var old in Directory.GetFiles(directory, "frame-*.png").OrderByDescending(f => f).Skip(MaxFramesKept))
                    File.Delete(old);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        lock (_diagLock)
        {
            // Every line read, recognised or not: lines with '?' show which characters still need templates.
            foreach (var line in pickupSeen)
                if (!_diagPickupText.Contains(line) && _diagPickupText.Count < 200) _diagPickupText.Add(line);
            // What was counted, to compare with what was read (kills with their party bonus and regime).
            foreach (var e in pickupsCountedText)
                if (_diagPickupCounted.Count < 200) _diagPickupCounted.Add(e);
            if (saved is not null) _diagFramesSaved.Add(saved);
            // Per slot: the confirmed count, and the reading when it differs ("r0c3 150 (read 15?)").
            var slotsNow = (_quickSlots?.Slots ?? []).Select(slot =>
            {
                var item = _slotNames.TryGetValue(slot.Key, out var n) ? n.Match?.Item : null;
                var confirmed = _slotCounts.Counts.TryGetValue(item ?? slot.Key, out var c) ? c.ToString() : "-";
                var read = slotReads.FirstOrDefault(r => r.Slot == slot)?.CountText;
                var label = item is null ? slot.Key : $"{slot.Key} {item}";
                return read is not null && read != confirmed ? $"{label} {confirmed} (read '{read}')" : $"{label} {confirmed}";
            }).ToList();
            var r = _lastReading;
            _diag = new EngineDiagnostics(now, _frameSize.W, _frameSize.H, _layout, r?.RawExp, r?.RawHp, r?.RawMp,
                _minimapTitle is not null, mapRead ?? _diag?.MinimapRead, _mesoLabel is not null,
                inventoryMesos ?? _diag?.InventoryMesos, [], [],
                QuickSlots: slotsNow, QuickSlotsUsed: new Dictionary<string, long>(_slotCounts.Used),
                StretchedFrom: _windowSize != _frameSize ? $"{_windowSize.W}x{_windowSize.H}" : null,
                Stretch: _chooser.Describe(),
                Display: _chooser.Decided ? _chooser.Display.ToString() : "Deciding",
                RawLevel: r?.Level?.Raw ?? _diag?.RawLevel,
                PartyPanel: _partyRead,
                Character: $"{Characters.State}; job: {Jobs.State}",
                QuickSlotItems: _slotNames.OrderBy(n => n.Key).Select(n => n.Value.Match is { Item: { } item }
                    ? $"{n.Key} {item}"
                    : $"{n.Key} ? (closest {n.Value.Match.Closest} {n.Value.Match.Score:0.#})").ToList());
        }
    }

    /// <summary>
    /// Diagnostics frames are saved at the size the game draws. For a window larger than that, also one with the
    /// window's own pixels per size and display setting (one before it is decided) and app start: what checking the stretch, "Ideal" and
    /// the filter needs. Not one of the rotating frames; the newest few are kept.
    /// </summary>
    private async Task SaveRawFrameAsync(string directory, GameView view, DateTimeOffset now)
    {
        const int kept = 6;
        var size = (view.Client.Width, view.Client.Height, _chooser.Decided ? _chooser.Display : (UiDisplay?)null);
        if (_chooser.Display == UiDisplay.Native || _rawSaved.Contains(size) || ScreenCapture.Capture(view.Client) is not { } raw) return;
        _rawSaved.Add(size);
        try
        {
            Directory.CreateDirectory(directory);
            await raw.SavePngAsync(Path.Combine(directory, $"raw-{now.ToLocalTime():yyyyMMdd-HHmmss}-{raw.Width}x{raw.Height}.png"));
            foreach (var old in Directory.GetFiles(directory, "raw-*.png").OrderByDescending(f => f, StringComparer.Ordinal).Skip(kept))
                File.Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The messages counted, as diag.log writes them: "Mesos 14", "Item 1 Tree Branch", and kills as the kill tracker
    /// sees them ("Exp 40+4 shared", "Exp 15+2 shared partner", "Exp 19 solo"; a "?" after the bonus: from the bar, its
    /// line unread), and bonus lines as read ("ExpBonus 4").
    /// </summary>
    /// <param name="itemNotes">How each item counted was named, in order (<see cref="TrackerSession.TakeItemNotes"/>).</param>
    private static IReadOnlyList<string> DescribeCounted(TrackerSession session, IReadOnlyList<PickupEvent> counted, IReadOnlyList<string> itemNotes)
    {
        static bool IsKill(PickupEvent e) => e.Kind is PickupKind.Exp or PickupKind.ExpPartner;
        var kills = counted.Count(IsKill);
        var described = kills > 0 ? session.DescribeRecentKills(kills) : [];
        var (next, nextItem) = (0, 0);
        return counted.Select(e =>
            IsKill(e) && next < described.Count ? described[next++] :
            e.Kind == PickupKind.Item && nextItem < itemNotes.Count ? $"Item {e.Amount} {itemNotes[nextItem++]}" :
            PickupScore.Describe(e)).ToList();
    }

    /// <summary>A rise larger than natural regeneration: a potion (or a heal).</summary>
    /// <summary><see cref="MapNames.Confirmed"/> on the reading as it is (tests).</summary>
    internal static bool MapConfirmed(List<string> readings, string read) => MapNames.Confirmed(readings, MapNames.Key(read));

    private static bool Jumped(int? before, int? now, int? max) =>
        before is { } b && now is { } n && max is { } m && m > 0 && n - b >= Math.Max(30, m * 0.04);

    private async Task FindAsync(Frame frame, DateTimeOffset now)
    {
        _lastFind = now;
        var lines = await _ocr.ReadAsync(frame);
        var layout = await StatusBarReader.FindAsync(_ocr, frame, lines) ?? _layout;
        // Keep a layout that still reads over a new one that doesn't (e.g. "EXP" in other text was picked).
        if (layout != _layout && _layout is not null && layout is not null &&
            !_status.Read(frame, layout).HasExp && _status.Read(frame, _layout).HasExp)
            layout = _layout;
        var title = await MinimapReader.FindTitleAsync(_ocr, frame, lines);
        var label = await InventoryMesoReader.FindLabelAsync(_ocr, frame, lines);
        // The keyboard layout's quick slots, or the controller layout's button pad in their place.
        var quickSlots = QuickSlotReader.Find(frame, stretched: _stretch is not null) ?? ControllerPad.Find(frame);
        var shop = ShopWindowReader.IsOpen(lines);
        if (shop && !_shopOpen) _shopOpened = true;
        _shopOpen = shop;

        // Something moved: compare its area afresh instead of against the old position.
        if (layout != _layout) _statusGate.Reset();
        if (title?.Box != _minimapTitle?.Box) _minimapGate.Reset();
        if (label?.Box != _mesoLabel?.Box) _inventoryGate.Reset();
        if (quickSlots?.Bounds != _quickSlots?.Bounds) _quickSlotGate.Reset();
        _quickSlots = quickSlots;
        _layout = layout;
        _minimapTitle = title;
        _mesoLabel = label;
        _lastStatusOk = now; // give the (new) layout a few seconds before searching again
    }
}
