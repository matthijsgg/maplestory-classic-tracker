using System.Net;
using MapleTracker.Core.Network;
using MapleTracker.Core.Updates;
using Velopack;

namespace MapleTracker.Core.Tests;

/// <summary>Updating an installed copy from a release's files (Updates/UpdateClient.cs, Updates/GitHubReleaseSource.cs).</summary>
public sealed class UpdateInstallTests : IDisposable
{
    private const string Download = "https://github.com/matthijsgg/maplestory-classic-tracker/releases/download/";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mt-update-" + Guid.NewGuid().ToString("N"));

    public UpdateInstallTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static string Release(string tag, params string[] files) => $$"""
        {
          "tag_name": "{{tag}}",
          "draft": false,
          "prerelease": false,
          "html_url": "https://github.com/matthijsgg/maplestory-classic-tracker/releases/tag/{{tag}}",
          "body": "",
          "assets": [ {{string.Join(",", files.Select(f => f.StartsWith("{") ? f : $$"""{ "name": "{{f}}", "browser_download_url": "{{Download}}{{tag}}/{{f}}" }"""))}} ]
        }
        """;

    private static readonly string[] Installer =
    [
        "MapleTracker-win-Setup.exe", "MapleTracker-win-Portable.zip", "MapleTracker-1.0.1-full.nupkg",
        "MapleTracker-1.0.1-delta.nupkg", "releases.win.json", "RELEASES",
    ];

    private static string Asset(string type, string version, long size = 100) =>
        $$"""{ "PackageId": "MapleTracker", "Version": "{{version}}", "Type": "{{type}}", "FileName": "MapleTracker-{{version}}-{{type.ToLowerInvariant()}}.nupkg", "SHA1": "x", "SHA256": "y", "Size": {{size}} }""";

    private static VelopackAsset[] Feed(params string[] assets) =>
        VelopackAssetFeed.FromJson($$"""{ "Assets": [ {{string.Join(",", assets)}} ] }""").Assets;

    private static VelopackAsset Installed(string version) => Feed(Asset("Full", version))[0];

    // ── The release's files ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_release_made_by_the_installer_can_be_installed()
    {
        var release = ReleaseInfo.Parse(Release("v1.0.1", Installer))!;
        Assert.True(release.CanInstall);
        Assert.Equal(new Uri(Download + "v1.0.1/releases.win.json"), release.Files["releases.win.json"]);
        Assert.Equal(6, release.Files.Count);
    }

    [Fact]
    public void An_older_release_with_only_a_zip_cannot()
    {
        var release = ReleaseInfo.Parse(Release("v0.1.8", "release-v0.1.8.zip"))!;
        Assert.False(release.CanInstall);
    }

    [Fact]
    public void Only_links_to_this_releases_own_files_on_github_are_kept()
    {
        var release = ReleaseInfo.Parse(Release("v1.0.1",
            "releases.win.json",
            """{ "name": "a.nupkg", "browser_download_url": "https://evil.example/matthijsgg/maplestory-classic-tracker/releases/download/v1.0.1/a.nupkg" }""",
            """{ "name": "b.nupkg", "browser_download_url": "https://github.com/someone-else/project/releases/download/v1.0.1/b.nupkg" }""",
            """{ "name": "c.nupkg", "browser_download_url": "https://github.com/matthijsgg/maplestory-classic-tracker/releases/download/v0.9.0/c.nupkg" }""",
            """{ "name": "d.nupkg", "browser_download_url": "http://github.com/matthijsgg/maplestory-classic-tracker/releases/download/v1.0.1/d.nupkg" }""",
            """{ "name": "e.nupkg", "browser_download_url": "https://github.com/matthijsgg/maplestory-classic-tracker/releases/download/v1.0.1/other.nupkg" }"""))!;
        Assert.Equal(["releases.win.json"], release.Files.Keys);
    }

    // ── Which packages Velopack may use ────────────────────────────────────────────────────────────────────

    private static readonly ReleaseInfo V101 = ReleaseInfo.Parse(Release("v1.0.1", Installer))!;

    private static readonly VelopackAsset[] FeedOf101 = Feed(Asset("Full", "1.0.0"), Asset("Delta", "1.0.1"), Asset("Full", "1.0.1"));

    [Fact]
    public void The_delta_is_used_when_the_installed_version_is_the_one_it_starts_from()
    {
        var usable = GitHubReleaseSource.Usable(FeedOf101, "MapleTracker", Installed("1.0.0"), V101);
        Assert.Equal(["MapleTracker-1.0.1-full.nupkg", "MapleTracker-1.0.1-delta.nupkg"], usable.Select(a => a.FileName));
    }

    [Theory]
    [InlineData("0.9.0")] // two versions behind: the delta starts from 1.0.0
    [InlineData(null)]    // no package kept from the install
    public void Otherwise_only_the_full_package(string? installed)
    {
        var usable = GitHubReleaseSource.Usable(FeedOf101, "MapleTracker", installed is null ? null : Installed(installed), V101);
        Assert.Equal(["MapleTracker-1.0.1-full.nupkg"], usable.Select(a => a.FileName));
    }

