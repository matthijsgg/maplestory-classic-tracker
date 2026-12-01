using System.Net;
using MapleTracker.Core.Network;

namespace MapleTracker.Core.Tests;

public class GatedHttpClientTests
{
    [Theory]
    [InlineData("https://henesys.gg/monsters/snail")]
    [InlineData("https://meso.watch/item/1")]
    [InlineData("http://meowdb.com/msclassic")]          // not HTTPS
    [InlineData("https://meowdb.com:8443/msclassic")]    // non-default port
    [InlineData("https://meowdb.com.evil.example/")]     // look-alike host
    [InlineData("https://cdn.meowdb.com/icons/1.png")]   // subdomain not allowlisted
    [InlineData("https://user@meowdb.com/")]             // credentials in URL
    public async Task Refuses_anything_not_on_the_allowlist(string url)
    {
        var handler = new FakeHandler();
        using var client = new GatedHttpClient(handler);

        await Assert.ThrowsAsync<NetworkPolicyException>(() => client.GetAsync(new Uri(url), "ua"));
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task Allows_meowdb_over_https_with_get_only_and_no_cookies_or_referer()
    {
        var handler = new FakeHandler();
        using var client = new GatedHttpClient(handler);

        var response = await client.GetAsync(new Uri("https://meowdb.com/msclassic/monsters/54"), "test-agent/1.0");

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
            () => client.GetAsync(new Uri("https://meowdb.com/msclassic/monsters/54"), "ua"));
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task Follows_redirect_within_meowdb()
    {
        var handler = new FakeHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/old"))
            {
                var r = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                r.Headers.Location = new Uri("/msclassic/new", UriKind.Relative);
                return r;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("new") };
        });
        using var client = new GatedHttpClient(handler);

        var response = await client.GetAsync(new Uri("https://meowdb.com/msclassic/old"), "ua");

        Assert.Equal("new", response.Body);
        Assert.Equal(new Uri("https://meowdb.com/msclassic/new"), response.FinalUri);
    }
}
