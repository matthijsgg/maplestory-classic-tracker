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
    private long _checkedAt;

    /// <summary>Called several times a second, so a found window is reused and only re-checked now and then.</summary>
    public GameWindowState? Locate()
    {
        var nowMs = Environment.TickCount64;
        if (_cached is { } c && Native.IsWindow(c.Handle))
        {
            if (nowMs - _checkedAt < RecheckMs) return State(c);
            if (Describe(c.Handle) is { } again && Matches(again))
            {
                _cached = again;
                _checkedAt = nowMs;
                return State(again);
            }
        }

        _cached = null;
        var match = ListWindows().FirstOrDefault(Matches);
        if (match is null) return null;
        _cached = match;
        _checkedAt = nowMs;
        return State(match);
    }

    private bool Matches(WindowInfo w)
    {
        if (Browsers.Contains(w.ProcessName)) return false;
        if (settings.ProcessNames.Any(p => string.Equals(p, w.ProcessName, StringComparison.OrdinalIgnoreCase)))
            return true;
        return settings.TitlePrefixes.Any(t => t.Length > 0 && w.Title.StartsWith(t, StringComparison.OrdinalIgnoreCase));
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
