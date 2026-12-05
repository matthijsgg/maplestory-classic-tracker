using System.Net;
using System.Net.Http.Headers;
using MapleTracker.Core.CozyMarkets;
using MapleTracker.Core.Network;
using MapleTracker.Core.Pricing;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>Free Market prices from Cozy Markets' Data API (src/MapleTracker.Core/CozyMarkets).</summary>
public sealed class CozyMarketsClientTests : IDisposable
{
    // A made-up key in the shape cozy.markets hands out; the real one is only ever in the player's settings.
    private const string Key = "cozy_TestKey0123456789abcdefABCDEF";

    private static readonly DateTimeOffset Updated = new(2026, 12, 5, 18, 5, 40, TimeSpan.Zero);
    private static readonly DateTimeOffset NextUpdate = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mt-cozy-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(Updated.AddMinutes(30));
    private readonly CozyMarketsSettings _settings = new();
    private string? _key = Key;
    private int _saves;
    private Func<HttpRequestMessage, HttpResponseMessage> _respond = _ => Ok("zenith");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static string Body(string world, DateTimeOffset? updated = null) => $$"""
        {
          "source": "Cozy Markets",
          "world": "{{world}}",
          "attribution": "Prices from Cozy Markets (https://cozy.markets)",
          "terms": "https://cozy.markets/developers#rules",
          "updated_at": "{{(updated ?? Updated):O}}",
          "next_update_at": "{{NextUpdate:O}}",
          "count": 4,
          "items": [
            { "item_id": 396, "game_id": 4000049, "name": "Leather", "gender": null, "usual": 120, "basis": "sold",
              "window": "day", "listings": 317, "sales": 237, "url": "https://cozy.markets/items/396?world={{world}}" },
            { "item_id": 907, "game_id": 1032007, "name": "Emerald Earrings", "gender": null, "usual": 39999, "basis": "listed",
              "window": "week", "listings": 374, "sales": 168, "url": "https://cozy.markets/items/907?world={{world}}" },
            { "item_id": 50, "game_id": 1040002, "name": "Red Cloth Vest", "gender": "men", "usual": 1500, "basis": "sold",
              "window": "3d", "listings": 10, "sales": 4, "url": "https://cozy.markets/items/50" },
            { "item_id": 12, "game_id": null, "name": "Not In The Client", "gender": null, "usual": 999, "basis": "sold",
              "window": "day", "listings": 1, "sales": 1, "url": "https://cozy.markets/items/12" }
          ]
        }
        """;

