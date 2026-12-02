using MapleTracker.Core.Monsters;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

public class MonsterCsvTests
{
    [Fact]
    public void One_line_per_monster_with_drops_in_one_cell()
    {
        var result = MonsterCsv.Parse(
            "Name,Exp,Drops\nPig,13,Leather | Pig's Head | Red Potion\nRibbon Pig,19,Pig's Ribbon|Pig's Head\n");

        Assert.Empty(result.Problems);
        Assert.Equal(["Pig", "Ribbon Pig"], result.Rows.Select(r => r.Name));
        Assert.Equal([13L, 19L], result.Rows.Select(r => r.Exp!.Value));
        Assert.Equal(["Leather", "Pig's Head", "Red Potion"], result.Rows[0].Drops);
        Assert.Equal(["Pig's Ribbon", "Pig's Head"], result.Rows[1].Drops);
    }

    [Fact]
    public void One_line_per_drop_is_joined_and_the_exp_may_be_given_once()
    {
        var result = MonsterCsv.Parse("Monster;EXP;Drop\nPig;13;Leather\nPig;;Pig's Head\npig;13;Leather\nSlime;10;Squishy Liquid\n");

        Assert.Empty(result.Problems);
        Assert.Equal(
            [("Pig", 13L, "Leather|Pig's Head"), ("Slime", 10L, "Squishy Liquid")],
            result.Rows.Select(r => (r.Name, r.Exp!.Value, string.Join("|", r.Drops))));
        Assert.Equal(2, result.Rows[0].Line);
    }

    [Fact]
    public void Extra_columns_like_level_and_drop_chance_are_ignored()
    {
        var result = MonsterCsv.Parse("Name,Level,HP,Exp,Drops,Chance\nPig,7,128,13,Leather,1.5%\n");

        Assert.Empty(result.Problems);
        Assert.Equal([new MonsterCsvRow(2, "Pig", 13, ["Leather"])], result.Rows,
            (a, b) => a.Name == b.Name && a.Exp == b.Exp && a.Drops.SequenceEqual(b.Drops));
    }

    [Fact]
    public void Problems_are_reported_with_their_line()
    {
        var result = MonsterCsv.Parse("Name,Exp,Drops\n,5,Leather\nPig,abc,Leather\nPig,13,\nPig,14,\n");

        Assert.Equal(
            [
                "line 2: no name, skipped",
                "line 3: Exp \"abc\" isn't a whole number of EXP, left out",
                "line 5: Pig has Exp 13 on line 3; 14 ignored",
            ],
            result.Problems);
        Assert.Equal(13, Assert.Single(result.Rows).Exp);
    }

    [Fact]
    public void Without_a_name_column_nothing_is_read()
    {
        var result = MonsterCsv.Parse("Pig,13\n");
        Assert.Empty(result.Rows);
        Assert.Contains("no \"Name\" column", Assert.Single(result.Problems));
    }

    [Theory]
    [InlineData(',')]
    [InlineData(';')]
    public void What_is_written_reads_back(char separator)
    {
        Monster[] monsters = [new("Pig", 13, ["Leather", "Pig's Head"]), new("Slime", 10, [])];

        var back = MonsterCsv.Parse(MonsterCsv.Write(monsters, separator));

        Assert.Empty(back.Problems);
        Assert.Equal(
            [("Pig", 13L, "Leather|Pig's Head"), ("Slime", 10L, "")],
            back.Rows.Select(r => (r.Name, r.Exp!.Value, string.Join("|", r.Drops))));
    }
}

public class MonsterBookTests
{
    private static MonsterBook Henesys()
    {
        var book = new MonsterBook();
        book.Import(MonsterCsv.Parse("""
            Name,Exp,Drops
            Snail,3,Snail Shell|Red Potion
            Blue Snail,4,Blue Snail Shell|Red Potion
            Pig,13,Leather|Pig's Head|Red Potion
            Ribbon Pig,19,Pig's Ribbon|Pig's Head|Red Potion
            Orange Mushroom,15,Orange Mushroom Cap|Red Potion
            Slime,10,Squishy Liquid|Red Potion
            Stump,10,Tree Branch|Red Potion
            """).Rows);
        return book;
    }

