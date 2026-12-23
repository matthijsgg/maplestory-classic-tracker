using System.Text.RegularExpressions;

namespace MapleTracker.Core.Tests;

/// <summary>
/// Checks on the app's source (the app itself is a WPF program these tests can't load), like
/// <see cref="NoGameInteractionTests"/>.
/// </summary>
public class AppConsistencyTests
{
    private static readonly string AppDir = Path.Combine(FindRepoRoot(), "src", "MapleTracker.App");

    private static string Source(string file) => File.ReadAllText(Path.Combine(AppDir, file));

    /// <summary>The main window's files: SettingsWindow.cs and the MainWindow.*.cs parts.</summary>
    private static string WindowSource() =>
        string.Join("\n", Directory.EnumerateFiles(AppDir, "*.cs")
            .Where(f => Path.GetFileName(f) is var n && (n == "SettingsWindow.cs" || n.StartsWith("MainWindow.", StringComparison.Ordinal)))
            .Select(File.ReadAllText));

    /// <summary>
    /// Everything in the tray menu can also be done in the main window: every action the tray menu uses
    /// (<c>a.X</c>) must be used by the window too (<c>Actions.X</c>, or <c>a.X</c> on its own action list).
    /// </summary>
    [Fact]
    public void The_main_window_has_a_control_for_every_tray_menu_item()
    {
        // Not needed in the window: "Open MapleTracker" opens it, and closing it exits.
        string[] notNeeded = ["OpenMainWindow", "Exit"];
        var tray = Regex.Matches(Source("TrayIcon.cs"), @"\ba\.(\w+)\b").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(tray);
        var window = WindowSource();
        var missing = tray.Except(notNeeded)
            .Where(action => !Regex.IsMatch(window, $@"\b(Actions|a)\.{action}\b"))
            .ToList();
        Assert.True(missing.Count == 0, "Tray menu actions with no control in the main window: " + string.Join(", ", missing));
    }

    /// <summary>
    /// Numbers with decimals always use a decimal point (Format.Decimal and the other Format helpers): formatting with
    /// the PC's language put "0,2%" next to "11.7%" on a Dutch PC.
    /// </summary>
    [Fact]
    public void Decimals_never_follow_the_PCs_language()
    {
        var offenders = Directory.EnumerateFiles(AppDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetFileName(f), Line: i + 1, Text: line)))
            .Where(l => Regex.IsMatch(l.Text, @"\{[^{}""]*:[0#]*\.[0#]+\}") ||
                        Regex.IsMatch(l.Text, @"ToString\(""[^""]*\.[0#][^""]*""\)"))
            .Select(l => $"{l.File}:{l.Line}")
            .ToList();
        Assert.True(offenders.Count == 0, "Decimals formatted with the PC's language: " + string.Join(", ", offenders));
    }

    /// <summary>
    /// The main window and the stats window never hide, move or minimize because the game lost focus, was minimized or
    /// closed: the method that handles the game's state doesn't show or hide them, and the stats window is shown and
    /// hidden in one place only.
    /// </summary>
    [Fact]
    public void The_game_state_never_shows_or_hides_the_windows()
    {
        var app = Source("TrackerApp.cs");
        var onStatus = MethodBody(app, "void OnEngineStatus(");
        foreach (var forbidden in new[] { "SetStatsWindowShown", "_statsWindow", ".Hide(", ".Show(", "WindowState", "ShowAndActivate", "ApplyDisplay" })
            Assert.DoesNotContain(forbidden, onStatus);
        // The engine's status only reaches the app through that method.
        Assert.Matches(@"StatusChanged \+= status => Dispatcher\.BeginInvoke\(\(\) => OnEngineStatus\(status\)\);", app);

        // _statsWindow.Hide()/.Show() only in SetStatsWindowShown.
        var setter = MethodBody(app, "void SetStatsWindowShown(");
        var outside = app.Replace(setter, "");
        Assert.DoesNotMatch(@"_statsWindow\??\.(Hide|Show)\(", outside);
        Assert.Matches(@"_statsWindow\??\.Hide\(", setter);

        // The main window's SetStatus only updates what it shows.
        var setStatus = MethodBody(WindowSource(), "public void SetStatus(");
        foreach (var forbidden in new[] { ".Hide(", ".Show(", "WindowState", "Visibility = Visibility.Hidden" })
            Assert.DoesNotContain(forbidden, setStatus);
    }

    /// <summary>The body of the first method whose declaration contains <paramref name="signature"/>, braces included.</summary>
    private static string MethodBody(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{signature}' not found");
        var open = source.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        throw new InvalidOperationException("Unbalanced braces after " + signature);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root (MapleTracker.slnx) not found.");
    }
}