    private static HttpResponseMessage Ok(string world, string etag = "\"cozy-zenith-1-json-gzip\"", DateTimeOffset? updated = null)
    {
        var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body(world, updated)) };
        r.Headers.ETag = EntityTagHeaderValue.Parse(etag);
        return r;
    }

    private (CozyMarketsClient Client, FakeHandler Handler, GatedHttpClient Http) Make()
    {
        var handler = new FakeHandler(req => _respond(req));
        var http = new GatedHttpClient(handler);
        var client = new CozyMarketsClient(_settings, () => _key, http, _dir, _time, () => _saves++, gap: TimeSpan.Zero);
        return (client, handler, http);
    }

    [Fact]
    public async Task Nothing_is_sent_without_a_key_or_while_switched_off()
    {
        _key = null;
        var (client, handler, http) = Make();
        using var _ = http;

        Assert.Equal(CozyMarketsStatus.NoKey, client.Status);
        Assert.Equal(CozyRefresh.Unavailable, await client.RefreshAsync(force: true));

        _key = Key;
        client.SetEnabled(false);
        Assert.Equal(CozyMarketsStatus.Off, client.Status);
        Assert.Equal(CozyRefresh.Unavailable, await client.RefreshAsync(force: true));
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task Downloads_the_worlds_usual_prices_with_the_key_and_keeps_them()
    {
        var (client, handler, http) = Make();
        using var _ = http;

        Assert.Equal(CozyRefresh.Fetched, await client.RefreshAsync());

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://cozy.markets/trade-api/dev/v1/usual-prices?world=zenith", request.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.Equal(Key, request.Headers.Authorization?.Parameter);
        Assert.Equal("application/json", request.Headers.Accept.Single().MediaType);
        Assert.Empty(request.Headers.IfNoneMatch);

        var file = client.Prices!;
        Assert.Equal("zenith", file.World);
        Assert.Equal(Updated, file.UpdatedAt);
        Assert.Equal(4, file.Items.Count);
        Assert.Equal(_time.GetUtcNow(), client.CheckedAt);

        // Kept on this PC: a new start uses it without asking.
        var (again, handler2, http2) = Make();
        using var __ = http2;
        Assert.Equal(4, again.Prices?.Items.Count);
        Assert.Equal(CozyRefresh.NotNeeded, await again.RefreshAsync());
        Assert.Equal(0, handler2.Count);
    }

    [Fact]
    public void Prices_are_keyed_by_game_id_with_the_world_as_source()
    {
        var file = CozyPriceFile.Parse(Body("zenith"))!;
        var prices = file.ToFmPrices().ToDictionary(p => p.ItemId);

        Assert.Equal(3, prices.Count); // the item without a game id is left out
        Assert.Equal(new FmPrice(4000049, 120, "Cozy Markets (Zenith)", Updated, 237), prices[4000049]);
        Assert.Equal(374, prices[1032007].Samples); // "listed": based on listings
        Assert.Equal("men", file.Items.Single(i => i.ItemId == 50).Gender);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Just a moment...</html>")]
    [InlineData("""{"error": "No key"}""")]
    [InlineData("""{"world": "zenith", "items": []}""")] // no date
    public void Anything_but_a_price_file_is_refused(string body) => Assert.Null(CozyPriceFile.Parse(body));

    [Fact]
    public async Task Asks_again_only_after_the_next_update_with_the_etag()
    {
        var (client, handler, http) = Make();
        using var _ = http;
        await client.RefreshAsync();

        _time.SetUtcNow(NextUpdate.AddMinutes(5)); // due, but the new file takes a few minutes
        Assert.Equal(CozyRefresh.NotNeeded, await client.RefreshAsync());
        Assert.Equal(NextUpdate + CozyMarketsClient.AfterUpdate, client.NextCheckAt);

        _respond = _ => new HttpResponseMessage(HttpStatusCode.NotModified);
        _time.SetUtcNow(NextUpdate.AddMinutes(11));
        var before = client.Prices;
        Assert.Equal(CozyRefresh.Unchanged, await client.RefreshAsync());
        Assert.Equal("\"cozy-zenith-1-json-gzip\"", handler.Requests[^1].Headers.IfNoneMatch.Single().ToString());
        Assert.Same(before, client.Prices);

        // Unchanged: wait a while before asking again.
        Assert.Equal(CozyRefresh.NotNeeded, await client.RefreshAsync());
        _time.Advance(CozyMarketsClient.RecheckWhenUnchanged);
        _respond = _ => Ok("zenith", "\"cozy-zenith-2-json-gzip\"", NextUpdate.AddMinutes(6));
        Assert.Equal(CozyRefresh.Fetched, await client.RefreshAsync());
        Assert.Equal(NextUpdate.AddMinutes(6), client.Prices!.UpdatedAt);
        Assert.Equal(3, handler.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CozyMarketsStatus.KeyRefused)]
    [InlineData(HttpStatusCode.Forbidden, CozyMarketsStatus.NotApproved)]
    public async Task A_refused_key_stops_requests_until_another_key_is_entered(HttpStatusCode code, CozyMarketsStatus status)
    {
        _respond = _ => new HttpResponseMessage(code) { Content = new StringContent("""{"error":"no"}""") };
        var (client, handler, http) = Make();
        using var _ = http;

        Assert.Equal(CozyRefresh.Unavailable, await client.RefreshAsync());
        Assert.Equal(status, client.Status);
        Assert.Equal(CozyRefresh.Unavailable, await client.RefreshAsync(force: true));
        Assert.Equal(1, handler.Count);

        _respond = _ => Ok("zenith");
        client.KeyChanged();
        Assert.Equal(CozyMarketsStatus.On, client.Status);
        Assert.Equal(CozyRefresh.Fetched, await client.RefreshAsync(force: true));
    }

    [Fact]
    public async Task Too_many_requests_waits_five_minutes_even_when_forced()
    {
        _respond = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        var (client, handler, http) = Make();
        using var _ = http;

        Assert.Equal(CozyRefresh.Failed, await client.RefreshAsync());
        Assert.NotNull(client.Problem);
        Assert.Equal(CozyRefresh.Unavailable, await client.RefreshAsync(force: true));

        _time.Advance(CozyMarketsClient.RetryAfterTooMany);
        _respond = _ => Ok("zenith");
        Assert.Equal(CozyRefresh.Fetched, await client.RefreshAsync());
        Assert.Null(client.Problem);
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task A_failure_keeps_the_prices_already_here_and_tries_again_later()
    {
        var (client, _, http) = Make();
        using var __ = http;
        await client.RefreshAsync();

        _time.SetUtcNow(NextUpdate.AddHours(1));
        _respond = _ => throw new HttpRequestException("offline");
        Assert.Equal(CozyRefresh.Failed, await client.RefreshAsync());
        Assert.Equal(4, client.Prices?.Items.Count);
        Assert.Equal(_time.GetUtcNow() + CozyMarketsClient.RetryAfterFailure, client.NextCheckAt);
    }

    [Fact]
    public async Task Each_world_has_its_own_prices()
    {
        _respond = req => Ok(req.RequestUri!.Query.Contains("windia") ? "windia" : "zenith");
        var (client, handler, http) = Make();
        using var _ = http;
        Assert.Equal(CozyWorlds.Zenith, client.World); // the default: where we play
        await client.RefreshAsync();

        client.SetWorld("Windia");
        Assert.Equal("windia", _settings.World);
        Assert.Equal(1, _saves);
        Assert.Null(client.Prices); // none of Windia's here yet
        Assert.Equal(CozyRefresh.Fetched, await client.RefreshAsync());
        Assert.EndsWith("world=windia", handler.Requests[^1].RequestUri!.Query);
        Assert.Equal("Cozy Markets (Windia)", client.Prices!.ToFmPrices().First().Source);

        // Back to Zenith: its copy is still here, nothing to ask.
        client.SetWorld(CozyWorlds.Zenith);
        Assert.Equal("zenith", client.Prices?.World);
        Assert.Equal(CozyRefresh.NotNeeded, await client.RefreshAsync());
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task Another_worlds_answer_is_not_taken_for_this_one()
    {
        _respond = _ => Ok("windia");
        var (client, _, http) = Make();
        using var __ = http;

        Assert.Equal(CozyRefresh.Failed, await client.RefreshAsync());
        Assert.Null(client.Prices);
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("zenith ")]
    [InlineData(null)]
    public void Unknown_worlds_become_zenith(string? world)
    {
        Assert.Equal("zenith", CozyWorlds.Normalize(world));
        Assert.Equal("Zenith", CozyWorlds.NameOf(world));
    }

    [Fact]
    public async Task Something_that_is_not_a_cozy_key_is_never_sent()
    {
        _key = "Bearer abc\r\nX-Evil: 1";
        var (client, handler, http) = Make();
        using var _ = http;

        Assert.Equal(CozyRefresh.Unavailable, await client.RefreshAsync());
        Assert.Equal(CozyMarketsStatus.KeyRefused, client.Status);
        Assert.Equal(0, handler.Count);
        Assert.True(CozyMarketsClient.LooksLikeKey(Key));
        Assert.False(CozyMarketsClient.LooksLikeKey("cozy_"));
    }

    [Fact]
    public void ReplaceAll_swaps_in_another_worlds_prices()
    {
        var prices = new FreeMarketPrices(time: _time);
        prices.Add([new FmPrice(1, 100, "Cozy Markets (Zenith)", Updated), new FmPrice(2, 200, "Cozy Markets (Zenith)", Updated)]);

        prices.ReplaceAll([new FmPrice(2, 250, "Cozy Markets (Windia)", Updated.AddHours(-6))]);

        Assert.Equal(1, prices.Count);
        Assert.Null(prices.Get(1));
        Assert.Equal(250, prices.Get(2)?.Price); // older than the one it replaces, but from the world now chosen
        prices.ReplaceAll([]);
        Assert.Equal(0, prices.Count);
    }
}
