using System.Runtime.InteropServices;
using System.Text;
using MapleTracker.Core.Settings;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Capture;

public sealed record WindowInfo(IntPtr Handle, string Title, string ClassName, string ProcessName);

public sealed record GameWindowState(WindowInfo Window, PixelRect ClientOnScreen, bool IsForeground, bool IsMinimized);

/// <summary>Finds the game window among the top-level windows, by process name or window title.</summary>
public sealed class GameWindowLocator(GameWindowSettings settings)
{
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "brave.exe", "vivaldi.exe", "iexplore.exe",
    };

    /// <summary>How long a found window is trusted before its process name and title are checked again.</summary>
    private const long RecheckMs = 5000;

    private WindowInfo? _cached;
    private MatchKind _cachedKind;
    private long _checkedAt;

    /// <summary>How well a window matches the settings. Higher is better.</summary>
    internal enum MatchKind
    {
        None,

        /// <summary>
        /// The title is exactly one of the configured titles ("MapleStory"). Titles that only start like it
        /// don't count: an editor with a "maplestory-…" folder open would match those.
        /// </summary>
        Title,

        /// <summary>The window belongs to the game's process: the best evidence.</summary>
        Process,
    }

    /// <summary>Called several times a second, so a found window is reused and only re-checked now and then.</summary>
    public GameWindowState? Locate()
    {
        var nowMs = Environment.TickCount64;
        if (_cached is { } c && Native.IsWindow(c.Handle))
        {
            if (nowMs - _checkedAt < RecheckMs) return State(c);
            // A window of the game's process stays the game. A window found by its title is looked for again:
            // the game's own window may have opened since, and wins over it.
            if (_cachedKind == MatchKind.Process && Describe(c.Handle) is { } again &&
                Rank(again, settings) == MatchKind.Process)
            {
                _cached = again;
                _checkedAt = nowMs;
                return State(again);
            }
        }

        _cached = null;
        if (Pick(ListWindows(), settings) is not { } picked) return null;
        var (match, kind) = picked;
        _cached = match;
        _cachedKind = kind;
        _checkedAt = nowMs;
        return State(match);
    }

    /// <summary>
    /// The best-matching window: one of the game's process before one titled exactly like the game.
    /// Among equals, the first (topmost) one.
    /// </summary>
    internal static (WindowInfo Window, MatchKind Kind)? Pick(IEnumerable<WindowInfo> windows, GameWindowSettings settings)
    {
        (WindowInfo Window, MatchKind Kind)? best = null;
        foreach (var w in windows)
        {
            var kind = Rank(w, settings);
            if (kind == MatchKind.Process) return (w, kind);
            if (kind != MatchKind.None && (best is null || kind > best.Value.Kind)) best = (w, kind);
        }
        return best;
    }

    internal static MatchKind Rank(WindowInfo w, GameWindowSettings settings)
    {
        if (Browsers.Contains(w.ProcessName)) return MatchKind.None;
        if (settings.ProcessNames.Any(p => string.Equals(p, w.ProcessName, StringComparison.OrdinalIgnoreCase)))
            return MatchKind.Process;
        var title = w.Title.Trim();
        // The setting keeps its old name (TitlePrefixes) so existing settings files still load.
        return settings.TitlePrefixes.Any(t => t.Trim().Length > 0 && string.Equals(title, t.Trim(), StringComparison.OrdinalIgnoreCase))
            ? MatchKind.Title
            : MatchKind.None;
    }

    private static GameWindowState? State(WindowInfo w)
    {
        if (!Native.GetClientRect(w.Handle, out var rc)) return null;
        var origin = new Native.POINT();
        if (!Native.ClientToScreen(w.Handle, ref origin)) return null;
        var rect = new PixelRect(origin.X, origin.Y, rc.Right - rc.Left, rc.Bottom - rc.Top);
        return new GameWindowState(w, rect, Native.GetForegroundWindow() == w.Handle, Native.IsIconic(w.Handle));
    }

    /// <summary>Visible, titled top-level windows with their process names (for the "pick window" list).</summary>
    public static IReadOnlyList<WindowInfo> ListWindows()
    {
        var names = ProcessNames();
        var result = new List<WindowInfo>();
        Native.EnumWindows((hwnd, _) =>
        {
            if (Native.IsWindowVisible(hwnd) && Describe(hwnd, names) is { Title.Length: > 0 } info)
                result.Add(info);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static WindowInfo? Describe(IntPtr hwnd, IReadOnlyDictionary<uint, string>? names = null)
    {
        var title = new StringBuilder(256);
        Native.GetWindowTextW(hwnd, title, title.Capacity);
        var cls = new StringBuilder(256);
        Native.GetClassNameW(hwnd, cls, cls.Capacity);
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        names ??= ProcessNames();
        return new WindowInfo(hwnd, title.ToString(), cls.ToString(), names.GetValueOrDefault(pid, ""));
    }

    /// <summary>Process id to executable name, from a snapshot of the process list (no process handles).</summary>
    private static Dictionary<uint, string> ProcessNames()
    {
        var map = new Dictionary<uint, string>();
        var snap = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
        if (snap == Native.INVALID_HANDLE_VALUE) return map;
        try
        {
            var entry = new Native.PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<Native.PROCESSENTRY32W>() };
            if (!Native.Process32FirstW(snap, ref entry)) return map;
            do map[entry.th32ProcessID] = entry.szExeFile;
            while (Native.Process32NextW(snap, ref entry));
        }
        finally
        {
            Native.CloseHandle(snap);
        }
        return map;
    }
}
