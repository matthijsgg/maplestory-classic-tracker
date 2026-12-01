using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MapleTracker.App.Overlay;

/// <summary>
/// Makes the overlay's own windows see-through, click-through and invisible to screen capture.
/// <para>
/// Windows refuses <c>WDA_EXCLUDEFROMCAPTURE</c> for per-pixel transparent windows (WPF's
/// <c>AllowsTransparency</c>; the call fails with error 8 on Windows 10), so those end up in every capture,
/// the tracker's own included, where they cover the game's pickup log and confuse the readers. These windows
/// are therefore normal WPF windows made layered with one opacity for the whole window and a colour key for
/// the rounded corners. WPF removes <c>WS_EX_LAYERED</c> from such windows, so a hook keeps it.
/// </para>
/// </summary>
internal static class OverlayWindows
{
    /// <summary>Window background outside the rounded panels: drawn fully transparent. Darker than any panel colour.</summary>
    public static readonly Color KeyColor = Color.FromRgb(0x01, 0x02, 0x03);

    private const int WM_STYLECHANGING = 0x007C;
    private const uint LWA_COLORKEY = 0x1, LWA_ALPHA = 0x2;

    private static readonly object Lock = new();
    private static readonly SortedDictionary<string, int> NotHidden = new(); // window title → Win32 error

    /// <summary>Overlay windows that could not be hidden from capture (for diag.log). Empty when all is well.</summary>
    public static IReadOnlyList<string> NotHiddenFromCapture
    {
        get
        {
            lock (Lock) return NotHidden.Select(e => $"{e.Key} (error {e.Value})").ToList();
        }
    }

    /// <summary>
    /// Call from <see cref="Window.SourceInitialized"/> of a window with <c>AllowsTransparency = false</c> and
    /// <see cref="KeyColor"/> as its background.
    /// </summary>
    public static void Prepare(Window window, IntPtr hwnd, double opacity, bool hideFromCapture)
    {
        HwndSource.FromHwnd(hwnd)?.AddHook(KeepLayered);
        var ex = (long)Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
        Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, (IntPtr)(ex | Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW));
        SetOpacity(hwnd, opacity);
        if (hideFromCapture) HideFromCapture(window, hwnd);
    }

    /// <summary>Leave the window out of screen captures; failures are remembered for diag.log.</summary>
    public static void HideFromCapture(Window window, IntPtr hwnd)
    {
        var hidden = Win32.SetWindowDisplayAffinity(hwnd, Win32.WDA_EXCLUDEFROMCAPTURE);
        var error = Marshal.GetLastWin32Error();
        lock (Lock)
        {
            if (hidden) NotHidden.Remove(window.Title);
            else NotHidden[window.Title] = error;
        }
    }

    /// <summary>Opacity of the whole window, 0–1. The key colour stays fully transparent.</summary>
    public static void SetOpacity(IntPtr hwnd, double opacity)
    {
        var key = (uint)(KeyColor.R | KeyColor.G << 8 | KeyColor.B << 16);
        Win32.SetLayeredWindowAttributes(hwnd, key, (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255), LWA_COLORKEY | LWA_ALPHA);
    }

    /// <summary>WPF strips WS_EX_LAYERED from windows without per-pixel transparency on every style change.</summary>
    private static IntPtr KeepLayered(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_STYLECHANGING || wParam.ToInt32() != Win32.GWL_EXSTYLE) return IntPtr.Zero;
        var style = Marshal.PtrToStructure<Win32.STYLESTRUCT>(lParam);
        style.StyleNew |= (int)Win32.WS_EX_LAYERED;
        Marshal.StructureToPtr(style, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }
}
