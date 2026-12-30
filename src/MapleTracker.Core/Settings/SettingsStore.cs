using System.Text.Json;
using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Settings;

public sealed class AppSettings
{

    /// <summary>Game data from maplestory.io (monsters, maps, NPC prices, item names and icons).</summary>
    public GameData.GameDataSettings GameData { get; set; } = new();

    /// <summary>Free Market prices from Cozy Markets: the player's API key (encrypted), the world, on or off.</summary>
    public CozyMarkets.CozyMarketsSettings CozyMarkets { get; set; } = new();

    /// <summary>Sharing counts with other players: off until switched on (docs/shared-data/APP-CLIENT.md).</summary>
    public Sharing.Pool.PoolSettings Pool { get; set; } = new();

    /// <summary>Looking for new versions on GitHub, and a version the player chose to skip.</summary>
    public Updates.UpdateSettings Updates { get; set; } = new();
    public GameWindowSettings GameWindow { get; set; } = new();
    public OverlaySettings Overlay { get; set; } = new();
    public PickupPatterns PickupPatterns { get; set; } = new();
    public CharacterSettings Character { get; set; } = new();
    public AutoPauseSettings AutoPause { get; set; } = new();

    /// <summary>How profit is counted.</summary>
    public ProfitSettings Profit { get; set; } = new();

    /// <summary>
    /// Hotkey per action (<see cref="MapleTracker.Core.Hotkeys.HotkeyActions"/>): "Ctrl+Shift+F10", or null for none. Null as a whole
    /// in settings from before hotkeys could be changed; filled in when loaded.
    /// </summary>
    public Dictionary<string, string?>? Hotkeys { get; set; }

    /// <summary>The Maps tab's choices (map tier list).</summary>
    public MapListSettings Maps { get; set; } = new();

    /// <summary>The History tab's choices.</summary>
    public HistorySettings History { get; set; } = new();

    /// <summary>What a shared session picture shows.</summary>
    public SessionPictureSettings SessionPicture { get; set; } = new();

    /// <summary>The stream view: files for OBS in the data folder, off by default.</summary>
    public Streaming.StreamSettings Stream { get; set; } = new();

    /// <summary>
    /// How often the tracker copies the areas it reads and checks whether their text changed (cheap). Text is
    /// only read (OCR, the expensive part) when it changed. 100–1000 ms. See PLAN.md.
    /// </summary>
    public int ChangeCheckIntervalMs { get; set; } = 100;

    /// <summary>The longest time between two reads of the status bar and pickup log, even when nothing seems to change. 500–5000 ms.</summary>
    public int ReadIntervalMs { get; set; } = 1000;

    /// <summary>
    /// Writes diag.log and saves screenshots of the game window at useful moments, in the data folder on this
    /// PC. Off by default; switched on from the tray menu.
    /// </summary>
    public bool Diagnostics { get; set; }
}

/// <summary>Auto-pause: stop counting play time (and the timers) while nothing happens in the game.</summary>
public sealed class AutoPauseSettings
{
    public const int MinMinutes = 1, MaxMinutes = 30;

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Minutes without activity before the session counts as idle. Meant to match how long the game waits before an
    /// inactive party member stops getting party EXP; that number isn't confirmed yet, so 3 until it is.
    /// </summary>
    public int IdleMinutes { get; set; } = 3;

    /// <summary>Pause running timers while idle too.</summary>
    public bool PauseTimers { get; set; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public TimeSpan IdleAfter => TimeSpan.FromMinutes(Math.Clamp(IdleMinutes, MinMinutes, MaxMinutes));
}

/// <summary>How profit is counted. Read live, so a change shows at once.</summary>
public sealed class ProfitSettings
{
    /// <summary>
    /// Potions and food picked up don't count as income (they get drunk, not sold). They still show under Drops,
    /// and map lines keep their value apart (<see cref="Tracking.MapLine.ConsumablesNpcValue"/>), so saved sessions
    /// follow this setting too.
    /// </summary>
    public bool LeaveOutConsumables { get; set; }

    /// <summary>
    /// How each kind of item is valued in profit, the map list and goals: NPC, FM or Best (docs/MAPLESTORY-IO-PLAN.md,
    /// 10b). Only the choices that differ from <see cref="Pricing.ItemValuation.Default"/> need to be here.
    /// </summary>
    public Dictionary<Pricing.ValueCategory, Pricing.ValueChoice> ValueBy { get; set; } = new();

    /// <summary>Free Market prices from online sources older than this many days count as unknown.</summary>
    public int FmMaxAgeDays { get; set; } = 14;

    public Pricing.ValueChoice Choice(Pricing.ValueCategory category) =>
        ValueBy.TryGetValue(category, out var choice) ? choice : Pricing.ItemValuation.Default(category);
}

/// <summary>The character's level, typed once and counted up on level-ups (see <see cref="Tracking.CharacterLevel"/>).</summary>
public sealed class CharacterSettings
{
    /// <summary>Null until the player sets it.</summary>
    public int? Level { get; set; }

