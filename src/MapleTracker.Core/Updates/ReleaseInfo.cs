using System.Text.Json;

namespace MapleTracker.Core.Updates;

/// <summary>
/// A release on GitHub, as <c>GET /repos/{repo}/releases/latest</c> describes it: its version (from the tag), its
/// page and its notes. MapleTracker only tells the player about it; the player downloads it from the page.
/// </summary>
public sealed record ReleaseInfo(AppVersion Version, string Tag, Uri Page, string Notes)
{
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
            return new ReleaseInfo(version, tag!, page, Text(root, "body") ?? "");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
}
