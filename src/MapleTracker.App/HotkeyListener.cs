using System;
using System.Windows.Interop;
using MapleTracker.App.Overlay;

namespace MapleTracker.App;

/// <summary>
/// Ctrl+Shift+F10 toggles edit mode. RegisterHotKey only tells Windows to notify us when the keys are
/// pressed; it does not read other keystrokes and sends nothing to the game.
/// </summary>
internal sealed class HotkeyListener : IDisposable
{
    private const int Id = 0x4D54; // "MT"
    private const uint VK_F10 = 0x79;
    private readonly HwndSource _source;
    private readonly bool _registered;

    public HotkeyListener(Action onPressed)
    {
        _source = new HwndSource(new HwndSourceParameters("MapleTrackerHotkey") { Width = 0, Height = 0, WindowStyle = 0 });
        _source.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == Id)
            {
                onPressed();
                handled = true;
            }
            return IntPtr.Zero;
        });
        _registered = Win32.RegisterHotKey(_source.Handle, Id, Win32.MOD_CONTROL | Win32.MOD_SHIFT | Win32.MOD_NOREPEAT, VK_F10);
    }

    public bool IsRegistered => _registered;

    public void Dispose()
    {
        if (_registered) Win32.UnregisterHotKey(_source.Handle, Id);
        _source.Dispose();
    }
}