    [Fact]
    public void Importing_adds_new_monsters_and_updates_known_ones()
    {
        var book = Henesys();

        var (added, updated, skipped) = book.Import(MonsterCsv.Parse(
            "Name,Exp,Drops\nPig,14,\nSlime,,Squishy Liquid|Slime Bubble\nGreen Mushroom,15,\nDark Stump,,Tree Branch\n").Rows);

        Assert.Equal((1, 2), (added, updated));
        Assert.Equal(["line 5: Dark Stump has no Exp, skipped"], skipped);
        Assert.Equal(14, book.Get("pig")!.Exp);
        Assert.Equal(["Leather", "Pig's Head", "Red Potion"], book.Get("Pig")!.Drops); // no drops given: kept
        Assert.Equal(10, book.Get("Slime")!.Exp); // no Exp given: kept
        Assert.Equal(["Squishy Liquid", "Slime Bubble"], book.Get("Slime")!.Drops);
        Assert.Equal(8, book.All.Count);
    }

    [Fact]
    public void A_drop_few_monsters_have_points_to_them_and_a_common_one_does_not()
    {
        var book = Henesys();

        var mobs = book.OnMap(["Pig's Ribbon", "Red Potion"], new Dictionary<long, long>());

        // Red Potion drops from all seven: no evidence. Pig's Ribbon only from Ribbon Pig.
        Assert.Equal([new MobInfo("Ribbon Pig", 19)], mobs);
    }

    [Fact]
    public void Misread_drop_names_still_point_to_their_monster()
    {
        var book = Henesys();

        var mobs = book.OnMap(["Pig's Ribb?n", "g Shell"], new Dictionary<long, long>());

        Assert.Equal(["Ribbon Pig"], mobs!.Select(m => m.Name)); // "g Shell" is too short a fragment to count
        Assert.Equal(["Blue Snail", "Snail"], book.OnMap(["?nail Shell"], new Dictionary<long, long>())!.Select(m => m.Name).Order());
    }

    [Fact]
    public void An_exp_amount_seen_twice_points_to_the_one_monster_giving_it()
    {
        var book = Henesys();

        Assert.Equal([new MobInfo("Pig", 13)], book.OnMap([], new Dictionary<long, long> { [13] = 2, [19] = 1 }));
        Assert.Null(book.OnMap([], new Dictionary<long, long> { [13] = 1 })); // once could be a misread
    }

    [Fact]
    public void When_two_monsters_give_the_same_exp_a_drop_decides()
    {
        var book = Henesys();

        // Slime and Stump both give 10.
        Assert.Equal(["Slime", "Stump"], book.OnMap([], new Dictionary<long, long> { [10] = 3 })!.Select(m => m.Name));
        Assert.Equal(["Slime"], book.OnMap(["Squishy Liquid"], new Dictionary<long, long> { [10] = 3 })!.Select(m => m.Name));
    }

    [Fact]
    public void An_empty_book_knows_no_map()
    {
        Assert.Null(new MonsterBook().OnMap(["Leather"], new Dictionary<long, long> { [13] = 5 }));
    }

    [Fact]
    public void Saved_and_loaded()
    {
        var path = Path.Combine(Path.GetTempPath(), $"monsters-{Guid.NewGuid():N}.json");
        try
        {
            Henesys().Save(path);
            var back = MonsterBook.Load(path);
            Assert.Equal(7, back.All.Count);
            Assert.Equal(["Leather", "Pig's Head", "Red Potion"], back.Get("Pig")!.Drops);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_session_names_kills_from_the_monster_list_once_the_map_points_to_them()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var s = new TrackerSession(new Pricing.PriceBook(), time: time) { Monsters = Henesys() };
        s.FeedMapName("Victoria Road: Pig Beach");
        s.FeedStatus(1000, 10.00m, null, null, null, null);
        time.Advance(TimeSpan.FromSeconds(1));
        s.FeedStatus(1000, 10.00m, null, null, null, null);
        var exp = 1000L;

        void Kill(long amount, params string[] lines)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            s.FeedPickupLog([.. lines, $"You received EXP (+{amount})"]);
            exp += amount;
            s.FeedStatus(exp, exp / 100m, null, null, null, null);
            time.Advance(TimeSpan.FromSeconds(1));
            s.FeedStatus(exp, exp / 100m, null, null, null, null);
            time.Advance(TimeSpan.FromSeconds(3));
        }

        Kill(13);
        Assert.All(s.Snapshot().Kills.Lines, l => Assert.Null(l.Mob)); // one kill says nothing yet

        Kill(19, "You have gained an item (Pig's Ribbon)");
        Kill(13);
        time.Advance(TimeSpan.FromSeconds(10));

        var lines = s.Snapshot().Kills.Lines;
        Assert.True(s.Snapshot().Kills.MobDataAvailable);
        Assert.Contains(lines, l => l is { Mob: "Pig", Kills: 2 });
        Assert.Contains(lines, l => l is { Mob: "Ribbon Pig", Kills: 1 });
    }
}
