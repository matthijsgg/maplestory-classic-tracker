using System.Text;
using System.Text.Json;
using MapleTracker.Core.Display;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Party;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Sharing;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Tests;

/// <summary>What a shared session picture says, that everything on it fits, and that nothing private is on it.</summary>
public class SessionPictureTests
{
    private static readonly SessionPictureSettings Default = new();

    private static PriceBook Prices()
    {
        var book = new PriceBook();
        book.Set(new ItemPrice("Blue Mushroom Cap", 45, null, null, PriceSource.Manual));
        book.Set(new ItemPrice("Horny Mushroom Cap", 30, null, null, PriceSource.Manual));
        book.Set(new ItemPrice("Work Gloves", 5_000, null, null, PriceSource.Manual));
        book.Set(new ItemPrice("Red Potion", 25, 50, null, PriceSource.Manual));
        return book;
    }

    private static PictureItems Items(PriceBook? prices = null, ProfitSettings? profit = null, Func<string, IconSize?>? icon = null,
        Func<string, PictureCharacter?>? character = null, MapScene? scene = null) =>
        new(prices ?? Prices(), profit ?? new ProfitSettings(), icon ?? (_ => new IconSize(32, 30)), character, scene is null ? null : _ => scene);

    private const string CharacterId = "0f3c9a2e5b7d4e1f8a6b2c4d9e0f1a2b";

    /// <summary>The session's character, with a picture of this size (null: none yet) and a made-up name.</summary>
    private static Func<string, PictureCharacter?> Character(IconSize? picture, string? name = "Testname") =>
        id => id == CharacterId ? new PictureCharacter(id, picture, name) : null;

    private static SessionMapRecord Map(string name, int? level, double minutes, long exp = 0) =>
        new() { Map = name, Level = level, PlayMinutes = minutes, ExpGained = exp };

    private static SessionRecord Session() => new()
    {
        Started = new DateTimeOffset(2026, 12, 20, 23, 17, 42, TimeSpan.Zero), Ended = new DateTimeOffset(2026, 12, 21, 0, 46, 9, TimeSpan.Zero),
        PlayMinutes = 84.3, Map = "Victoria Road: Henesys", ExpGained = 1_734_210, ExpPerHour = 1_234_314, LevelUps = 1, Level = 32,
        MesosPickedUp = 412_300, Profit = 512_440,
        Drops = new() { ["Horny Mushroom Cap"] = 412, ["Blue Mushroom Cap"] = 187, ["Work Gloves"] = 1 },
        Kills = new SessionKills { Seen = 1_790, EstimatedMissed = 24 },
        ByMap = [Map("Dungeon: Ant Tunnel II", 31, 50, 80_000), Map("Dungeon: Ant Tunnel II", 32, 20, 30_000), Map("Victoria Road: Henesys", 32, 8),
            Map("Dungeon: Ant Tunnel I", 32, 6, 12_000), Map("Dungeon: Ant Tunnel III", 32, 3, 1_000), Map("Dungeon: Sleepywood", 32, 0.3)],
    };

    private static SessionParty Party(int used = 500, bool gain = true) => new()
    {
        Members = 3, Kills = 500, Used = used, ReadPercent = 97.4, ShareExp = 79_400, BonusExp = new(20_000, 20_000), DamageExp = new(16_000, 16_800),
        YourDamagePercent = new(40, 42), SoloExp = new(80_000, 84_000), GainPercent = gain ? new(18.3, 24.3) : null, MarginKnown = true,
    };

    private static SessionPictureContent Content(SessionRecord r, SessionPictureSettings? show = null, PictureItems? items = null, bool running = false) =>
        SessionPictureContent.From(new PictureSession(r, running), items ?? Items(), show ?? Default, TimeZoneInfo.Utc);

    private static string Figures(SessionPictureContent c) => string.Join("; ", c.Figures.Select(f => $"{f.Label}={f.Value}"));

    private static IEnumerable<string> Heroes(SessionPictureContent c) => c.Heroes.Select(h => $"{h.Label}={h.Value}" + (h.Side is { } side ? $" {side}" : ""));

    /// <summary>Everything that can be read on the picture.</summary>
    private static string AllText(SessionPictureContent c) =>
        string.Join("\n", SessionPictureLayout.Build(c, Narrow).Elements.OfType<PictureText>().Select(t => t.Text));

    private static double Narrow(string text, double size, bool bold) => text.Length * size * 0.3;