    /// <summary>The EXP needed for <see cref="Level"/>, once learned from the status bar.</summary>
    public long? Requirement { get; set; }

    /// <summary>The EXP needed for the level before, kept at a level-up to check the next one against.</summary>
    public long? PreviousRequirement { get; set; }

    /// <summary>
    /// Give each map a line per level played there (default), so maps can be compared at one level. Off: one line
    /// per map per session, at the level you had when you got there.
    /// </summary>
    public bool SplitMapsByLevel { get; set; } = true;

    /// <summary>The level may be wrong (a level-up while the tracker was off): ask the player to check it.</summary>
    public bool NeedsCheck { get; set; }

    /// <summary>
    /// What the level boxes read as when the player said the level is <see cref="Level"/> all the same: that reading is wrong
    /// at this level, and is ignored.
    /// </summary>
    public int? ScreenMisread { get; set; }

    /// <summary>The level was last read from the status bar's level boxes, rather than typed.</summary>
    public bool ReadFromScreen { get; set; }
}

/// <summary>
/// How the game window is recognised. The Steam and Nexon Launcher builds may use different executables,
/// so both lists can be edited. Browsers are never matched, so a MapleStory web page is never read.
/// </summary>
public sealed class GameWindowSettings
{
    public List<string> ProcessNames { get; set; } = ["MapleStory.exe"];
    public List<string> TitlePrefixes { get; set; } = ["MapleStory"];
}

public sealed class PanelLayout
{
    public bool Visible { get; set; } = true;

    /// <summary>
    /// Offset from the game window's client area, top-left, in screen pixels. For a panel hanging under another
    /// (<see cref="Below"/>), <see cref="OffsetX"/> is from that panel's left edge and <see cref="OffsetY"/> is unused.
    /// </summary>
    public double OffsetX { get; set; }

    public double OffsetY { get; set; }

    /// <summary>
    /// The panel this one was snapped under, or null. It then stays just below that panel however tall it gets,
    /// and moves with it. See <see cref="Layout.PanelArranger"/>.
    /// </summary>
    public string? Below { get; set; }
}

public sealed class OverlaySettings
{
    public Dictionary<string, PanelLayout> Panels { get; set; } = new();
    public double Opacity { get; set; } = 0.85;
    public double FontSize { get; set; } = 12;

    /// <summary>Only in settings from before hotkeys could be changed: false switched both fixed hotkeys off.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? HotkeyEnabled { get; set; }

    /// <summary>
    /// One card over the game (the HUD: EXP/h, profit and drops) instead of a panel per section. The other sections are
    /// in the stats window. In HUD mode <see cref="Compact"/> folds the card to one line.
    /// </summary>
    public bool Hud { get; set; } = true;

    /// <summary>How many items the HUD shows, the most valuable first; the rest as "+ N more items".</summary>
    public int HudDrops { get; set; } = DefaultHudDrops;

    /// <summary>Two full rows of the icon grid.</summary>
    public const int DefaultHudDrops = 12, MinHudDrops = 3, MaxHudDrops = 24;

    /// <summary>The HUD's drops as a grid of icons with their counts (default), or as a list with names.</summary>
    public bool HudDropIcons { get; set; } = true;

    /// <summary>The party line (your part of the damage, what the party gave), in the HUD and the Kills panel. Only shows with a party.</summary>
    public bool PartyLine { get; set; } = true;

    /// <summary>Compact panels: each panel one short line with its main number, no title. With the HUD: folded to one line.</summary>
    public bool Compact { get; set; }

    /// <summary>In compact mode, all lines joined in one panel instead of one panel each.</summary>
    public bool CompactStrip { get; set; }

    /// <summary>
    /// Where the panels go in compact mode (and the strip, as "strip"), kept apart from <see cref="Panels"/> since
    /// the sizes differ. Null until compact mode is first shown; it then starts from the full positions.
    /// </summary>
    public Dictionary<string, PanelLayout>? CompactPanels { get; set; }

    /// <summary>Small trend lines next to EXP/h and mesos/h (full panels, stats window, Overview tab).</summary>
    public bool ShowTrends { get; set; } = true;

    /// <summary>Over which stretch of play the panels' rates (EXP/h, mesos/h, profit/h) are taken.</summary>
    public Tracking.RateWindow RateWindow { get; set; } = Tracking.RateWindow.Recent;

    /// <summary>The rate that time to next level is based on.</summary>
    public LevelEtaBasis LevelEta { get; set; } = LevelEtaBasis.Recent;

    /// <summary>
    /// Keep panels out of screenshots, recordings and the tracker's own capture (default). Turning this off
    /// lets OBS show the overlay, but panels placed over game UI can then block what the tracker reads.
    /// </summary>
    public bool HideFromCapture { get; set; } = true;

