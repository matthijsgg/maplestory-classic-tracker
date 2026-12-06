using System.Text.Json;

namespace MapleTracker.Core.Updates;

/// <summary>
/// A release on GitHub, as <c>GET /repos/{repo}/releases/latest</c> describes it: its version (from the tag), its
/// page, its notes, and the zip that holds MapleTracker.exe.
/// </summary>
/// <param name="Sha256">The zip's SHA-256 as GitHub computed it (hex, lower case); null when GitHub didn't give one.</param>
public sealed record ReleaseInfo(AppVersion Version, string Tag, Uri Page, string Notes, string AssetName, Uri AssetUrl, long AssetSize, string? Sha256)
{
    /// <summary>The release, or null when it isn't one MapleTracker can update to (a draft, a pre-release, no zip, a tag that isn't a version).</summary>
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
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

            // The release workflow names it release-v0.1.4.zip; any other single zip will do.
            var zips = assets.EnumerateArray()
                .Where(a => a.ValueKind == JsonValueKind.Object && Text(a, "name")?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true)
                .ToList();
            var asset = zips.FirstOrDefault(a => string.Equals(Text(a, "name"), $"release-{tag}.zip", StringComparison.OrdinalIgnoreCase));
            if (asset.ValueKind == JsonValueKind.Undefined)
            {
                if (zips.Count != 1) return null;
                asset = zips[0];
            }

            if (!Uri.TryCreate(Text(asset, "browser_download_url"), UriKind.Absolute, out var url)) return null;
            if (!asset.TryGetProperty("size", out var sizeElement) || !sizeElement.TryGetInt64(out var size) || size <= 0) return null;
            return new ReleaseInfo(version, tag!, page, Text(root, "body") ?? "", Text(asset, "name")!, url, size, Sha256Of(Text(asset, "digest")));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"sha256:ab12…" → "ab12…"; null for anything else.</summary>
    private static string? Sha256Of(string? digest)
    {
        const string prefix = "sha256:";
        if (digest is null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var hex = digest[prefix.Length..].Trim().ToLowerInvariant();
        return hex.Length == 64 && hex.All(char.IsAsciiHexDigit) ? hex : null;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
}
