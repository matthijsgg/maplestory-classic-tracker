using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MapleTracker.Core.GameData;

/// <summary>One entry of maplestory.io's list of builds (<c>GET /api/wz</c>).</summary>
public sealed record WzVersion(
    [property: JsonPropertyName("region")] string? Region,
    [property: JsonPropertyName("mapleVersionId")] string? MapleVersionId,
    [property: JsonPropertyName("isReady")] bool IsReady,
    [property: JsonPropertyName("hasImages")] bool HasImages);

/// <summary>
/// Picks the Classic World build to use: the newest that is ready and not a beta. maplestory.io has no "latest"
/// address, so this is worked out from the list of builds at every start.
/// <list type="bullet">
/// <item>Region <c>MCW</c> (MapleStory Classic World) only.</item>
/// <item>Only versions of digits and dots ("1", "1.2"): that leaves out the betas ("CBT2"), which must never be used.</item>
/// <item>The highest by number, so "1.10" beats "1.9".</item>
/// </list>
/// </summary>
public static partial class GameDataVersion
{
    public const string Region = "MCW";

    public static bool IsRelease(string? version) => version is not null && ReleaseVersion().IsMatch(version);

    /// <summary>The newest ready release build of Classic World; null when the list has none.</summary>
    public static string? Pick(IEnumerable<WzVersion> versions) =>
        versions
            .Where(v => v.IsReady && string.Equals(v.Region, Region, StringComparison.OrdinalIgnoreCase) && IsRelease(v.MapleVersionId))
            .Select(v => v.MapleVersionId!)
            .MaxBy(Parse);

    /// <summary>"1.2" → 1.2.0.0 for comparing; versions with more than four parts compare by their first four.</summary>
    private static Version Parse(string id)
    {
        var parts = id.Split('.').Take(4).Select(p => int.TryParse(p, out var n) ? n : int.MaxValue).ToList();
        while (parts.Count < 2) parts.Add(0);
        return parts.Count switch
        {
            2 => new Version(parts[0], parts[1]),
            3 => new Version(parts[0], parts[1], parts[2]),
            _ => new Version(parts[0], parts[1], parts[2], parts[3]),
        };
    }

    [GeneratedRegex(@"^\d{1,6}(\.\d{1,6}){0,5}$")]
    private static partial Regex ReleaseVersion();
}
