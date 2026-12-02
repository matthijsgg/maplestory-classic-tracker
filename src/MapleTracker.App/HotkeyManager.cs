using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using MapleTracker.App.Overlay;
using MapleTracker.Core.Hotkeys;

namespace MapleTracker.App;

/// <summary>
/// Global hotkeys, one per bound action (Settings → Hotkeys). RegisterHotKey only tells Windows to notify us when
/// that combination is pressed (WM_HOTKEY); it does not read other keystrokes, uses no keyboard hook and sends
/// nothing to the game. A combination another program already has is refused by Windows: that action then
/// has no hotkey (<see cref="InUse"/>), and the others still work.
/// </summary>
internal sealed class HotkeyManager : IDisposable
{
    private const int FirstId = 0x4D54; // "MT"

    private readonly HwndSource _source;
    private readonly Func<string, Action?> _actionFor;
    private readonly Dictionary<int, string> _registered = new();
    private readonly HashSet<string> _inUse = new();
    private IReadOnlyDictionary<string, string?> _bindings = new Dictionary<string, string?>();
    private bool _suspended;

    /// <param name="actionFor">What an action id does when its hotkey is pressed (null: nothing).</param>
    public HotkeyManager(Func<string, Action?> actionFor)
    {
        _actionFor = actionFor;
        _source = new HwndSource(new HwndSourceParameters("MapleTrackerHotkey") { Width = 0, Height = 0, WindowStyle = 0 });
        _source.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (msg == Win32.WM_HOTKEY && _registered.TryGetValue(wParam.ToInt32(), out var id))
            {
                _actionFor(id)?.Invoke();
                handled = true;
            }
            return IntPtr.Zero;
        });
    }

    /// <summary>Actions whose hotkey Windows refused, because another program already uses it.</summary>
    public IReadOnlySet<string> InUse => _inUse;

    /// <summary>The hotkey that works for an action ("Ctrl+Shift+F10"), or null when it has none or Windows refused it.</summary>
    public string? TextFor(string id) =>
        HotkeyActions.Bound(_bindings, id) is { } h && !_inUse.Contains(id) ? h.ToString() : null;

    /// <summary>Registers the hotkeys as saved in the settings, replacing the ones before.</summary>
    public void Apply(IReadOnlyDictionary<string, string?> bindings)
    {
        _bindings = new Dictionary<string, string?>(bindings);
        if (!_suspended) RegisterAll();
    }

    /// <summary>
    /// While a hotkey box in the settings has focus, no hotkey is registered, so the box can record a combination
    /// that is already bound instead of triggering it.
    /// </summary>
    public bool Suspended
    {
        get => _suspended;
        set
        {
            if (_suspended == value) return;
            _suspended = value;
            if (value) UnregisterAll();
            else RegisterAll();
        }
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.Dispose();
    }

    private void RegisterAll()
    {
        UnregisterAll();
        _inUse.Clear();
        var id = FirstId;
        var duplicates = HotkeyActions.Duplicates(_bindings);
        foreach (var action in HotkeyActions.All)
        {
            if (HotkeyActions.Bound(_bindings, action.Id) is not { } hotkey || duplicates.Contains(action.Id)) continue;
            if (Win32.RegisterHotKey(_source.Handle, id, (uint)hotkey.Modifiers | Win32.MOD_NOREPEAT, hotkey.Key))
                _registered[id++] = action.Id;
            else
                _inUse.Add(action.Id);
        }
    }

    private void UnregisterAll()
    {
        foreach (var id in _registered.Keys.ToList()) Win32.UnregisterHotKey(_source.Handle, id);
        _registered.Clear();
    }
}
