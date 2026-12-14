using System.Net;
using System.Net.Http.Headers;
using MapleTracker.Core.Network;

namespace MapleTracker.Core.Tests;

public class GatedHttpClientTests
{
    [Theory]
    [InlineData("https://henesys.gg/monsters/snail")]
    [InlineData("https://meso.watch/item/1")]
    [InlineData("https://meowdb.com/msclassic")]         // no longer used
    [InlineData("http://maplestory.io/api")]             // not HTTPS
    [InlineData("https://maplestory.io:8443/api")]       // non-default port
    [InlineData("https://maplestory.io.evil.example/")]  // look-alike host
    [InlineData("https://cdn.maplestory.io/icons/1.png")] // subdomain not allowlisted
    [InlineData("https://user@maplestory.io/")]          // credentials in URL
    [InlineData("https://api.cozy.markets/v1")]          // only cozy.markets itself
    public async Task Refuses_anything_not_on_the_allowlist(string url)
    {
        var handler = new FakeHandler();
        using var client = new GatedHttpClient(handler);

        await Assert.ThrowsAsync<NetworkPolicyException>(() => client.GetAsync(new Uri(url), "ua"));
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task Allows_maplestory_io_over_https_with_get_only_and_no_cookies_or_referer()
    {
        var handler = new FakeHandler();
        using var client = new GatedHttpClient(handler);

        var response = await client.GetAsync(new Uri("https://maplestory.io/api/monsters/54"), "test-agent/1.0");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Null(request.Content);
        Assert.Null(request.Headers.Referrer);
        Assert.False(request.Headers.Contains("Cookie"));
        Assert.Equal("test-agent/1.0", string.Join(" ", request.Headers.GetValues("User-Agent")));
    }

    [Fact]
    public async Task Refuses_redirect_to_another_host()
    {
        var handler = new FakeHandler(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Found);
            r.Headers.Location = new Uri("https://example.com/elsewhere");
            return r;
        });
        using var client = new GatedHttpClient(handler);

        await Assert.ThrowsAsync<NetworkPolicyException>(
            () => client.GetAsync(new Uri("https://maplestory.io/api/monsters/54"), "ua"));
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task Follows_redirect_within_the_same_host()
    {
        var handler = new FakeHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/old"))
            {
                var r = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                r.Headers.Location = new Uri("/api/new", UriKind.Relative);
                return r;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("new") };
        });
        using var client = new GatedHttpClient(handler);

        var response = await client.GetAsync(new Uri("https://maplestory.io/api/old"), "ua");

        Assert.Equal("new", response.Body);
        Assert.Equal(new Uri("https://maplestory.io/api/new"), response.FinalUri);
    }

    [Fact]
    public async Task Sends_an_api_key_and_etag_and_returns_the_new_etag()
    {
        var handler = new FakeHandler(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            r.Headers.ETag = new EntityTagHeaderValue("\"v2\"");
            return r;
        });
        using var client = new GatedHttpClient(handler);

        var response = await client.GetAsync(new Uri("https://cozy.markets/trade-api/dev/v1/usual-prices?world=zenith"), "ua",
            accept: "application/json", bearerToken: "cozy_abc", ifNoneMatch: "\"v1\"");

        var request = Assert.Single(handler.Requests);
        Assert.Equal("Bearer cozy_abc", request.Headers.Authorization?.ToString());
        Assert.Equal("\"v1\"", request.Headers.IfNoneMatch.Single().ToString());
        Assert.Equal("\"v2\"", response.ETag);
    }

    [Fact]
    public async Task Never_passes_an_api_key_on_to_another_host()
    {
        var handler = new FakeHandler(req =>
        {
            if (req.RequestUri!.Host == "cozy.markets")
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found);
                r.Headers.Location = new Uri("https://maplestory.io/api/wz");
                return r;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        });
        using var client = new GatedHttpClient(handler);

        await client.GetAsync(new Uri("https://cozy.markets/trade-api/dev/v1/usual-prices"), "ua", bearerToken: "cozy_abc", ifNoneMatch: "\"v1\"");

        Assert.Equal(2, handler.Count);
        Assert.NotNull(handler.Requests[0].Headers.Authorization);
        Assert.Null(handler.Requests[1].Headers.Authorization);
        Assert.Empty(handler.Requests[1].Headers.IfNoneMatch);
    }

    [Fact]
    public async Task Not_modified_is_an_answer_not_a_redirect()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        using var client = new GatedHttpClient(handler);

        var response = await client.GetAsync(new Uri("https://cozy.markets/trade-api/dev/v1/usual-prices"), "ua", ifNoneMatch: "\"v1\"");

        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        Assert.Equal(1, handler.Count);
    }
}