    [Fact]
    public void Nothing_the_release_does_not_have_or_for_another_program()
    {
        // The feed names a full package the release doesn't carry: nothing to update to.
        var missing = ReleaseInfo.Parse(Release("v1.0.1", "releases.win.json", "MapleTracker-1.0.1-delta.nupkg"))!;
        Assert.Empty(GitHubReleaseSource.Usable(FeedOf101, "MapleTracker", Installed("1.0.0"), missing));
        Assert.Empty(GitHubReleaseSource.Usable(FeedOf101, "SomethingElse", Installed("1.0.0"), V101));
        // A feed that doesn't match the release's version.
        var other = ReleaseInfo.Parse(Release("v1.0.2", Installer))!;
        Assert.Empty(GitHubReleaseSource.Usable(FeedOf101, "MapleTracker", Installed("1.0.0"), other));
    }

    // ── Downloading ────────────────────────────────────────────────────────────────────────────────────────

    private static (UpdateClient, FakeHandler, GatedHttpClient) Make(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new FakeHandler(respond);
        var http = new GatedHttpClient(handler);
        return (new UpdateClient(new UpdateSettings(), http, "1.0.0", gap: TimeSpan.Zero), handler, http);
    }

    private static HttpResponseMessage Redirect(string to) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(to) }, Content = new StringContent("") };

    private static HttpResponseMessage Bytes(int count) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[count]) };

    [Fact]
    public async Task A_package_is_downloaded_from_the_release_following_githubs_redirect()
    {
        const string signed = "https://release-assets.githubusercontent.com/github-production-release-asset/1/abc?sig=x";
        var (client, handler, http) = Make(req => req.RequestUri!.Host == "github.com" ? Redirect(signed) : Bytes(100));
        using var _ = http;
        var file = Path.Combine(_dir, "full.nupkg");
        var reported = new List<long>();

        await client.DownloadAsync(V101, "MapleTracker-1.0.1-full.nupkg", file, 100, new SyncProgress(reported.Add));

        Assert.Equal(100, new FileInfo(file).Length);
        Assert.Equal(100, reported.Last());
        Assert.Equal([new Uri(Download + "v1.0.1/MapleTracker-1.0.1-full.nupkg"), new Uri(signed)], handler.Requests.Select(r => r.RequestUri));
        Assert.All(handler.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task A_redirect_anywhere_else_is_refused_and_nothing_is_kept()
    {
        var (client, _, http) = Make(_ => Redirect("https://evil.example/x.nupkg"));
        using var __ = http;
        var file = Path.Combine(_dir, "full.nupkg");

        var ex = await Assert.ThrowsAsync<UpdateDownloadException>(() =>
            client.DownloadAsync(V101, "MapleTracker-1.0.1-full.nupkg", file, 100));
        Assert.Equal("The download stopped.", ex.Message);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task A_file_larger_or_smaller_than_the_feed_says_is_refused()
    {
        var file = Path.Combine(_dir, "full.nupkg");
        var (larger, _, http1) = Make(_ => Bytes(150));
        using (http1)
            await Assert.ThrowsAsync<UpdateDownloadException>(() => larger.DownloadAsync(V101, "MapleTracker-1.0.1-full.nupkg", file, 100));
        Assert.False(File.Exists(file));

        var (smaller, _, http2) = Make(_ => Bytes(50));
        using (http2)
        {
            var ex = await Assert.ThrowsAsync<UpdateDownloadException>(() => smaller.DownloadAsync(V101, "MapleTracker-1.0.1-full.nupkg", file, 100));
            Assert.Equal("The download was incomplete.", ex.Message);
        }
    }

    [Fact]
    public async Task Only_the_releases_own_files_are_downloaded()
    {
        var (client, handler, http) = Make(_ => Bytes(100));
        using var _ = http;
        await Assert.ThrowsAsync<UpdateDownloadException>(() =>
            client.DownloadAsync(V101, "MapleTracker-0.9.0-full.nupkg", Path.Combine(_dir, "x"), 100));
        await Assert.ThrowsAsync<UpdateDownloadException>(() =>
            client.DownloadAsync(V101, "MapleTracker-1.0.1-full.nupkg", Path.Combine(_dir, "x"), UpdateClient.MaxPackageBytes + 1));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task The_feed_is_read_from_the_release_and_cut_down_for_velopack()
    {
        var json = $$"""{ "Assets": [ {{Asset("Full", "1.0.0")}}, {{Asset("Delta", "1.0.1")}}, {{Asset("Full", "1.0.1")}} ] }""";
        var (client, handler, http) = Make(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        using var _ = http;

        var feed = await new GitHubReleaseSource(client, V101).GetReleaseFeed(null!, "MapleTracker", "win", null, Installed("1.0.0"));

        Assert.Equal(2, feed.Assets.Length);
        Assert.Equal(new Uri(Download + "v1.0.1/releases.win.json"), Assert.Single(handler.Requests).RequestUri);
    }

    [Fact]
    public async Task An_older_release_has_no_feed_to_read()
    {
        var (client, handler, http) = Make(_ => Bytes(1));
        using var _ = http;
        var old = ReleaseInfo.Parse(Release("v0.1.8", "release-v0.1.8.zip"))!;
        await Assert.ThrowsAsync<UpdateDownloadException>(() => client.ReadFeedAsync(old));
        Assert.Empty(handler.Requests);
    }

    private sealed class SyncProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
