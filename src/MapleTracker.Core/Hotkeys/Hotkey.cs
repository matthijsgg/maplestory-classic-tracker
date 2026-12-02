using System.Globalization;

namespace MapleTracker.Core.Hotkeys;

/// <summary>Modifier keys of a hotkey. The values are Windows' MOD_* flags, so they go to RegisterHotKey as they are.</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 0x1,
    Ctrl = 0x2,
    Shift = 0x4,
    Win = 0x8,
}

/// <summary>Why a key combination can't be used as a hotkey.</summary>
public enum HotkeyProblem
{
    None,

    /// <summary>A key MapleTracker has no name for (a modifier on its own, a mouse button, …).</summary>
    UnknownKey,

    /// <summary>No Ctrl, Alt, Shift or Win: it would fire while typing in the game's chat. F1–F12 may go without.</summary>
    NeedsModifier,
}

/// <summary>
/// A key combination such as Ctrl+Shift+F10: modifiers plus one key, as a Windows virtual-key code. Written as text
/// in settings.json ("Ctrl+Shift+F10"), modifiers always in the order Ctrl, Alt, Shift, Win.
/// </summary>
public readonly record struct Hotkey(HotkeyModifiers Modifiers, uint Key)
{
    private const uint VkF1 = 0x70, VkF12 = 0x7B, VkF24 = 0x87;

    private static readonly (HotkeyModifiers Flag, string Name)[] ModifierNames =
    [
        (HotkeyModifiers.Ctrl, "Ctrl"),
        (HotkeyModifiers.Alt, "Alt"),
        (HotkeyModifiers.Shift, "Shift"),
        (HotkeyModifiers.Win, "Win"),
    ];

    /// <summary>Keys with a name of their own; letters, digits, F-keys and the number pad are added below.</summary>
    private static readonly Dictionary<uint, string> Named = new()
    {
        [0x08] = "Backspace", [0x09] = "Tab", [0x0D] = "Enter", [0x13] = "Pause", [0x14] = "CapsLock",
        [0x1B] = "Esc", [0x20] = "Space", [0x21] = "PageUp", [0x22] = "PageDown", [0x23] = "End", [0x24] = "Home",
        [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down", [0x2C] = "PrintScreen", [0x2D] = "Insert",
        [0x2E] = "Delete", [0x6A] = "NumMultiply", [0x6B] = "NumPlus", [0x6D] = "NumMinus", [0x6E] = "NumDecimal",
        [0x6F] = "NumDivide", [0x91] = "ScrollLock", [0xBA] = ";", [0xBB] = "=", [0xBC] = ",", [0xBD] = "-",
        [0xBE] = ".", [0xBF] = "/", [0xC0] = "`", [0xDB] = "[", [0xDC] = "\\", [0xDD] = "]", [0xDE] = "'",
    };

    private static readonly Dictionary<string, uint> ByName = BuildNames();

    /// <summary>The name of a key ("F10", "A", "Num5"), or null for a key that can't be a hotkey.</summary>
    public static string? KeyName(uint vk) => vk switch
    {
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => "Num" + (vk - 0x60),
        >= VkF1 and <= VkF24 => "F" + (vk - VkF1 + 1),
        _ => Named.GetValueOrDefault(vk),
    };

    public bool IsFunctionKey => Key is >= VkF1 and <= VkF12;

    /// <summary>Whether this can be registered as a hotkey (see <see cref="HotkeyProblem"/>).</summary>
    public HotkeyProblem Problem =>
        KeyName(Key) is null ? HotkeyProblem.UnknownKey
        : Modifiers == HotkeyModifiers.None && !IsFunctionKey ? HotkeyProblem.NeedsModifier
        : HotkeyProblem.None;

    public override string ToString()
    {
        var modifiers = Modifiers;
        var parts = ModifierNames.Where(m => modifiers.HasFlag(m.Flag)).Select(m => m.Name).ToList();
        parts.Add(KeyName(Key) ?? "0x" + Key.ToString("X2", CultureInfo.InvariantCulture));
        return string.Join("+", parts);
    }

    /// <summary>
    /// Reads "Ctrl+Shift+F10" (any case, modifiers in any order, "Control" for Ctrl). False for empty text, an
    /// unknown key, a repeated modifier or more than one key. It does not check <see cref="Problem"/>.
    /// </summary>
    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        // "Ctrl++" is Ctrl and the plus key: an empty last part after a '+' is the key itself.
        if (text.TrimEnd().EndsWith("++", StringComparison.Ordinal)) parts = [.. parts[..^2], "+"];
        var modifiers = HotkeyModifiers.None;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var flag = parts[i].ToLowerInvariant() switch
            {
                "ctrl" or "control" => HotkeyModifiers.Ctrl,
                "alt" => HotkeyModifiers.Alt,
                "shift" => HotkeyModifiers.Shift,
                "win" or "windows" => HotkeyModifiers.Win,
                _ => HotkeyModifiers.None,
            };
            if (flag == HotkeyModifiers.None || modifiers.HasFlag(flag)) return false;
            modifiers |= flag;
        }
        if (!ByName.TryGetValue(parts[^1], out var key)) return false;
        hotkey = new Hotkey(modifiers, key);
        return true;
    }

    /// <summary>Parses, or null when the text is empty or not a hotkey.</summary>
    public static Hotkey? Parse(string? text) => TryParse(text, out var h) ? h : null;

    private static Dictionary<string, uint> BuildNames()
    {
        var names = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        for (uint vk = 0; vk <= 0xFE; vk++)
            if (KeyName(vk) is { } name)
                names[name] = vk;
        names["Escape"] = 0x1B;
        names["Return"] = 0x0D;
        names["Del"] = 0x2E;
        names["Ins"] = 0x2D;
        names["PgUp"] = 0x21;
        names["PgDn"] = 0x22;
        names["+"] = 0xBB; // the =/+ key
        return names;
    }
}
