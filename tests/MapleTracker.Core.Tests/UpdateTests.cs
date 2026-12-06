using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using MapleTracker.Core.Network;
using MapleTracker.Core.Updates;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>New versions from GitHub releases (src/MapleTracker.Core/Updates).</summary>
public sealed class UpdateTests : IDisposable
{
    private static readonly Uri Latest = new("https://api.github.com/repos/matthijsgg/maplestory-classic-tracker/releases/latest");
    private const string AssetUrl = "https://github.com/matthijsgg/maplestory-classic-tracker/releases/download/v0.1.4/release-v0.1.4.zip";
    private const string AssetHostUrl = "https://release-assets.githubusercontent.com/github-production-release-asset/1479030005/abc?sig=x";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mt-update-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
    private readonly UpdateSettings _settings = new();
    private Func<HttpRequestMessage, HttpResponseMessage> _respond = _ => Json(Release("v0.1.4"));

    public UpdateTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static string Release(string tag, long size = 1234, string? digest = null, bool prerelease = false, bool draft = false,
        string assetName = "") => $$"""
        {
          "tag_name": "{{tag}}",
          "name": "{{tag}}",
          "draft": {{(draft ? "true" : "false")}},
          "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "https://github.com/matthijsgg/maplestory-classic-tracker/releases/tag/{{tag}}",
          "body": "## What's Changed\r\n* Updates by @someone",
          "assets": [
            { "name": "{{(assetName == "" ? $"release-{tag}.zip" : assetName)}}", "size": {{size}},
              "digest": {{(digest is null ? "null" : $"\"{digest}\"")}}, "content_type": "application/zip",
              "browser_download_url": "https://github.com/matthijsgg/maplestory-classic-tracker/releases/download/{{tag}}/release-{{tag}}.zip" }
          ]
        }
        """;

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static HttpResponseMessage Status(HttpStatusCode code) => new(code) { Content = new StringContent("") };

    private (UpdateClient Client, FakeHandler Handler, GatedHttpClient Http) Make(string version = "0.1.3")
    {
        var handler = new FakeHandler(req => _respond(req));
        var http = new GatedHttpClient(handler);
        var client = new UpdateClient(_settings, http, version, Path.Combine(_dir, "downloads"), _time, gap: TimeSpan.Zero);
        return (client, handler, http);
    }

