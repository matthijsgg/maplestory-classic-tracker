using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MapleTracker.Core.Hotkeys;

namespace MapleTracker.App;

/// <summary>
/// The Hotkeys tab: one row per action, with a box that records the next key combination pressed while it has
/// focus (key events in this window only), and Clear. Saved with the other settings.
/// <list type="bullet">
/// <item>A combination needs Ctrl, Alt, Shift or Win, except F1–F12: a bare letter would fire while typing in the
/// game's chat.</item>
/// <item>Two actions can't share a combination: Save waits until one is changed.</item>
/// <item>A combination Windows refuses (another program has it) shows "in use by another program"; the other
/// hotkeys still work.</item>
/// </list>
/// </summary>
internal sealed partial class SettingsWindow
{
    private readonly Dictionary<string, string?> _hotkeyEdits = new();
    private readonly List<(string Id, TextBox Box, TextBlock Note)> _hotkeyRows = new();

    private UIElement HotkeysPage()
    {
        var page = Page("Hotkeys", (string?)null, HotkeysCards());
        // Opening the tab focuses the first thing on it: the page, not the first box, which would start recording keys.
        page.Focusable = page.IsTabStop = true;
        page.FocusVisualStyle = null;
        return page;
    }

    private UIElement[] HotkeysCards()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var action in HotkeyActions.All)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = action.Label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 12, 4) };
            var box = new TextBox
            {
                IsReadOnly = true,
                IsReadOnlyCaretVisible = false,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 4, 8, 4),
                ToolTip = "Click, then press the keys. Backspace or Delete clears it; Esc leaves it as it was.",
            };
            var id = action.Id;
            var before = (string?)null;
            box.GotKeyboardFocus += (_, _) =>
            {
                before = _hotkeyEdits.GetValueOrDefault(id);
                _host.SuspendHotkeys(true);
                box.Text = "Press keys…";
            };
            box.LostKeyboardFocus += (_, _) =>
            {
                _host.SuspendHotkeys(false);
                ShowHotkeys();
            };
            box.PreviewKeyDown += (_, e) => RecordHotkey(id, box, e, ref before);
            var clear = new Button { Content = "Clear", Style = Theme.Style("QuietButton"), Margin = new Thickness(0, 4, 8, 4) };
            clear.Click += (_, _) =>
            {
                _hotkeyEdits[id] = null;
                ShowHotkeys();
            };
            var note = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
            foreach (var (element, column) in new (FrameworkElement, int)[] { (label, 0), (box, 1), (clear, 2), (note, 3) })
            {
                Grid.SetRow(element, row);
                Grid.SetColumn(element, column);
                grid.Children.Add(element);
            }
            _hotkeyRows.Add((id, box, note));
        }

        var card = Card(null, null, grid);
        var rules = Card("Rules", null, Bullets(
            "Use Ctrl, Alt, Shift or Win with a key. Only F1–F12 work on their own: a single letter would fire while you type in chat.",
            "Two actions can't have the same combination.",
            "If another program already uses a combination, Windows doesn't let MapleTracker have it: the row then says so, and the other hotkeys still work.",
            "MapleTracker only asks Windows to tell it when these combinations are pressed. It doesn't read other keys and never sends keys to the game."));
        return [card, Details("Rules for hotkeys", rules)];
    }

    private void RecordHotkey(string id, TextBox box, KeyEventArgs e, ref string? before)
    {
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };
        var modifiers = HotkeyModifiers.None;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= HotkeyModifiers.Ctrl;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= HotkeyModifiers.Alt;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= HotkeyModifiers.Shift;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) modifiers |= HotkeyModifiers.Win;

        // Tab moves on, as in any form.
        if (key == Key.Tab && modifiers is HotkeyModifiers.None or HotkeyModifiers.Shift) return;
        e.Handled = true;
        if (modifiers == HotkeyModifiers.None && key == Key.Escape)
        {
            _hotkeyEdits[id] = before;
            Keyboard.ClearFocus();
            return;
        }
        if (modifiers == HotkeyModifiers.None && key is Key.Back or Key.Delete)
        {
            _hotkeyEdits[id] = null;
            Keyboard.ClearFocus();
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            // Only modifiers so far: show them while waiting for the key.
            box.Text = modifiers == HotkeyModifiers.None ? "Press keys…" : new Hotkey(modifiers, 0).ToString().Replace("0x00", "…");
            return;
        }
        var hotkey = new Hotkey(modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
        switch (hotkey.Problem)
        {
            case HotkeyProblem.UnknownKey:
                box.Text = "That key can't be used";
                return;
            case HotkeyProblem.NeedsModifier:
                box.Text = "Add Ctrl, Alt, Shift or Win";
                return;
        }
        _hotkeyEdits[id] = hotkey.ToString();
        before = _hotkeyEdits[id];
        Keyboard.ClearFocus();
    }

    private void LoadHotkeys()
    {
        _hotkeyEdits.Clear();
        foreach (var action in HotkeyActions.All)
            _hotkeyEdits[action.Id] = _settings.Hotkeys?.GetValueOrDefault(action.Id);
        ShowHotkeys();
    }

    /// <summary>Fills the boxes and says what is wrong with a combination: shared, or in use by another program.</summary>
    private void ShowHotkeys()
    {
        var duplicates = HotkeyActions.Duplicates(_hotkeyEdits);
        var inUse = _host.HotkeysInUse();
        foreach (var (id, box, note) in _hotkeyRows)
        {
            var text = _hotkeyEdits.GetValueOrDefault(id);
            if (!box.IsKeyboardFocused) box.Text = text ?? "";
            var saved = _settings.Hotkeys?.GetValueOrDefault(id);
            if (duplicates.Contains(id))
            {
                var others = duplicates.Where(d => d != id && Hotkey.Parse(_hotkeyEdits[d]) == Hotkey.Parse(text)).Select(HotkeyActions.LabelOf);
                note.Text = "Also set for: " + string.Join(", ", others);
                note.Foreground = Palette.Bad;
            }
            else if (text is not null && text == saved && inUse.Contains(id))
            {
                note.Text = "In use by another program";
                note.Foreground = Palette.Bad;
            }
            else if (text != saved)
            {
                note.Text = "Not saved yet";
                note.Foreground = Palette.Warn;
            }
            else
            {
                note.Text = "";
            }
        }
    }

    /// <summary>Why the hotkeys can't be saved as they are, or null.</summary>
    private string? HotkeyClash() =>
        HotkeyActions.Duplicates(_hotkeyEdits).Count > 0 ? "Two actions have the same hotkey (Hotkeys tab): change one to save." : null;

    private string HotkeysFingerprint() =>
        string.Join(";", HotkeyActions.All.Select(a => $"{a.Id}={_hotkeyEdits.GetValueOrDefault(a.Id)}"));

    private static bool SameHotkeys(IReadOnlyDictionary<string, string?>? saved, IReadOnlyDictionary<string, string?> edits) =>
        HotkeyActions.All.All(a => (saved?.GetValueOrDefault(a.Id)) == edits.GetValueOrDefault(a.Id));
}
