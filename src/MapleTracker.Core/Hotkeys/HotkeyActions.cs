using MapleTracker.Core.Settings;

namespace MapleTracker.Core.Hotkeys;

/// <summary>Something a hotkey can do. <see cref="Id"/> is the key in settings.json.</summary>
public sealed record HotkeyAction(string Id, string Label, string? Default = null);

/// <summary>
/// Every action that can get a hotkey, in the order the Hotkeys tab lists them. Only arranging the panels and
/// resetting the session have a key by default; the rest start unbound, so they never take a key the game or
/// another program already uses.
/// </summary>
public static class HotkeyActions
{
    public const string Arrange = "arrange";
    public const string ResetSession = "resetSession";
    public const string TogglePanels = "togglePanels";
    public const string Compact = "compact";
    public const string AutoPause = "autoPause";
    public const string StatsWindow = "statsWindow";
    public const string RateWindow = "rateWindow";
    public const string RecordPickupLog = "recordPickupLog";

    public static string ToggleTimer(int index) => $"timer{index + 1}";
    public static string ResetTimer(int index) => $"resetTimer{index + 1}";

    public static readonly IReadOnlyList<HotkeyAction> All =
    [
        new(Arrange, "Arrange panels", "Ctrl+Shift+F10"),
        new(ResetSession, "Reset session", "Ctrl+Shift+F9"),
        new(TogglePanels, "Show/hide panels"),
        new(Compact, "Fold the HUD / compact panels"),
        new(AutoPause, "Auto-pause on/off"),
        new(StatsWindow, "Show/hide stats window"),
        new(RateWindow, "Rates over 5 min / 1 h / session"),
        new(RecordPickupLog, "Record pickup log (3 minutes) on/off"),
        .. Enumerable.Range(0, Tracking.StatTimers.Max).SelectMany(i => new HotkeyAction[]
        {
            new(ToggleTimer(i), $"Start/pause timer {i + 1}"),
            new(ResetTimer(i), $"Reset timer {i + 1}"),
        }),
    ];

    /// <summary>The timer a timer action is for (0-based), or null for other actions.</summary>
    public static (int Index, bool Reset)? Timer(string id)
    {
        var reset = id.StartsWith("resetTimer", StringComparison.Ordinal);
        var digits = reset ? id["resetTimer".Length..] : id.StartsWith("timer", StringComparison.Ordinal) ? id["timer".Length..] : null;
        return int.TryParse(digits, out var n) && n >= 1 && n <= Tracking.StatTimers.Max ? (n - 1, reset) : null;
    }

    public static string LabelOf(string id) => All.FirstOrDefault(a => a.Id == id)?.Label ?? id;

    /// <summary>
    /// Settings from before rebindable hotkeys: the two fixed ones, unless they were switched off
    /// (<see cref="OverlaySettings.HotkeyEnabled"/>), in which case they start unbound.
    /// </summary>
    public static Dictionary<string, string?> Defaults(bool fixedHotkeysOn = true) =>
        All.ToDictionary(a => a.Id, a => fixedHotkeysOn ? a.Default : null);

    /// <summary>Fills in <see cref="AppSettings.Hotkeys"/> for settings saved before it existed, or without it.</summary>
    public static void Upgrade(AppSettings settings)
    {
        if (settings.Hotkeys is null)
            settings.Hotkeys = Defaults(settings.Overlay.HotkeyEnabled ?? true);
        settings.Overlay.HotkeyEnabled = null; // replaced by Hotkeys
        // Text that isn't a usable hotkey (edited by hand) is dropped rather than registered.
        foreach (var (id, text) in settings.Hotkeys.ToList())
            if (text is not null && Hotkey.Parse(text) is not { Problem: HotkeyProblem.None })
                settings.Hotkeys[id] = null;
    }

    /// <summary>The usable hotkey bound to an action, or null.</summary>
    public static Hotkey? Bound(IReadOnlyDictionary<string, string?>? bindings, string id) =>
        bindings is not null && bindings.TryGetValue(id, out var text) && Hotkey.Parse(text) is { Problem: HotkeyProblem.None } h ? h : null;

    /// <summary>Actions whose hotkey another action also has. Two actions can't share a combination.</summary>
    public static IReadOnlySet<string> Duplicates(IReadOnlyDictionary<string, string?> bindings)
    {
        var dupes = new HashSet<string>();
        foreach (var group in bindings
                     .Select(b => (b.Key, Hotkey: Hotkey.Parse(b.Value)))
                     .Where(b => b.Hotkey is not null)
                     .GroupBy(b => b.Hotkey!.Value)
                     .Where(g => g.Count() > 1))
            foreach (var (id, _) in group) dupes.Add(id);
        return dupes;
    }
}
