using System.Text.Json;

namespace MapleTracker.Core.Updates;

/// <summary>
/// A release on GitHub, as <c>GET /repos/{repo}/releases/latest</c> describes it: its version (from the tag), its
/// page, its notes, and its files.
/// </summary>
/// <param name="Files">
/// The release's files by name, each with its download link: only links to this project's own release files on
/// github.com. An installed MapleTracker updates itself from the installer's files (<see cref="UpdateClient.FeedFile"/>
/// and the packages it lists).
/// </param>
public sealed record ReleaseInfo(AppVersion Version, string Tag, Uri Page, string Notes, IReadOnlyDictionary<string, Uri> Files)
{
    /// <summary>This release was made by the installer workflow: an installed MapleTracker can update itself to it.</summary>
    public bool CanInstall => Files.ContainsKey(UpdateClient.FeedFile);

    /// <summary>The release, or null when it isn't one to tell the player about (a draft, a pre-release, a tag that isn't a version).</summary>
    public static ReleaseInfo? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (Bool(root, "draft") || Bool(root, "prerelease")) return null;
            var tag = Text(root, "tag_name");
            if (!AppVersion.TryParse(tag, out var version)) return null;
            if (!Uri.TryCreate(Text(root, "html_url"), UriKind.Absolute, out var page)) return null;
            // Only ever opened in the player's browser: it must be this project's page on github.com.
            if (page.Scheme != Uri.UriSchemeHttps || !page.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                || !page.AbsolutePath.StartsWith($"/{AppInfo.Repository}/releases/", StringComparison.Ordinal)) return null;
            return new ReleaseInfo(version, tag!, page, Text(root, "body") ?? "", FilesOf(root, tag!));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Each file's name and link, where the link is this release's own download on github.com.</summary>
    private static Dictionary<string, Uri> FilesOf(JsonElement root, string tag)
    {
        var files = new Dictionary<string, Uri>(StringComparer.Ordinal);
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return files;
        var prefix = $"/{AppInfo.Repository}/releases/download/{Uri.EscapeDataString(tag)}/";
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var name = Text(asset, "name");
            if (string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains('\\')) continue;
            if (!Uri.TryCreate(Text(asset, "browser_download_url"), UriKind.Absolute, out var url)) continue;
            if (url.Scheme != Uri.UriSchemeHttps || !url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                || !url.IsDefaultPort || !string.IsNullOrEmpty(url.Query)
                || url.AbsolutePath != prefix + Uri.EscapeDataString(name)) continue;
            files[name] = url;
        }
        return files;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
}
