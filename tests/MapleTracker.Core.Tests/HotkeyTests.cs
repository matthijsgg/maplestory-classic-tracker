using MapleTracker.Core.Hotkeys;
using MapleTracker.Core.Settings;

namespace MapleTracker.Core.Tests;

public class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Shift+F10")]
    [InlineData("Alt+A")]
    [InlineData("Ctrl+Alt+Shift+Win+Num5")]
    [InlineData("F9")]
    [InlineData("Ctrl+PageUp")]
    [InlineData("Shift+=")]
    [InlineData("Ctrl+7")]
    public void Format_and_parse_round_trip(string text)
    {
        var hotkey = Hotkey.Parse(text);
        Assert.NotNull(hotkey);
        Assert.Equal(text, hotkey.Value.ToString());
        Assert.Equal(hotkey, Hotkey.Parse(hotkey.Value.ToString()));
    }

    [Fact]
    public void Parsing_is_forgiving_about_case_order_and_aliases()
    {
        Assert.Equal(Hotkey.Parse("Ctrl+Shift+F10"), Hotkey.Parse("shift + control + f10"));
        Assert.Equal("Ctrl+Esc", Hotkey.Parse("ctrl+escape")!.Value.ToString());
        Assert.Equal(new Hotkey(HotkeyModifiers.Ctrl | HotkeyModifiers.Shift, 0x79), Hotkey.Parse("Ctrl+Shift+F10"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Ctrl+A")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Hyper+A")]
    [InlineData("Ctrl+Banana")]
    [InlineData("Ctrl+Shift")]
    public void Invalid_strings_do_not_parse(string? text)
    {
        Assert.False(Hotkey.TryParse(text, out _));
        Assert.Null(Hotkey.Parse(text));
    }

    [Fact]
    public void A_key_without_modifier_is_only_allowed_for_F1_to_F12()
    {
        Assert.Equal(HotkeyProblem.NeedsModifier, Hotkey.Parse("A")!.Value.Problem); // would fire while typing in chat
        Assert.Equal(HotkeyProblem.NeedsModifier, Hotkey.Parse("Space")!.Value.Problem);
        Assert.Equal(HotkeyProblem.None, Hotkey.Parse("F1")!.Value.Problem);
        Assert.Equal(HotkeyProblem.None, Hotkey.Parse("F12")!.Value.Problem);
        Assert.Equal(HotkeyProblem.NeedsModifier, Hotkey.Parse("F13")!.Value.Problem);
        Assert.Equal(HotkeyProblem.None, Hotkey.Parse("Alt+A")!.Value.Problem);
        Assert.Equal(HotkeyProblem.UnknownKey, new Hotkey(HotkeyModifiers.Ctrl, 0x10).Problem); // Shift on its own
    }

    [Fact]
    public void Duplicates_are_found()
    {
        var bindings = new Dictionary<string, string?>
        {
            [HotkeyActions.Arrange] = "Ctrl+Shift+F10",
            [HotkeyActions.Compact] = "shift+ctrl+f10", // the same combination, written differently
            [HotkeyActions.ResetSession] = "Ctrl+Shift+F9",
            [HotkeyActions.AutoPause] = null,
            [HotkeyActions.StatsWindow] = null,
        };
        Assert.Equal(new HashSet<string> { HotkeyActions.Arrange, HotkeyActions.Compact }, HotkeyActions.Duplicates(bindings));
        bindings[HotkeyActions.Compact] = "Ctrl+Alt+C";
        Assert.Empty(HotkeyActions.Duplicates(bindings));
    }

    [Fact]
    public void New_settings_get_the_two_old_hotkeys_and_nothing_else()
    {
        var settings = new AppSettings();
        HotkeyActions.Upgrade(settings);
        Assert.Equal("Ctrl+Shift+F10", settings.Hotkeys![HotkeyActions.Arrange]);
        Assert.Equal("Ctrl+Shift+F9", settings.Hotkeys[HotkeyActions.ResetSession]);
        Assert.All(settings.Hotkeys.Where(h => h.Key is not (HotkeyActions.Arrange or HotkeyActions.ResetSession)), h => Assert.Null(h.Value));
        Assert.Equal(HotkeyActions.All.Count, settings.Hotkeys.Count);
    }

    [Fact]
    public void Migration_from_HotkeyEnabled()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mt-hotkeys-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, "settings.json");
            Directory.CreateDirectory(dir);

            File.WriteAllText(path, """{ "Overlay": { "HotkeyEnabled": false } }""");
            var off = new SettingsStore(path).Load();
            Assert.Null(off.Hotkeys![HotkeyActions.Arrange]); // switched off before: arrange mode starts unbound
            Assert.Null(off.Hotkeys[HotkeyActions.ResetSession]);
            Assert.Null(off.Overlay.HotkeyEnabled);

            File.WriteAllText(path, """{ "Overlay": { "HotkeyEnabled": true } }""");
            var on = new SettingsStore(path).Load();
            Assert.Equal("Ctrl+Shift+F10", on.Hotkeys![HotkeyActions.Arrange]);

            // Saved and loaded again: the old setting is gone and the bindings stay as they are.
            on.Hotkeys[HotkeyActions.Arrange] = null;
            on.Hotkeys[HotkeyActions.Compact] = "Ctrl+Alt+C";
            new SettingsStore(path).Save(on);
            Assert.DoesNotContain("HotkeyEnabled", File.ReadAllText(path));
            var again = new SettingsStore(path).Load();
            Assert.Null(again.Hotkeys![HotkeyActions.Arrange]);
            Assert.Equal("Ctrl+Alt+C", again.Hotkeys[HotkeyActions.Compact]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Hand_edited_hotkeys_that_cannot_work_are_dropped()
    {
        var settings = new AppSettings { Hotkeys = new() { [HotkeyActions.Arrange] = "A", [HotkeyActions.Compact] = "nonsense", [HotkeyActions.AutoPause] = "Ctrl+P" } };
        HotkeyActions.Upgrade(settings);
        Assert.Null(settings.Hotkeys[HotkeyActions.Arrange]);
        Assert.Null(settings.Hotkeys[HotkeyActions.Compact]);
        Assert.Equal("Ctrl+P", settings.Hotkeys[HotkeyActions.AutoPause]);
        Assert.Equal(Hotkey.Parse("Ctrl+P"), HotkeyActions.Bound(settings.Hotkeys, HotkeyActions.AutoPause));
        Assert.Null(HotkeyActions.Bound(settings.Hotkeys, HotkeyActions.StatsWindow));
    }

    [Fact]
    public void Timer_actions_know_their_timer()
    {
        Assert.Equal((0, false), HotkeyActions.Timer(HotkeyActions.ToggleTimer(0)));
        Assert.Equal((1, true), HotkeyActions.Timer(HotkeyActions.ResetTimer(1)));
        Assert.Null(HotkeyActions.Timer(HotkeyActions.Arrange));
        Assert.Null(HotkeyActions.Timer("timer9"));
    }
}
