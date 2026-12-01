using System.Text.RegularExpressions;

namespace MapleTracker.Core.Tests;

/// <summary>
/// Guarantees, by scanning the source, that nothing in this program touches the game's process or sends
/// input: no memory access, no process handles, no simulated keys/clicks, no window messages, no hooks.
/// </summary>
public class NoGameInteractionTests
{
    private static readonly Regex Forbidden = new(
        @"\b(SendInput|keybd_event|mouse_event|PostMessage\w*|SendMessage\w*|SendNotifyMessage|" +
        @"OpenProcess|ReadProcessMemory|WriteProcessMemory|VirtualAllocEx|CreateRemoteThread|" +
        @"SetWindowsHookEx\w*|PrintWindow|AttachThreadInput|SetForegroundWindow|" +
        @"GetProcessById|GetProcessesByName|GetProcesses|NtQueryInformationProcess|DebugActiveProcess)\b",
        RegexOptions.Compiled);

    [Fact]
    public void Source_contains_no_game_interaction_apis()
    {
        var root = FindRepoRoot();
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadLines(f)
                .Select((line, i) => (f, line, i))
                .Where(x => !x.line.TrimStart().StartsWith("//"))
                .Where(x => Forbidden.IsMatch(x.line))
                .Select(x => $"{Path.GetRelativePath(root, x.f)}:{x.i + 1}: {x.line.Trim()}"))
            .ToList();

        Assert.True(offenders.Count == 0, "Game-interaction API found:\n" + string.Join("\n", offenders));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root (MapleTracker.slnx) not found.");
    }
}
