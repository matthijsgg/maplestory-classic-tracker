using System.Net;
using MapleTracker.Core.Network;
using MapleTracker.Core.Updates;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>New versions from GitHub releases (src/MapleTracker.Core/Updates).</summary>
public sealed class UpdateTests
{
    private static readonly Uri Latest = new("https://api.github.com/repos/matthijsgg/maplestory-classic-tracker/releases/latest");

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
    private readonly UpdateSettings _settings = new();
    private Func<HttpRequestMessage, HttpResponseMessage> _respond = _ => Json(Release("v0.1.4"));

    private static string Release(string tag, bool prerelease = false, bool draft = false,
        string page = "https://github.com/matthijsgg/maplestory-classic-tracker/releases/tag/{0}") => $$"""
        {
          "tag_name": "{{tag}}",
          "name": "{{tag}}",
          "draft": {{(draft ? "true" : "false")}},
          "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "{{string.Format(page, tag)}}",
          "body": "## What's Changed\r\n* Updates by @someone",
          "assets": [ { "name": "release-{{tag}}.zip", "size": 1234 } ]
        }
        """;

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static HttpResponseMessage Status(HttpStatusCode code) => new(code) { Content = new StringContent("") };

    private (UpdateClient Client, FakeHandler Handler, GatedHttpClient Http) Make(string version = "0.1.3")
    {
        var handler = new FakeHandler(req => _respond(req));
        var http = new GatedHttpClient(handler);
        var client = new UpdateClient(_settings, http, version, _time, gap: TimeSpan.Zero);
        return (client, handler, http);
    }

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
    public void A_release_gives_its_version_page_and_notes()
    {
        var release = ReleaseInfo.Parse(Release("v0.1.4"))!;
        Assert.Equal(new AppVersion(0, 1, 4), release.Version);
        Assert.Equal(new Uri("https://github.com/matthijsgg/maplestory-classic-tracker/releases/tag/v0.1.4"), release.Page);
        Assert.Contains("What's Changed", release.Notes);
    }

    [Fact]
    public void Drafts_pre_releases_odd_tags_and_pages_elsewhere_are_not_offered()
    {
        Assert.Null(ReleaseInfo.Parse(Release("v0.1.4", prerelease: true)));
        Assert.Null(ReleaseInfo.Parse(Release("v0.1.4", draft: true)));
        Assert.Null(ReleaseInfo.Parse(Release("nightly")));
        Assert.Null(ReleaseInfo.Parse("not json"));
        // The page opens in the player's browser: only this project's release page on github.com.
        Assert.Null(ReleaseInfo.Parse(Release("v0.1.4", page: "https://evil.example/{0}")));
        Assert.Null(ReleaseInfo.Parse(Release("v0.1.4", page: "http://github.com/matthijsgg/maplestory-classic-tracker/releases/tag/{0}")));
        Assert.Null(ReleaseInfo.Parse(Release("v0.1.4", page: "https://github.com/someone-else/project/releases/tag/{0}")));
    }

    // ── Where it may go ────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("https://api.github.com/repos/matthijsgg/maplestory-classic-tracker/releases/latest", true)]
    // An update: this project's own release files, and where github.com sends their downloads.
    [InlineData("https://github.com/matthijsgg/maplestory-classic-tracker/releases/download/v1.0.0/releases.win.json", true)]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/1479030005/abc?sig=x", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset-2e65be/1/2?x=y", true)]
    [InlineData("https://github.com/matthijsgg/maplestory-classic-tracker/releases/../../other/x/releases/download/v1/x", false)]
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
}
