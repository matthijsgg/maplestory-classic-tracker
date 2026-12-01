using System.Text.RegularExpressions;

namespace MapleTracker.Core.Tests;

/// <summary>
/// Guarantees that GatedHttpClient (src/MapleTracker.Core/Network) is the only code that can open
/// a network connection. Any other source file that uses a networking API fails this test.
/// </summary>
public class NetworkIsolationTests
{
    private static readonly Regex Forbidden = new(
        @"\bHttpClient\b|HttpMessageHandler|SocketsHttpHandler|HttpClientHandler|\bWebClient\b|\bWebRequest\b|" +
        @"HttpWebRequest|\bSocket\b|TcpClient|TcpListener|UdpClient|ClientWebSocket|HttpListener|" +
        @"System\.Net\.Sockets|System\.Net\.Http|\bDns\.|NamedPipeClientStream|SmtpClient",
        RegexOptions.Compiled);

    [Fact]
    public void No_networking_outside_the_gated_client()
    {
        var root = FindRepoRoot();
        var src = Path.Combine(root, "src");
        var allowedDir = Path.Combine(src, "MapleTracker.Core", "Network") + Path.DirectorySeparatorChar;

        var offenders = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => !f.StartsWith(allowedDir, StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => File.ReadLines(f)
                .Select((line, i) => (f, line, i))
                .Where(x => !x.line.TrimStart().StartsWith("//") && !x.line.TrimStart().StartsWith("///"))
                .Where(x => Forbidden.IsMatch(x.line))
                .Select(x => $"{Path.GetRelativePath(root, x.f)}:{x.i + 1}: {x.line.Trim()}"))
            .ToList();

        Assert.True(offenders.Count == 0, "Networking API used outside Network/:\n" + string.Join("\n", offenders));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root (MapleTracker.slnx) not found.");
    }
}