    /// <summary>Where the stats are shown: panels over the game, a separate window (e.g. on a second screen), or both.</summary>
    public StatsDisplay Display { get; set; } = StatsDisplay.Panels;

    public StatsWindowLayout StatsWindow { get; set; } = new();

    /// <summary>Names of the pausable timers: none by default, up to <see cref="Tracking.StatTimers.Max"/>.</summary>
    public List<string> TimerNames { get; set; } = [];

    /// <summary>Brings settings saved by an older version up to date, and keeps hand-edited values in range.</summary>
    internal void Upgrade()
    {
        // Older versions always had these two timers; they are now only there when added.
        if (TimerNames is ["Timer 1", "Timer 2"]) TimerNames = [];
        if (TimerNames.Count > Tracking.StatTimers.Max) TimerNames = TimerNames.Take(Tracking.StatTimers.Max).ToList();
        Opacity = Math.Clamp(Opacity, 0.2, 1);
        FontSize = Math.Clamp(FontSize, 10, 18);
        HudDrops = Math.Clamp(HudDrops, MinHudDrops, MaxHudDrops);
    }
}

/// <summary>The EXP rate time to next level uses.</summary>
public enum LevelEtaBasis
{
    /// <summary>The last 5 minutes played: reacts fast.</summary>
    Recent,

    /// <summary>The whole session: steadier.</summary>
    Session,

    /// <summary>A timer's rate (the spot you are timing).</summary>
    Timer1,
    Timer2,
    Timer3,
    Timer4,
    Timer5,
}

/// <summary>The Maps tab: which data the tier list uses.</summary>
public sealed class MapListSettings
{
    /// <summary>Rank by mesos/h (profit: mesos + items − potions) instead of EXP/h.</summary>
    public bool ShowMesos { get; set; }

    /// <summary>Only data recorded at these levels (null: from 5 below your level / up to your level).</summary>
    public int? LevelFrom { get; set; }
    public int? LevelTo { get; set; }

    /// <summary>Use data from every level, also without a level.</summary>
    public bool AllLevels { get; set; }

    /// <summary>Days back (7, 30), or 0 for all.</summary>
    public int Days { get; set; } = 30;
}

/// <summary>The History tab's choices.</summary>
public sealed class HistorySettings
{
    public bool BySession { get; set; }
    public Tracking.HistoryMetric Metric { get; set; } = Tracking.HistoryMetric.ExpGained;

    /// <summary>Days back (7, 30, 90), or 0 for all.</summary>
    public int Days { get; set; } = 30;
}

/// <summary>The check boxes of the "Share picture" window. Kept for the next picture.</summary>
public sealed class SessionPictureSettings
{
    public bool Map { get; set; } = true;
    public bool Mesos { get; set; } = true;
    public bool Profit { get; set; } = true;
    public bool Drops { get; set; } = true;
    public bool Party { get; set; } = true;

    /// <summary>The day it was played, never the time. Off by default.</summary>
    public bool Date { get; set; }

    /// <summary>The character's picture, when there is one.</summary>
    public bool Character { get; set; } = true;

    /// <summary>The character's name. Off by default: a name is the one thing on it that says who you are.</summary>
    public bool CharacterName { get; set; }
}

public enum StatsDisplay
{
    Panels,
    Window,
    Both,
}

/// <summary>Position and size of the stats window, in screen units. Null = not placed yet.</summary>
public sealed class StatsWindowLayout
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 320;
    public double Height { get; set; } = 620;
    public bool Topmost { get; set; }
}

/// <summary>Reads and writes settings.json on this PC (default: %APPDATA%\maplestory-classic-tracker).</summary>
public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static SettingsStore Default() => new(Path.Combine(AppInfo.SettingsDirectory, "settings.json"));

    public string FilePath => path;

    private const int OldChangeCheckIntervalMs = 250;

    public AppSettings Load()
    {
        if (!File.Exists(path)) return Upgraded(new AppSettings());
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new AppSettings();
            settings.PickupPatterns.Upgrade();
            settings.Overlay.Upgrade();
            // 250 ms was the default before 100 ms: settings saved then kept it, and checked the pickup log too
            // seldom to keep up with several kills at once (diag log of 2026-12-05). There is no setting for it.
            if (settings.ChangeCheckIntervalMs == OldChangeCheckIntervalMs) settings.ChangeCheckIntervalMs = new AppSettings().ChangeCheckIntervalMs;
            settings.AutoPause.IdleMinutes = Math.Clamp(settings.AutoPause.IdleMinutes, AutoPauseSettings.MinMinutes, AutoPauseSettings.MaxMinutes);
            return Upgraded(settings);
        }
        catch (JsonException)
        {
            // A broken file falls back to defaults, which means everything off.
            return Upgraded(new AppSettings());
        }
    }

    private static AppSettings Upgraded(AppSettings settings)
    {
        MapleTracker.Core.Hotkeys.HotkeyActions.Upgrade(settings);
        return settings;
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
        File.Move(temp, path, overwrite: true);
    }
}
