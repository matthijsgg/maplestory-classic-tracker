using System.Net;
using MapleTracker.Core.MeowDb;
using MapleTracker.Core.Network;
using MapleTracker.Core.Settings;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

public sealed class MeowDbClientTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mct-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private MeowDbClient Create(MeowDbSettings settings, FakeHandler handler, Action<MeowDbSettings>? save = null) =>
        new(settings,
            new GatedHttpClient(handler),
            new PageCache(Path.Combine(_dir, "cache"), CacheMaxAge.Default, _time),
            _time,
            save);

    private static MeowDbSettings Approved(bool enabled = true) => new()
    {
        PermissionGranted = true,
        Contact = "contact@example.org",
        Enabled = enabled,
    };

    [Fact]
    public async Task Default_settings_are_off_and_never_touch_the_network()
    {
        var handler = new FakeHandler();
        var client = Create(new MeowDbSettings(), handler);

        var lookup = await client.GetMonsterAsync("54");

        Assert.Equal(MeowDbStatus.NotApproved, client.Status);
        Assert.Equal(MeowDbLookupResult.Unavailable, lookup.Result);
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task Toggle_cannot_be_switched_on_before_permission_is_confirmed()
    {
        var handler = new FakeHandler();
        var client = Create(new MeowDbSettings(), handler);

        Assert.False(client.TrySetEnabled(true));
        Assert.Equal(MeowDbStatus.NotApproved, client.Status);

        await client.GetItemAsync("270");
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task Hand_edited_enabled_flag_without_permission_still_does_nothing()
    {
        var handler = new FakeHandler();
        var client = Create(new MeowDbSettings { Enabled = true }, handler);

        await client.GetItemAsync("270");

        Assert.Equal(MeowDbStatus.NotApproved, client.Status);
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public void Confirming_permission_does_not_switch_lookups_on_by_itself()
    {
        var client = Create(new MeowDbSettings(), new FakeHandler());

        client.ConfirmPermission("contact@example.org");

        Assert.Equal(MeowDbStatus.Off, client.Status);
        Assert.True(client.TrySetEnabled(true));
        Assert.Equal(MeowDbStatus.On, client.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an email")]
    [InlineData("me@localhost")]
    [InlineData("a@b.c; evil")]
    public async Task Lookups_need_a_valid_contact_email(string contact)
    {
        var handler = new FakeHandler();
        var client = Create(new MeowDbSettings(), handler);

        client.ConfirmPermission(contact);

        Assert.Equal(MeowDbStatus.MissingContactDetails, client.Status);
        Assert.False(client.TrySetEnabled(true));
        await client.GetMonsterAsync("54");
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task When_on_fetches_the_right_page_with_the_required_user_agent()
    {
        var handler = new FakeHandler();
        var client = Create(Approved(), handler);

        var lookup = await client.GetMonsterAsync("54");

        Assert.Equal(MeowDbLookupResult.Fetched, lookup.Result);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(new Uri("https://meowdb.com/msclassic/monsters/54"), request.RequestUri);
        Assert.Equal(
            "maplestory-classic-tracker/0.1.0 (+https://github.com/matthijsgg/maplestory-classic-tracker; contact@example.org)",
            string.Join(" ", request.Headers.GetValues("User-Agent")));
    }

    [Fact]
    public async Task Cached_pages_are_not_requested_again()
    {
        var handler = new FakeHandler();
        var client = Create(Approved(), handler);

        await client.GetMapAsync("010001000");
        var second = await client.GetMapAsync("010001000");

        Assert.Equal(MeowDbLookupResult.FromCache, second.Result);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task Cached_pages_still_work_when_switched_off()
    {
        var handler = new FakeHandler();
        var settings = Approved();
        var client = Create(settings, handler);
        await client.GetItemAsync("270");

        client.TrySetEnabled(false);
        _time.Advance(TimeSpan.FromDays(100)); // cache is now stale
        var lookup = await client.GetItemAsync("270");

        Assert.Equal(MeowDbLookupResult.StaleFromCache, lookup.Result);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task Item_pages_are_kept_90_days_and_monster_pages_7()
    {
        var handler = new FakeHandler();
        var client = Create(Approved(), handler);
        await client.GetItemAsync("270");
        _time.Advance(TimeSpan.FromSeconds(10));
        await client.GetMonsterAsync("54");
        Assert.Equal(2, handler.Count);

        _time.Advance(TimeSpan.FromDays(8));
        Assert.Equal(MeowDbLookupResult.FromCache, (await client.GetItemAsync("270")).Result);
        Assert.Equal(2, handler.Count);

        var monster = client.GetMonsterAsync("54");
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(MeowDbLookupResult.Fetched, (await monster.WaitAsync(TimeSpan.FromSeconds(5))).Result);
        Assert.Equal(3, handler.Count);

        _time.Advance(TimeSpan.FromDays(83)); // item page is now 91 days old
        var item = client.GetItemAsync("270");
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(MeowDbLookupResult.Fetched, (await item.WaitAsync(TimeSpan.FromSeconds(5))).Result);
        Assert.Equal(4, handler.Count);
    }

    [Fact]
    public async Task Refresh_fetches_nothing_by_itself_and_refetches_on_next_lookup()
    {
        var handler = new FakeHandler();
        var client = Create(Approved(), handler);
        await client.GetItemAsync("270");

        _time.Advance(TimeSpan.FromMinutes(1));
        client.RefreshCachedPages();
        await Task.Delay(100);
        Assert.Equal(1, handler.Count);

        Assert.Equal(MeowDbLookupResult.Fetched, (await client.GetItemAsync("270")).Result);
        Assert.Equal(2, handler.Count);
        Assert.Equal(MeowDbLookupResult.FromCache, (await client.GetItemAsync("270")).Result);
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task Refreshed_pages_are_still_used_while_switched_off()
    {
        var handler = new FakeHandler();
        var client = Create(Approved(), handler);
        await client.GetItemAsync("270");

        client.TrySetEnabled(false);
        _time.Advance(TimeSpan.FromMinutes(1));
        client.RefreshCachedPages();
        var lookup = await client.GetItemAsync("270");

        Assert.Equal(MeowDbLookupResult.StaleFromCache, lookup.Result);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task Requests_are_at_least_ten_seconds_apart()
    {
        var handler = new FakeHandler();
        var client = Create(Approved(), handler);

        await client.GetMonsterAsync("1");
        var second = client.GetMonsterAsync("2");

        await Task.Delay(100);
        Assert.Equal(1, handler.Count);

        _time.Advance(TimeSpan.FromSeconds(9));
        await Task.Delay(100);
        Assert.Equal(1, handler.Count);

        _time.Advance(TimeSpan.FromSeconds(1));
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, handler.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Stops_completely_after_429_or_403_until_cleared(HttpStatusCode code)
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(code));
        MeowDbSettings? saved = null;
        var client = Create(Approved(), handler, s => saved = s);

        await client.GetMonsterAsync("1");
        _time.Advance(TimeSpan.FromMinutes(5));
        var after = await client.GetMonsterAsync("2");

        Assert.Equal(MeowDbStatus.Blocked, client.Status);
        Assert.Equal(MeowDbLookupResult.Unavailable, after.Result);
        Assert.Equal(1, handler.Count);
        Assert.Equal((int)code, saved?.BlockedStatusCode);
    }

    [Theory]
    [InlineData(MeowDbPageKind.Monster, "../secrets")]
    [InlineData(MeowDbPageKind.Item, "270?cachebust=1")]
    [InlineData(MeowDbPageKind.Map, "1000")]
    public void Rejects_invalid_ids(MeowDbPageKind kind, string id)
    {
        Assert.Throws<ArgumentException>(() => MeowDbClient.PageUri(kind, id));
    }

    [Fact]
    public void Settings_round_trip_and_default_to_off()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        Assert.Equal(MeowDbStatus.NotApproved, MeowDbStatusRules.Evaluate(store.Load().MeowDb));

        var settings = new AppSettings { MeowDb = Approved() };
        store.Save(settings);

        Assert.Equal(MeowDbStatus.On, MeowDbStatusRules.Evaluate(store.Load().MeowDb));
    }
}
