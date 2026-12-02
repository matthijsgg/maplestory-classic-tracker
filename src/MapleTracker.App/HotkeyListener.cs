using System;
using System.Collections.Generic;
using System.Windows.Interop;
using MapleTracker.App.Overlay;

namespace MapleTracker.App;

/// <summary>
/// Global hotkeys: Ctrl+Shift+F10 toggles edit mode, Ctrl+Shift+F9 resets the session. RegisterHotKey only tells
/// Windows to notify us when the keys are pressed; it does not read other keystrokes and sends nothing to the game.
/// </summary>
internal sealed class HotkeyListener : IDisposable
{
    public const uint VK_F9 = 0x78, VK_F10 = 0x79;

    private const int FirstId = 0x4D54; // "MT"
    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _actions = new();

    public HotkeyListener()
    {
        _source = new HwndSource(new HwndSourceParameters("MapleTrackerHotkey") { Width = 0, Height = 0, WindowStyle = 0 });
        _source.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (msg == Win32.WM_HOTKEY && _actions.TryGetValue(wParam.ToInt32(), out var action))
            {
                action();
                handled = true;
            }
            return IntPtr.Zero;
        });
    }

    /// <summary>Registers Ctrl+Shift+<paramref name="vk"/>. False if another program already uses it.</summary>
    public bool Register(uint vk, Action onPressed)
    {
        var id = FirstId + _actions.Count;
        if (!Win32.RegisterHotKey(_source.Handle, id, Win32.MOD_CONTROL | Win32.MOD_SHIFT | Win32.MOD_NOREPEAT, vk))
            return false;
        _actions[id] = onPressed;
        return true;
    }

    public void Dispose()
    {
        foreach (var id in _actions.Keys) Win32.UnregisterHotKey(_source.Handle, id);
        _source.Dispose();
    }
}