    // ── What it says ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Shows_the_time_played_the_level_the_maps_and_figures()
    {
        var c = Content(Session());
        Assert.Equal(["Played=1h 24m", "Level=31 → 32 +109%"], Heroes(c));
        // By the EXP gained there, not the time: Henesys, played longer than two of them, gave none. Only three.
        Assert.Equal(["Ant Tunnel II: 110K EXP", "Ant Tunnel I: 12,000 EXP", "Ant Tunnel III: 1,000 EXP"], c.Maps.Select(m => $"{m.Name}: {m.Exp}"));
        Assert.DoesNotContain("Dungeon", AllText(c)); // no region
        Assert.Empty(c.Facts);
        Assert.Equal("EXP/h=1.23M; Profit=512.4K; EXP=1.73M; Mesos picked up=412.3K; Kills=1,814", Figures(c));
        Assert.All(c.Figures, f => Assert.Empty(f.Notes));
        Assert.Null(c.Party);
    }

    [Fact]
    public void A_long_map_name_goes_on_two_lines_rather_than_being_cut_off()
    {
        var r = Session() with { ByMap = [Map("Victoria Road: Tree Dungeon, Forest Up North IX", 32, 60, 5_000)] };
        var texts = SessionPictureLayout.Build(Content(r), (t, s, _) => t.Length * s * 0.55).Elements.OfType<PictureText>().Select(t => t.Text).ToList();
        Assert.Contains("Tree Dungeon, Forest Up", texts);
        Assert.Contains("North IX", texts);
        Assert.DoesNotContain(texts, t => t.Contains('…'));
    }

    [Fact]
    public void Exp_worked_out_from_the_percentage_keeps_its_sign_everywhere()
    {
        var c = Content(Session() with { ExpApproximate = true });
        Assert.Equal(["≈ 1.23M", "≈ 1.73M"], c.Figures.Where(f => f.Id == "exp").Select(f => f.Value));
    }

    [Fact]
    public void Kills_that_may_be_more_say_at_least()
    {
        var c = Content(Session() with { Kills = new SessionKills { Seen = 900, MissedUnknown = true } });
        Assert.Equal(["at least"], c.Figures.Single(f => f.Id == "kills").Notes);
    }

    [Fact]
    public void Kills_are_your_own_as_in_the_kills_panel()
    {
        var c = Content(Session() with { Kills = new SessionKills { Seen = 100, EstimatedMissed = 10, PartnerKills = 40 } });
        Assert.Contains("Kills=66; Party kills=44", Figures(c));
        Assert.DoesNotContain("Party", Figures(Content(Session() with { Kills = new SessionKills { Seen = 100, PartnerKills = 40 } },
            new SessionPictureSettings { Party = false })));
    }

    [Fact]
    public void Nothing_unknown_is_shown_as_zero()
    {
        var c = Content(new SessionRecord { PlayMinutes = 12, Drops = new(), Kills = new SessionKills() });
        Assert.Equal(["Played=12m 00s"], Heroes(c));
        Assert.Empty(c.Figures);
        Assert.Null(c.Drops);
        Assert.Empty(c.Maps);
        Assert.Equal("MapleTracker", AllText(c).Split('\n')[1]);
    }

    [Fact]
    public void Exp_isnt_shown_while_the_level_it_needs_isnt_known()
    {
        var c = SessionPictureContent.From(new PictureSession(Session(), Running: true, ExpUnknown: true), Items(), Default, TimeZoneInfo.Utc);
        Assert.DoesNotContain("EXP", Figures(c));
        Assert.All(c.Maps, m => Assert.Null(m.Exp));
        Assert.Equal(["Played=1h 24m", "Level=31 → 32"], Heroes(c)); // nor the share of a level
    }

    [Fact]
    public void A_very_short_session_has_no_rate()
    {
        Assert.StartsWith("EXP=4,210; Profit", Figures(Content(Session() with { PlayMinutes = 1.3, ExpGained = 4_210, ExpPerHour = 194_000 })));
        Assert.StartsWith("EXP/h", Figures(Content(Session() with { PlayMinutes = 5 })));
    }

    [Theory]
    [InlineData(1, 32, 31, "Level=31 → 32")]
    [InlineData(0, 32, 32, "Level=32")]
    [InlineData(2, 32, 28, "Level=32 2 level-ups")] // played at 28 too: the level was corrected on the way
    [InlineData(1, null, null, "Level=1 level-up")]
    public void A_level_range_only_when_it_is_sure(int ups, int? level, int? played, string expected) =>
        Assert.Equal(expected, Heroes(Content(Session() with { LevelUps = ups, Level = level, ByMap = [Map("Ant Tunnel II", played, 80)] })).Last());

