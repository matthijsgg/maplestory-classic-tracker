using MapleTracker.Core.GameData;
using MapleTracker.Core.Network;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;
using static MapleTracker.Core.Tests.Snapshots;

namespace MapleTracker.Core.Tests;

/// <summary>Free Market prices next to NPC prices, chosen per category (docs/MAPLESTORY-IO-PLAN.md, 10a and 10b).</summary>
public sealed class ItemValuationTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(T0);
    private readonly GatedHttpClient _http = new(new FakeHandler());
    private readonly ProfitSettings _profit = new();
    private readonly PriceBook _prices;

    private static GameItem Item(int id, string name, string category, string group = "Other", string sub = "Other") =>
        new(id, name, category, group, sub, false);

    public ItemValuationTests()
    {
        var client = new GameDataClient(new GameDataSettings { Enabled = false }, _http, Path.GetTempPath());
        var store = GameDataStore.For(client, "1.2", [],
        [
            Item(1302000, "Sword", "Equip", "One-Handed Weapon", "One-Handed Sword"),
            Item(2040000, "Scroll for Helmet for DEF", "Use", "Armor Scroll", "Helmet"),
            Item(2000000, "Red Potion", "Use", "Consumable", "Potion"),
            Item(2060000, "Arrow for Bow", "Use", "Projectile", "Arrow"),
            Item(4000001, "Snail Shell", "Etc", "Other", "Monster Drop"),
            Item(3010000, "The Relaxer", "Setup", "Other", "Chair"),
        ], []);
        _prices = new PriceBook
        {
            GameData = store,
            FreeMarket = new FreeMarketPrices(() => TimeSpan.FromDays(_profit.FmMaxAgeDays), _time),
        };
    }

    public void Dispose() => _http.Dispose();

    [Fact]
    public void Categories_come_from_the_game_data_and_unknown_items_have_none()
    {
        Assert.Equal(ValueCategory.Equip, _prices.CategoryOf("Sword"));
        Assert.Equal(ValueCategory.Scrolls, _prices.CategoryOf("Scroll for Helmet for DEF"));
        Assert.Equal(ValueCategory.PotionsAndFood, _prices.CategoryOf("Red Potion"));
        Assert.Equal(ValueCategory.OtherUse, _prices.CategoryOf("Arrow for Bow"));
        Assert.Equal(ValueCategory.Etc, _prices.CategoryOf("Snail Shell"));
        Assert.Equal(ValueCategory.Setup, _prices.CategoryOf("The Relaxer"));
        Assert.Null(_prices.CategoryOf("Mystery"));
    }

    [Fact]
    public void Defaults_are_best_for_equipment_and_scrolls_and_npc_for_the_rest()
    {
        Assert.Equal(ValueChoice.Best, _profit.Choice(ValueCategory.Equip));
        Assert.Equal(ValueChoice.Best, _profit.Choice(ValueCategory.Scrolls));
        foreach (var c in new[] { ValueCategory.PotionsAndFood, ValueCategory.OtherUse, ValueCategory.Etc, ValueCategory.Setup })
            Assert.Equal(ValueChoice.Npc, _profit.Choice(c));
    }

    [Fact]
    public void The_value_follows_the_choice()
    {
        Assert.Equal(new ItemValue(100, false), ItemValuation.Value(100, 900, ValueChoice.Npc));
        Assert.Equal(new ItemValue(900, false), ItemValuation.Value(100, 900, ValueChoice.FreeMarket));
        Assert.Equal(new ItemValue(100, true), ItemValuation.Value(100, null, ValueChoice.FreeMarket));
        Assert.Equal(new ItemValue(900, false), ItemValuation.Value(100, 900, ValueChoice.Best));
        Assert.Equal(new ItemValue(100, false), ItemValuation.Value(100, 50, ValueChoice.Best));
        Assert.Equal(new ItemValue(900, false), ItemValuation.Value(null, 900, ValueChoice.Best));
    }

    [Fact]
    public void Online_fm_prices_age_out_and_a_typed_one_wins()
    {
        _prices.FreeMarket!.Add([new FmPrice(1302000, 12_000, "maplefm.gg", T0.AddDays(-2))]);
        Assert.Equal(12_000, _prices.Get("Sword")!.FreeMarketPrice);
        Assert.Equal("maplefm.gg · 2 days ago", _prices.FreeMarketNote("Sword", T0));

        _prices.FreeMarket.Add([new FmPrice(1302000, 9_000, "older", T0.AddDays(-5))]); // older: ignored
        Assert.Equal(12_000, _prices.Get("Sword")!.FreeMarketPrice);

        _time.Advance(TimeSpan.FromDays(13));
        Assert.Null(_prices.Get("Sword")?.FreeMarketPrice); // 15 days old

        _prices.Set(new ItemPrice("Sword", null, null, 20_000, PriceSource.Manual));
        Assert.Equal(20_000, _prices.Get("Sword")!.FreeMarketPrice);
        Assert.Equal("typed in", _prices.FreeMarketNote("Sword", _time.GetUtcNow()));
    }

    [Fact]
    public void Profit_counts_each_drop_by_its_category()
    {
        _prices.Set(new ItemPrice("Sword", 100, null, 5_000, PriceSource.Manual));      // Equip: Best → FM
        _prices.Set(new ItemPrice("Snail Shell", 1, null, 50, PriceSource.Manual));     // Etc: NPC
        _prices.Set(new ItemPrice("Arrow for Bow", 2, null, null, PriceSource.Manual)); // Other use: NPC
        var s = new TrackerSession(_prices, time: _time, profit: _profit);
        s.FeedPickupLog(["Sword (+1) earned (Equip)", "Snail Shell (+10) earned (Etc)", "Arrow for Bow (+100) earned (Use)"]);

        var p = s.Snapshot().Profit;
        Assert.Equal(5_000 + 10 + 200, p.DropsValue);
        Assert.Equal(5_210, p.Profit);
        Assert.Equal(100 + 10 + 200, p.DropsNpcValue);
        Assert.Equal(0, p.AtNpcForLackOfFm);

        _profit.ValueBy[ValueCategory.OtherUse] = ValueChoice.FreeMarket; // no FM price: NPC, and said so
        _profit.ValueBy[ValueCategory.Etc] = ValueChoice.FreeMarket;
        p = s.Snapshot().Profit;
        Assert.Equal(5_000 + 500 + 200, p.DropsValue);
        Assert.Equal(1, p.AtNpcForLackOfFm);

        var line = s.Snapshot().ByMap!.Single();
        Assert.Equal(5_700, line.ItemsValue);
    }

    [Fact]
    public void The_map_list_uses_the_value_saved_and_npc_for_older_lines()
    {
        SessionRecord Session(SessionMapRecord line) => new() { Started = T0.AddHours(-2), Ended = T0.AddHours(-1), PlayMinutes = 60, ByMap = [line] };
        var saved = new SessionMapRecord { Map = "Ant Tunnel I", PlayMinutes = 60, ItemsNpcValue = 100, ItemsValue = 900 };
        var older = new SessionMapRecord { Map = "Ant Tunnel I", PlayMinutes = 60, ItemsNpcValue = 100 };
        double Rate(SessionMapRecord l) => MapTierList.Build([Session(l)], null, new MapTierQuery(Mesos: true, MesosWithItems: true), T0).Ranked.Single().Rate;
        Assert.Equal(900, Rate(saved), 3);
        Assert.Equal(100, Rate(older), 3);
    }

    [Fact]
    public void Choices_are_saved_with_the_settings()
    {
        var path = Path.Combine(Path.GetTempPath(), "mt-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new SettingsStore(path);
            var settings = new AppSettings();
            settings.Profit.ValueBy[ValueCategory.Etc] = ValueChoice.Best;
            settings.Profit.LeaveOutConsumables = true;
            store.Save(settings);
            Assert.Contains("\"Etc\": \"Best\"", File.ReadAllText(path));
            var back = store.Load().Profit;
            Assert.Equal(ValueChoice.Best, back.Choice(ValueCategory.Etc));
            Assert.Equal(ValueChoice.Best, back.Choice(ValueCategory.Equip)); // default
            Assert.True(back.LeaveOutConsumables);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_session_picture_credits_the_sources_it_uses_and_no_others()
    {
        string? Credit(string item, bool icon, bool drops = true) => Sharing.SessionPictureContent.From(
            new Sharing.PictureSession(new Tracking.SessionRecord { PlayMinutes = 10, Drops = new() { [item] = 2 } }),
            new Sharing.PictureItems(_prices, _profit, _ => icon ? new Sharing.IconSize(30, 30) : null),
            new SessionPictureSettings { Drops = drops }, TimeZoneInfo.Utc).Credit;

        _prices.FreeMarket!.Add([new FmPrice(1302000, 90_000, "Cozy Markets (Zenith)", _time.GetUtcNow()),
            new FmPrice(4000001, 90_000, "Cozy Markets (Zenith)", _time.GetUtcNow())]);
        Assert.Equal("Game data: maplestory.io · Prices from Cozy Markets", Credit("Sword", icon: true));
        Assert.Equal("Prices from Cozy Markets", Credit("Sword", icon: false));
        Assert.Equal("Game data: maplestory.io", Credit("Snail Shell", icon: true)); // valued at NPC: its FM price isn't used
        Assert.Null(Credit("Sword", icon: true, drops: false)); // neither drops nor profit on it

        _prices.Set(new ItemPrice("Sword", null, null, 80_000, PriceSource.Manual));
        Assert.Null(Credit("Sword", icon: false)); // typed in by the player
    }
}