    /// <summary>A release zip as the workflow makes it: MapleTracker\MapleTracker.exe.</summary>
    private static byte[] Zip(string entry = "MapleTracker/MapleTracker.exe", byte[]? exe = null)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var stream = archive.CreateEntry(entry).Open();
            stream.Write(exe ?? "MZ new version"u8.ToArray());
        }
        return memory.ToArray();
    }

    private static string Digest(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Answers like GitHub: the API, then github.com redirecting the download to its file host.</summary>
    private Func<HttpRequestMessage, HttpResponseMessage> GitHub(byte[] zip, string? digest = "", long? size = null) => req =>
    {
        var url = req.RequestUri!.AbsoluteUri;
        if (url == Latest.AbsoluteUri) return Json(Release("v0.1.4", size ?? zip.Length, digest == "" ? Digest(zip) : digest));
        if (url == AssetUrl)
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri(AssetHostUrl);
            return redirect;
        }
        if (url == AssetHostUrl) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        return Status(HttpStatusCode.NotFound);
    };

    // ── Versions ───────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("v0.1.4", 0, 1, 4)]
    [InlineData("0.1.4", 0, 1, 4)]
    [InlineData("V1.2", 1, 2, 0)]
    [InlineData(" 10.0.12 ", 10, 0, 12)]
    public void Versions_and_tags_are_read(string text, int major, int minor, int patch)
    {
        Assert.True(AppVersion.TryParse(text, out var v));
        Assert.Equal(new AppVersion(major, minor, patch), v);
    }

    [Theory]
    [InlineData("v0.2.0-beta")]
    [InlineData("0.1.4+abc")]
    [InlineData("1")]
    [InlineData("1.2.3.4")]
    [InlineData("latest")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_but_a_plain_version_is_not_one(string? text) => Assert.False(AppVersion.TryParse(text, out _));

    [Fact]
    public void Versions_compare_by_number_not_by_text()
    {
        Assert.True(AppVersion.Parse("0.1.10") > AppVersion.Parse("0.1.9"));
        Assert.True(AppVersion.Parse("1.0.0") > AppVersion.Parse("0.99.99"));
        Assert.True(AppVersion.Parse("0.1.4") == AppVersion.Parse("v0.1.4"));
    }

    // ── The release ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_release_gives_its_version_zip_size_and_checksum()
    {
        var hash = new string('a', 64);
        var release = ReleaseInfo.Parse(Release("v0.1.4", 76418136, "sha256:" + hash.ToUpperInvariant()))!;
        Assert.Equal(new AppVersion(0, 1, 4), release.Version);
        Assert.Equal("release-v0.1.4.zip", release.AssetName);
        Assert.Equal(new Uri(AssetUrl), release.AssetUrl);
        Assert.Equal(76418136, release.AssetSize);
        Assert.Equal(hash, release.Sha256);
        Assert.Contains("What's Changed", release.Notes);
    }

    [Fact]
    public void Drafts_pre_releases_odd_tags_and_releases_without_a_zip_are_not_offered()
    {
        Assert.Null(ReleaseInfo.Parse(Release("v0.1.4", prerelease: true)));
        Assert.Null(ReleaseInfo.Parse(Release("v0.1.4", draft: true)));
        Assert.Null(ReleaseInfo.Parse(Release("nightly")));
        Assert.Null(ReleaseInfo.Parse(Release("v0.1.4", assetName: "notes.txt")));
        Assert.Null(ReleaseInfo.Parse(Release("v0.1.4", size: 0)));
        Assert.Null(ReleaseInfo.Parse("not json"));
        Assert.Null(ReleaseInfo.Parse(Release("v0.1.4", digest: "md5:abc"))?.Sha256);
    }

    // ── Where it may go ────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("https://api.github.com/repos/matthijsgg/maplestory-classic-tracker/releases/latest", true)]
    [InlineData(AssetUrl, true)]
    [InlineData(AssetHostUrl, true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset-2e65be/1/2?x=y", true)]
    [InlineData("https://api.github.com/repos/someone-else/project/releases/latest", false)]
    [InlineData("https://api.github.com/user", false)]
    [InlineData("https://api.github.com/repos/matthijsgg/maplestory-classic-tracker/releases/../../other/x/releases/latest", false)]
    [InlineData("https://github.com/matthijsgg/maplestory-classic-tracker", false)]
    [InlineData("https://github.com/someone-else/project/releases/download/v1/x.zip", false)]
    [InlineData("https://gist.github.com/matthijsgg/maplestory-classic-tracker/releases/download/v1/x.zip", false)]
    [InlineData("http://github.com/matthijsgg/maplestory-classic-tracker/releases/download/v1/x.zip", false)]
    [InlineData("https://raw.githubusercontent.com/matthijsgg/maplestory-classic-tracker/main/README.md", false)]
    [InlineData("https://objects.githubusercontent.com/other-bucket/x", false)]
    public void Only_this_projects_releases_on_GitHub(string url, bool allowed) =>
        Assert.Equal(allowed, AllowedHosts.IsAllowed(new Uri(url)));

    // ── Checking ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_newer_release_is_found_with_one_request_and_no_key()
    {
        var (client, handler, http) = Make();
        using var _ = http;

        Assert.Equal(UpdateCheck.Available, await client.CheckAsync());
        Assert.Equal(new AppVersion(0, 1, 4), client.Latest!.Version);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(Latest, request.RequestUri);
        Assert.Null(request.Headers.Authorization);
        Assert.StartsWith("maplestory-classic-tracker/", request.Headers.UserAgent.ToString());
        Assert.Contains("application/vnd.github+json", request.Headers.Accept.ToString());
    }

    [Theory]
    [InlineData("0.1.4")]
    [InlineData("0.2.0")]
    public async Task The_same_or_an_older_release_is_not_offered(string current)
    {
        var (client, _, http) = Make(current);
        using var _ = http;
        Assert.Equal(UpdateCheck.UpToDate, await client.CheckAsync());
        Assert.Null(client.Latest);
    }

    [Fact]
    public async Task No_release_yet_is_up_to_date()
    {
        _respond = _ => Status(HttpStatusCode.NotFound);
        var (client, _, http) = Make();
        using var _ = http;
        Assert.Equal(UpdateCheck.UpToDate, await client.CheckAsync());
    }

    [Theory]
    [InlineData("0.0.0")]
    [InlineData("1.0.0-dev")]
    public async Task A_development_build_never_asks(string version)
    {
        var (client, handler, http) = Make(version);
        using var _ = http;
        Assert.False(client.CanCheck);
        Assert.Equal(UpdateCheck.Unavailable, await client.CheckAsync(force: true));
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task Automatic_checks_wait_12_hours_and_stop_when_switched_off()
    {
        var (client, handler, http) = Make();
        using var _ = http;

        await client.CheckAsync();
        Assert.Equal(UpdateCheck.Unavailable, await client.CheckAsync());
        _time.Advance(UpdateClient.CheckInterval);
        Assert.Equal(UpdateCheck.Available, await client.CheckAsync());
        Assert.Equal(2, handler.Count);

        client.SetCheckAutomatically(false);
        _time.Advance(UpdateClient.CheckInterval);
        Assert.Equal(UpdateCheck.Unavailable, await client.CheckAsync());
        Assert.Equal(2, handler.Count);

        // "Check now" still asks.
        Assert.Equal(UpdateCheck.Available, await client.CheckAsync(force: true));
        Assert.Equal(3, handler.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task GitHubs_limit_waits_an_hour_even_for_check_now(HttpStatusCode code)
    {
        _respond = _ => Status(code);
        var (client, handler, http) = Make();
        using var _ = http;

        Assert.Equal(UpdateCheck.Failed, await client.CheckAsync());
        Assert.NotNull(client.Problem);
        Assert.Equal(UpdateCheck.Unavailable, await client.CheckAsync(force: true));
        Assert.Equal(1, handler.Count);

        _respond = _ => Json(Release("v0.1.4"));
        _time.Advance(UpdateClient.RetryAfterRefused);
        Assert.Equal(UpdateCheck.Available, await client.CheckAsync(force: true));
        Assert.Null(client.Problem);
    }

    [Fact]
    public async Task A_skipped_version_is_skipped_until_a_newer_one_is_out()
    {
        var (client, _, http) = Make();
        using var _ = http;

        await client.CheckAsync();
        client.Skip(client.Latest!);
        Assert.Equal("0.1.4", _settings.SkippedVersion);
        Assert.True(client.IsSkipped(client.Latest!));

        _respond = _ => Json(Release("v0.1.5"));
        await client.CheckAsync(force: true);
        Assert.False(client.IsSkipped(client.Latest!));
    }

    // ── Downloading ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_download_follows_GitHubs_redirect_is_checked_and_gives_the_new_exe()
    {
        var zip = Zip();
        _respond = GitHub(zip);
        var (client, handler, http) = Make();
        using var _ = http;
        await client.CheckAsync();
        var destination = Path.Combine(_dir, "MapleTracker.exe.new");
        var progress = new List<double>();

        await client.DownloadAsync(client.Latest!, destination, new SyncProgress(progress.Add));

        Assert.Equal("MZ new version", File.ReadAllText(destination));
        Assert.All(handler.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.Equal([Latest, new Uri(AssetUrl), new Uri(AssetHostUrl)], handler.Requests.Select(r => r.RequestUri));
        Assert.Equal(1.0, progress[^1]);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_dir, "downloads"))); // the zip is removed
    }

    [Fact]
    public async Task A_download_that_doesnt_match_the_checksum_is_refused()
    {
        _respond = GitHub(Zip(), digest: "sha256:" + new string('0', 64));
        await AssertRefused("checksum");
    }

    [Fact]
    public async Task A_download_of_the_wrong_size_is_refused()
    {
        var zip = Zip();
        _respond = GitHub(zip, digest: null, size: zip.Length + 10);
        await AssertRefused("size");
    }

    [Fact]
    public async Task A_zip_without_MapleTracker_exe_is_refused()
    {
        _respond = GitHub(Zip(entry: "MapleTracker/Other.exe"));
        await AssertRefused("MapleTracker.exe");
    }

    [Fact]
    public async Task An_exe_that_isnt_a_program_is_refused()
    {
        _respond = GitHub(Zip(exe: "#!/bin/sh"u8.ToArray()));
        await AssertRefused("isn't a program");
    }

    [Fact]
    public async Task A_redirect_off_the_allowlist_is_never_followed()
    {
        var github = GitHub(Zip());
        _respond = req =>
        {
            if (req.RequestUri!.AbsoluteUri != AssetUrl) return github(req);
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://evil.example/MapleTracker.zip");
            return redirect;
        };
        var handler = await AssertRefused("didn't finish");
        Assert.DoesNotContain(handler.Requests, r => r.RequestUri!.Host == "evil.example");
    }

    private async Task<FakeHandler> AssertRefused(string because)
    {
        var (client, handler, http) = Make();
        using var _ = http;
        await client.CheckAsync();
        var destination = Path.Combine(_dir, "MapleTracker.exe.new");

        var ex = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(client.Latest!, destination));
        Assert.Contains(because, ex.Message);
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(destination + ".part"));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_dir, "downloads")));
        return handler;
    }

    /// <summary>Reports on the calling thread (Progress&lt;T&gt; posts later, after the test has looked).</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    // ── Swapping the exe ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_new_exe_takes_the_running_ones_place_and_the_old_one_is_cleaned_up_later()
    {
        var exe = Path.Combine(_dir, "MapleTracker.exe");
        File.WriteAllText(exe, "old");
        File.WriteAllText(ExeSwap.NewPath(exe), "new");

        ExeSwap.Install(exe, ExeSwap.NewPath(exe));

        Assert.Equal("new", File.ReadAllText(exe));
        Assert.Equal("old", File.ReadAllText(ExeSwap.OldPath(exe)));
        Assert.True(ExeSwap.CleanUp(exe));
        Assert.False(File.Exists(ExeSwap.OldPath(exe)));
        Assert.Equal("new", File.ReadAllText(exe));
    }

    [Fact]
    public void A_failed_swap_leaves_the_exe_as_it_was()
    {
        var exe = Path.Combine(_dir, "MapleTracker.exe");
        File.WriteAllText(exe, "old");

        Assert.ThrowsAny<IOException>(() => ExeSwap.Install(exe, Path.Combine(_dir, "missing.exe")));

        Assert.Equal("old", File.ReadAllText(exe));
        Assert.False(File.Exists(ExeSwap.OldPath(exe)));
    }
}