    [Fact]
    public void The_share_of_a_level_is_each_maps_exp_against_what_its_level_needs()
    {
        // Level 31 needs 108,480; at 32 the session kept 200,000 as what was needed.
        var r = Session() with { ByMap = [Map("Ant Tunnel II", 31, 30, 54_240), Map("Ant Tunnel II", 32, 30, 5_000) with { ExpRequirement = 200_000 }] };
        Assert.Equal(52.5, SessionPictureContent.Progress(new PictureSession(r))!.Value, 6);
        Assert.Equal("Level=31 → 32 +53%", Heroes(Content(r)).Last());
        Assert.Equal("Level=31 → 32 +4.6%", Heroes(Content(r with { ByMap = [Map("Ant Tunnel II", 31, 30, 5_000)] })).Last());

        // A part whose level isn't known: no share rather than a wrong one.
        Assert.Null(SessionPictureContent.Progress(new PictureSession(r with { ByMap = [.. r.ByMap!, Map("Henesys", null, 5, 100)] })));
        Assert.Null(SessionPictureContent.Progress(new PictureSession(r with { ByMap = null })));
        Assert.Null(SessionPictureContent.Progress(new PictureSession(r, ExpUnknown: true)));
    }

    [Fact]
    public void An_old_line_without_the_newer_fields()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """{"started":"2026-11-02T20:00:00+01:00","ended":"2026-11-02T20:42:00+01:00","playMinutes":42.1,"map":"Dungeon: Ant Tunnel II","expGained":210000,"expPerHour":299287,"mesosPickedUp":30210,"profit":41000,"drops":{"Ho?ny Mush":2,"Blue Mushroom Cap":30}}""");
            var c = Content(Assert.Single(new SessionHistory(file).Read().Sessions));
            Assert.Equal(new PictureMap("Ant Tunnel II", null), Assert.Single(c.Maps)); // where its EXP came from isn't known
            Assert.Equal(["Played=42m 06s"], Heroes(c));
            Assert.Equal("EXP/h=299.3K; Profit=41,000; EXP=210K; Mesos picked up=30,210", Figures(c));
            Assert.Equal("Blue Mushroom Cap", Assert.Single(c.Drops!.Items).Item);
            Assert.Null(c.Drops.More); // the unidentified ones aren't mentioned
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void A_loss_is_a_loss() => Assert.Contains("Profit=−9.88B", Figures(Content(Session() with { Profit = -9_876_543_210 })));

    // ── Drops and prices ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Best_drops_come_first_with_how_many_as_the_hud_shows_it()
    {
        var c = Content(Session() with { Drops = new() { ["Horny Mushroom Cap"] = 412, ["Blue Mushroom Cap"] = 1_204, ["Work Gloves"] = 1 } }).Drops!;
        Assert.Equal(("Best drops", null), (c.Title, c.More));
        // Worth 12,360, 54,180 and 5,000: ranked by it, but no value is written.
        Assert.Equal(["Blue Mushroom Cap: 1.2Kx", "Horny Mushroom Cap: 412x", "Work Gloves: "], c.Items.Select(d => $"{d.Item}: {d.Count}"));
    }

    [Fact]
    public void Without_a_price_they_are_just_drops_and_profit_says_nothing_of_it()
    {
        var c = Content(Session() with { PotionsUsed = new() { ["Orange Potion"] = 9 } }, items: Items(new PriceBook()));
        Assert.Equal("Drops", c.Drops!.Title);
        Assert.Equal(["412x", "187x", null], c.Drops.Items.Select(d => d.Count));
        Assert.Empty(c.Figures.Single(f => f.Id == "profit").Notes);
    }

    [Fact]
    public void At_most_fourteen_drops_and_the_rest_counted()
    {
        var drops = Enumerable.Range(1, 20).ToDictionary(i => $"Item {i}", i => (long)i);
        var c = Content(Session() with { Drops = drops, Unidentified = new() { ["Wor? Glo"] = 3 } }).Drops!;
        Assert.Equal(Enumerable.Range(7, 14).Reverse().Select(i => $"Item {i}"), c.Items.Select(d => d.Item));
        Assert.Equal("+ 6 more items", c.More); // the unidentified ones aren't mentioned
    }

    [Fact]
    public void Potions_left_out_of_profit_are_no_best_drop()
    {
        var catalog = new PriceBook { Consumables = new ConsumableCatalog() };
        catalog.Consumables.Import([new ConsumableCsvRow(2, "Red Potion", ConsumableKind.Potion, null, null, [], null)]);
        var r = Session() with { Drops = new() { ["Red Potion"] = 100, ["Work Gloves"] = 1 } };
        Assert.Equal(2, Content(r, items: Items(catalog)).Drops!.Items.Count);
        var left = Content(r, items: Items(catalog, new ProfitSettings { LeaveOutConsumables = true }));
        Assert.Equal("Work Gloves", Assert.Single(left.Drops!.Items).Item);
        Assert.Empty(left.Figures.Single(f => f.Id == "profit").Notes);
    }

    // ── Party ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_party_is_written_as_the_history_page_does()
    {
        var c = Content(Session() with { Party = Party() });
        Assert.Equal(["up to 3 together", "party gave you ≈+21% (±3%)"], c.Party);
        var history = string.Join("\n", PartyText.Saved(Party(), v => DisplayText.Compact(v)));
        Assert.All(c.Party!, part => Assert.Contains(part, history));

        Assert.Equal("figures from 460 of 500 party kills", Content(Session() with { Party = Party(460) }).Party![^1]);
        Assert.Equal(["up to 3 together"], Content(Session() with { Party = Party(gain: false) }).Party);
        Assert.Null(Content(Session() with { Party = new SessionParty { Members = 3, Kills = 40, Problem = PartyProblem.MemberLevel } }).Party);
        Assert.Null(Content(Session() with { Party = Party() }, new SessionPictureSettings { Party = false }).Party);
    }

    [Fact]
    public void A_wide_party_gain_stays_a_range() =>
        Assert.Contains("party gave you −19 to +6%", Content(Session() with { Party = Party() with { GainPercent = new(-18.4, 5.9) } }).Party!);

    // ── Choices ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Each_check_box_leaves_its_part_out()
    {
        var r = Session() with { Party = Party() };
        var none = Content(r, new SessionPictureSettings { Map = false, Profit = false, Mesos = false, Drops = false, Party = false });
        Assert.Equal((0, null, null), (none.Maps.Count, none.Drops, none.Party));
        Assert.Equal("EXP/h=1.23M; EXP=1.73M; Kills=1,814", Figures(none));
        Assert.DoesNotContain("Ant Tunnel", AllText(none));

        var has = SessionPictureContent.Available(new PictureSession(Session()), Items());
        Assert.Equal((true, true, true, true, false, true), (has.Map, has.Profit, has.Mesos, has.Drops, has.Party, has.Date));
    }

    [Fact]
    public void The_character_shows_its_picture_and_its_name_only_when_ticked()
    {
        var r = Session() with { Character = CharacterId };
        var items = Items(character: Character(new IconSize(31, 45)));
        var usual = Content(r, items: items);
        Assert.Equal(CharacterId, usual.Character?.Id);
        Assert.DoesNotContain("Testname", AllText(usual)); // the name is off at first

        var named = Content(r, new SessionPictureSettings { CharacterName = true }, items);
        Assert.Equal(["Testname"], named.Facts);

        var without = Content(r, new SessionPictureSettings { Character = false, CharacterName = true }, items);
        Assert.Null(without.Character);
        Assert.Equal("Testname", without.Facts[0]); // the name doesn't need the picture
    }

    [Fact]
    public void Without_a_picture_or_a_known_character_there_is_no_character()
    {
        var r = Session() with { Character = CharacterId };
        Assert.Null(Content(r, items: Items(character: Character(null))).Character);
        Assert.Null(Content(Session() with { Character = "someone forgotten" }, items: Items(character: Character(new IconSize(31, 45)))).Character);
        Assert.Null(Content(r, items: Items()).Character); // the History page of an app that has no characters

        var has = SessionPictureContent.Available(new PictureSession(r), Items(character: Character(null, name: null)));
        Assert.Equal((false, false), (has.Character, has.CharacterName));
        has = SessionPictureContent.Available(new PictureSession(r), Items(character: Character(new IconSize(31, 45))));
        Assert.Equal((true, true), (has.Character, has.CharacterName));
        has = SessionPictureContent.Available(new PictureSession(Session()), Items(character: Character(new IconSize(31, 45))));
        Assert.Equal((false, false), (has.Character, has.CharacterName));
    }

    /// <summary>The character in a picture of the usual session, and the boxes of the maps and the drops.</summary>
    private static (PictureCharacterImage Character, PicturePlatform? Ledge, PictureRect Maps, PictureRect Drops) Standing(IconSize size, MapScene? scene = null)
    {
        var p = SessionPictureLayout.Build(Content(Session() with { Character = CharacterId }, items: Items(character: Character(size), scene: scene)), Narrow);
        PictureRect BoxOf(string label)
        {
            var text = p.Elements.OfType<PictureText>().Single(t => t.Text == label).Bounds;
            return p.Elements.OfType<PictureBox>().Single(b => b.Outlined && b.Bounds.X <= text.X && b.Bounds.Y <= text.Y && b.Bounds.Right >= text.Right && b.Bounds.Bottom >= text.Bottom).Bounds;
        }
        return (p.Elements.OfType<PictureCharacterImage>().Single(), p.Elements.OfType<PicturePlatform>().SingleOrDefault(), BoxOf("MAPS"), BoxOf("BEST DROPS"));
    }

    [Theory]
    [InlineData(31, 45)]
    [InlineData(60, 90)]
    [InlineData(128, 104)]
    public void The_character_stands_under_the_maps_as_large_as_fits_level_with_the_bottom_of_the_drops(int width, int height)
    {
        var size = new IconSize(width, height);
        var (c, ledge, maps, drops) = Standing(size);
        Assert.Null(ledge); // no scenery: no tiles
        var scale = c.Bounds.Width / width;
        Assert.Equal(Math.Floor(scale), scale);
        Assert.Equal(height * scale, c.Bounds.Height);
        Assert.Equal((Math.Floor(c.Bounds.X), Math.Floor(c.Bounds.Y)), (c.Bounds.X, c.Bounds.Y));
        Assert.True(c.Bounds.Y >= maps.Bottom + 30, "under the maps");
        Assert.True(c.Bounds.X >= 44 && c.Bounds.Right <= maps.Right, "on the left");
        Assert.InRange(drops.Bottom - c.Bounds.Bottom, 0, 1); // at whole pixels
        // As large as fits: once more would reach past the drops, or the column, or 5 times.
        Assert.True(maps.Bottom + 30 + height * (scale + 1) > drops.Bottom || width * (scale + 1) > 360 || scale == 5);
    }

    [Fact]
    public void With_the_maps_tiles_the_character_stands_on_a_ledge_level_with_the_bottom_of_the_drops()
    {
        var (c, ledge, maps, drops) = Standing(new IconSize(31, 45), new MapScene(40, [], MapSceneTests.TestGround));
        Assert.NotNull(ledge);
        Assert.InRange(drops.Bottom - ledge.Bounds.Bottom, 0, 1); // at whole pixels
        Assert.Equal(ledge.Bounds.Y + ledge.Platform.Line * ledge.Scale, c.Bounds.Bottom); // on the line under the grass
        Assert.InRange(c.Bounds.X + c.Bounds.Width / 2 - (ledge.Bounds.X + ledge.Platform.Middle * ledge.Scale), -1, 1);
        Assert.True(ledge.Bounds.X >= 44 && ledge.Bounds.Right <= maps.Right, "on the left");
        Assert.True(c.Bounds.Y >= maps.Bottom + 30, "under the maps");
        Assert.Equal((Math.Floor(ledge.Bounds.X), Math.Floor(ledge.Bounds.Y)), (ledge.Bounds.X, ledge.Bounds.Y));
        Assert.True(ledge.Bounds.Width >= c.Bounds.Width, "wider than the character");
    }

    [Fact]
    public void A_character_too_big_to_be_a_cut_out_isnt_drawn()
    {
        // Too big to be a cut-out: left out rather than drawn over the figures.
        var huge = SessionPictureLayout.Build(Content(Session() with { Character = CharacterId }, items: Items(character: Character(new IconSize(300, 400)))), Narrow);
        Assert.Empty(huge.Elements.OfType<PictureCharacterImage>());
    }

    [Fact]
    public void The_check_boxes_are_kept_and_the_date_is_off_at_first()
    {
        var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName(), "settings.json");
        var store = new SettingsStore(file);
        var settings = store.Load();
        Assert.False(settings.SessionPicture.Date);
        Assert.True(settings.SessionPicture is { Map: true, Profit: true, Mesos: true, Drops: true, Party: true });
        settings.SessionPicture.Drops = false;
        settings.SessionPicture.Date = true;
        store.Save(settings);
        Assert.True(store.Load().SessionPicture is { Drops: false, Date: true, Party: true });
        Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
    }

    // ── Privacy ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void No_clock_time_and_the_date_only_when_asked()
    {
        var r = Session();
        var text = AllText(Content(r));
        Assert.DoesNotMatch(@"\d:\d\d|2026|December|Dec", text);

        var dated = AllText(Content(r, new SessionPictureSettings { Date = true }));
        Assert.Contains("20 December 2026", dated);
        Assert.DoesNotMatch(@"\d:\d\d", dated);
        // The day where the player is.
        var east = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(2), "t", "t");
        Assert.Contains("21 December 2026", SessionPictureContent.From(new PictureSession(r), Items(), new SessionPictureSettings { Date = true }, east).Facts);
    }

    /// <summary>
    /// All a picture is made of is a saved session. A new text field there has to be looked at here first: it may be a name, or something
    /// the player typed.
    /// </summary>
    [Fact]
    public void A_session_holds_no_text_but_maps_items_and_monsters()
    {
        static IEnumerable<string> Texts(Type type, HashSet<Type> seen)
        {
            if (!seen.Add(type)) yield break;
            foreach (var p in type.GetProperties().Where(p => p.GetIndexParameters().Length == 0))
            {
                var types = p.PropertyType.IsGenericType ? p.PropertyType.GetGenericArguments() : [p.PropertyType];
                if (types.Contains(typeof(string))) yield return $"{type.Name}.{p.Name}";
                foreach (var t in types.Where(t => t.Assembly == typeof(SessionRecord).Assembly))
                    foreach (var inner in Texts(t, seen))
                        yield return inner;
            }
        }
        var known = new HashSet<string>
        {
            "SessionRecord.Map", "SessionRecord.Drops", "SessionRecord.Unidentified", "SessionRecord.PotionsUsed", "SessionMapRecord.Map",
            "SessionKills.ExpAmountsByMap", "SessionKills.SoloAmountsByMap", "SessionKills.PartyAmountsByMap",
            "SessionPartyEpisode.Map", "SessionKillLine.Mob", "SessionKillLine.Map",
            "SessionRecord.Character", // an id (characters.json); the name only shows when the player ticks it
            "SessionRecord.GameData", // maplestory.io's build number, "3.1"
        };
        // The stretches for drop rates aren't used (SessionPictureContent never reads DropData).
        var found = Texts(typeof(SessionRecord), [typeof(DropStretch)]).ToList();
        Assert.Contains("SessionRecord.Map", found);
        Assert.Empty(found.Except(known));
    }

    [Fact]
    public void Readings_that_are_no_item_never_show()
    {
        var c = Content(Session() with { Drops = new() { ["Bob?s Mush"] = 5, ["Work Gloves"] = 1 }, Unidentified = new() { ["Alice sa"] = 1 } });
        Assert.DoesNotMatch("Bob|Alice", AllText(c));
        Assert.Equal("Work Gloves", Assert.Single(c.Drops!.Items).Item);
        Assert.Null(c.Drops.More);
    }

    [Fact]
    public void The_running_session_brings_no_names_and_hides_party_figures_the_app_hides()
    {
        var session = new TrackerSession(new PriceBook());
        var summary = new PartySummary
        {
            InParty = true, Members = 3, Kills = 1_000, Unnamed = 0, ReadShare = 0.97, Problem = PartyProblem.MemberLevel, ProblemNow = true,
            Figures = Party().Figures(), // from 500 of the 1,000 kills
        };
        Assert.True(summary.ShowsFigures);
        Assert.NotNull(PictureSession.Now(session.StartedAt, session.Snapshot(), summary).Record.Party);
        var hidden = summary with { Kills = 1_001 };
        Assert.False(hidden.ShowsFigures);
        var now = PictureSession.Now(session.StartedAt, session.Snapshot(), hidden);
        Assert.Null(now.Record.Party);
        Assert.True(now.Running);
        Assert.Null(now.Record.DropData);
    }

    [Fact]
    public void Only_the_picture_stays_in_the_png()
    {
        static byte[] Chunk(string type, string data)
        {
            var bytes = Encoding.ASCII.GetBytes(data);
            return [(byte)(bytes.Length >> 24), (byte)(bytes.Length >> 16), (byte)(bytes.Length >> 8), (byte)bytes.Length, .. Encoding.ASCII.GetBytes(type), .. bytes, 1, 2, 3, 4];
        }
        byte[] start = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var (header, pixels, end) = (Chunk("IHDR", "thirteen byte"), Chunk("IDAT", "pixels"), Chunk("IEND", ""));
        byte[] png = [.. start, .. header, .. Chunk("tEXt", "Author\0Alice"), .. Chunk("tIME", "1234567"), .. Chunk("iTXt", "x"), .. Chunk("eXIf", "PC-of-Alice"),
            .. pixels, .. Chunk("zzZz", "?"), .. pixels, .. end, .. Encoding.ASCII.GetBytes("trailing")];

        Assert.Equal([.. start, .. header, .. pixels, .. pixels, .. end], PngMetadata.Remove(png));
        Assert.Throws<InvalidDataException>(() => PngMetadata.Remove(png[..60]));
        Assert.Throws<InvalidDataException>(() => PngMetadata.Remove([1, 2, 3]));
    }

    // ── Layout ─────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> Cases => new(LayoutCases.Keys);

    private static readonly Dictionary<string, SessionRecord> LayoutCases = new()
    {
        ["usual"] = Session(),
        ["party"] = Session() with { Party = Party(460), ExpApproximate = true, Kills = new SessionKills { Seen = 5_000, PartnerKills = 2_000, MissedUnknown = true } },
        ["party without drops"] = Session() with { Party = Party(), Drops = null },
        ["short"] = Session() with { PlayMinutes = 0.4, LevelUps = 0, Drops = new() { ["Work Gloves"] = 1 } },
        ["long map"] = Session() with { ByMap = [Map("Hidden Street: The Forest of the Extremely Long Map Name East of Henesys Hunting Ground III", 32, 60), Map("Henesys", 32, 9)] },
        ["one endless word"] = Session() with { ByMap = [Map(new string('W', 120), 32, 60)], Drops = new() { [new string('W', 90)] = 1, ["Work Gloves"] = 1, ["Scroll for One-Handed Sword for ATT 60%"] = 1 } },
        ["huge numbers"] = Session() with
        {
            ExpGained = 9_876_543_210, ExpPerHour = 9_876_543_210, ExpApproximate = true, Profit = -9_876_543_210, MesosPickedUp = 9_999_999_999,
            Kills = new SessionKills { Seen = 9_876_543_210 }, Drops = new() { ["Blue Mushroom Cap"] = 9_876_543_210, ["Work Gloves"] = 9_876_543_210, ["Unpriced"] = 9_876_543_210 },
        },
        ["many drops"] = Session() with { Drops = Enumerable.Range(1, 30).ToDictionary(i => $"Some Item With a Longer Name {i}", i => (long)i), Unidentified = new() { ["x"] = 12 } },
        ["two drops"] = Session() with { Drops = new() { ["Work Gloves"] = 1, ["Blue Mushroom Cap"] = 3 } },
        ["no drops"] = Session() with { Drops = null },
        ["only drops"] = new SessionRecord { PlayMinutes = 3, Drops = Session().Drops },
        ["one figure"] = new SessionRecord { PlayMinutes = 3, MesosPickedUp = 12 },
        ["nothing"] = new SessionRecord(),
    };

    /// <summary>With narrow, usual and very wide letters: in the picture, in its box, and never over other text or an icon.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Everything_fits_in_any_font(string name)
    {
        foreach (var perLetter in new[] { 0.35, 0.55, 0.62, 0.8 })
            foreach (var icons in new Func<string, IconSize?>[] { _ => new IconSize(32, 32), _ => null, i => i.Length % 2 == 0 ? new IconSize(41, 20) : null })
            foreach (var character in new IconSize?[] { null, new(31, 45), new(128, 104), new(8, 6) })
            foreach (var scene in new MapScene?[] { null, new(40, [], MapSceneTests.TestGround) })
            {
                double Measure(string t, double size, bool bold) => t.Length * size * (bold ? perLetter * 1.05 : perLetter);
                var show = new SessionPictureSettings { Date = true, CharacterName = true };
                var record = LayoutCases[name] with { Character = CharacterId };
                var p = SessionPictureLayout.Build(Content(record, show, Items(icon: icons, character: Character(character, "Longestname13"), scene: scene)), Measure);
                Assert.Equal(1200, p.Width);
                Assert.InRange(p.Height, 100, 1200);
                Assert.Equal(character is null ? 0 : 1, p.Elements.OfType<PictureCharacterImage>().Count());

                var boxes = p.Elements.OfType<PictureBox>().Where(b => b.Outlined).Select(b => b.Bounds).ToList();
                var marks = p.Elements.Where(e => e is PictureText or PictureIcon or PictureCharacterImage).ToList();
                Assert.All(p.Elements.OfType<PicturePlatform>(), l =>
                {
                    Assert.True(Inside(l.Bounds, new PictureRect(43, 43, 1114, p.Height - 86)), $"{l} is off the picture");
                    Assert.False(boxes.Any(b => Overlap(l.Bounds, b)), $"{l} is over a box");
                });
                foreach (var m in marks)
                {
                    Assert.True(Inside(m.Bounds, new PictureRect(43, 43, 1114, p.Height - 86)), $"{m} is off the picture");
                    Assert.All(boxes.Where(b => Overlap(m.Bounds, b)), b => Assert.True(Inside(m.Bounds, b), $"{m} sticks out of its box"));
                }
                foreach (var t in marks.OfType<PictureText>())
                {
                    Assert.True(t.Bounds.Width >= Measure(t.Text, t.Size, t.Bold) - 0.01, $"{t} is wider than its room");
                    Assert.True(t.Size >= 13, $"{t} is too small to read");
                }
                for (var i = 0; i < marks.Count; i++)
                    for (var j = i + 1; j < marks.Count; j++)
                        if (!IsCountOnIcon(marks[i], marks[j]) && !IsCountOnIcon(marks[j], marks[i]))
                            Assert.False(Overlap(marks[i].Bounds, marks[j].Bounds), $"{marks[i]} is over {marks[j]}");
                for (var i = 0; i < boxes.Count; i++)
                    for (var j = i + 1; j < boxes.Count; j++)
                        Assert.False(Overlap(boxes[i], boxes[j]));
                Assert.All(p.Elements.OfType<PictureCharacterImage>(), c => Assert.False(boxes.Any(b => Overlap(c.Bounds, b)), $"{c} is over a box"));
            }

        // A drop's count is in its icon's corner, as in the HUD.
        static bool IsCountOnIcon(PictureElement a, PictureElement b) => a is PictureText { Outlined: true } && b is PictureIcon;
        static bool Overlap(PictureRect a, PictureRect b) => a.X < b.Right - 0.01 && b.X < a.Right - 0.01 && a.Y < b.Bottom - 0.01 && b.Y < a.Bottom - 0.01;
        static bool Inside(PictureRect a, PictureRect b) => a.X >= b.X - 0.01 && a.Y >= b.Y - 0.01 && a.Right <= b.Right + 0.01 && a.Bottom <= b.Bottom + 0.01;
    }

    [Fact]
    public void Icons_are_drawn_at_whole_pixels_and_steps()
    {
        var sizes = new Dictionary<string, IconSize?> { ["Horny Mushroom Cap"] = new(31, 27), ["Blue Mushroom Cap"] = new(50, 40) };
        var p = SessionPictureLayout.Build(Content(Session(), items: Items(icon: i => sizes.GetValueOrDefault(i))), Narrow);
        var icons = p.Elements.OfType<PictureIcon>().ToDictionary(i => i.Item, i => i.Bounds);
        Assert.Equal((62, 54), (icons["Horny Mushroom Cap"].Width, icons["Horny Mushroom Cap"].Height));
        Assert.Equal((50, 40), (icons["Blue Mushroom Cap"].Width, icons["Blue Mushroom Cap"].Height));
        Assert.All(icons.Values, b => Assert.Equal((Math.Floor(b.X), Math.Floor(b.Y)), (b.X, b.Y)));

        // Without an icon it isn't on it at all; the count is over the icon's bottom right corner.
        Assert.DoesNotContain("Work Gloves", icons.Keys);
        Assert.Equal(["Horny Mushroom Cap", "Blue Mushroom Cap"], Content(Session(), items: Items(icon: i => sizes.GetValueOrDefault(i))).Drops!.Items.Select(d => d.Item));
        var count = p.Elements.OfType<PictureText>().Single(t => t.Text == "412x");
        Assert.True(count.Outlined);
        Assert.InRange(count.Bounds.Right - icons["Horny Mushroom Cap"].Right, 0, 20);
    }

    [Fact]
    public void A_picture_is_the_same_until_something_changes()
    {
        // The preview compares elements to see whether icons or prices have arrived.
        SessionPicture Build(Func<string, IconSize?> icon) => SessionPictureLayout.Build(Content(Session(), items: Items(icon: icon)), Narrow);
        Assert.Equal(Build(_ => null).Elements, Build(_ => null).Elements);
        Assert.NotEqual(Build(_ => null).Elements, Build(_ => new IconSize(32, 32)).Elements);
    }
}
