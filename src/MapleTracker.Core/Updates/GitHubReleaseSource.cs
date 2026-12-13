using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace MapleTracker.Core.Updates;

/// <summary>
/// Where Velopack gets an update from: the one release <see cref="UpdateClient"/> found, read through
/// <see cref="GatedHttpClient"/> like every other request (Velopack's own GitHub source would use a connection of its own).
/// <list type="bullet">
/// <item>The feed is the release's <see cref="UpdateClient.FeedFile"/>, cut down to what can be fetched from this release:
/// its full package, and its delta only when the installed version is the one that delta starts from. Anything else
/// (an older version's delta or package, a file the release doesn't have) is left out, so Velopack takes the full package.</item>
/// <item>A package is downloaded only as one of the release's own files, at the size the feed gives; Velopack then checks
/// its SHA-256 before it uses it.</item>
/// </list>
/// </summary>
public sealed class GitHubReleaseSource(UpdateClient client, ReleaseInfo release) : IUpdateSource
{
    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null,
        VelopackAsset? latestLocalRelease = null)
    {
        var json = await client.ReadFeedAsync(release).ConfigureAwait(false);
        VelopackAssetFeed feed;
        try
        {
            feed = VelopackAssetFeed.FromJson(json);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new UpdateDownloadException("The release's package list couldn't be read.", ex);
        }
        return new VelopackAssetFeed { Assets = Usable(feed.Assets ?? [], appId, latestLocalRelease, release) };
    }

    public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress,
        CancellationToken cancelToken = default)
    {
        var size = releaseEntry.Size;
        var reporter = new Callback(bytes => progress(size > 0 ? (int)Math.Clamp(bytes * 100 / size, 0, 100) : 0));
        return client.DownloadAsync(release, releaseEntry.FileName, localFile, size, reporter, cancelToken);
    }

    /// <summary>
    /// The packages Velopack may use: this release's full package, and its delta if it starts from <paramref name="installed"/>
    /// (the installed version's full package, which Velopack keeps).
    /// </summary>
    internal static VelopackAsset[] Usable(IEnumerable<VelopackAsset> assets, string? appId, VelopackAsset? installed, ReleaseInfo release)
    {
        var ours = assets
            .Where(a => a is not null && !string.IsNullOrEmpty(a.FileName) && a.Version is not null)
            .Where(a => appId is null || string.Equals(a.PackageId, appId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var full = ours.FirstOrDefault(a => a.Type == VelopackAssetType.Full && Is(a, release.Version) && release.Files.ContainsKey(a.FileName));
        if (full is null) return [];

        // A delta turns the version just before this one into this one: only of use when that is what's installed.
        var delta = ours.FirstOrDefault(a => a.Type == VelopackAssetType.Delta && a.Version == full.Version && release.Files.ContainsKey(a.FileName));
        var deltaFrom = ours.Where(a => a.Type == VelopackAssetType.Full && a.Version < full.Version).MaxBy(a => a.Version)?.Version;
        return delta is not null && installed?.Version is not null && deltaFrom is not null && installed.Version == deltaFrom ? [full, delta] : [full];
    }

    private static bool Is(VelopackAsset asset, AppVersion version) =>
        asset.Version.Major == version.Major && asset.Version.Minor == version.Minor && asset.Version.Patch == version.Patch
        && !asset.Version.IsPrerelease;

    /// <summary>Reports at once, on the thread that downloads (<see cref="Progress{T}"/> would post to the UI thread).</summary>
    private sealed class Callback(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
