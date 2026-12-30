using MapleTracker.Core.Parsing;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

public class PickupLogTrackerTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly PickupLogTracker _log;

    public PickupLogTrackerTests() => _log = new PickupLogTracker(new PickupLogParser(), _time);

    /// <summary>One read of the log, 250 ms after the previous one. Lines are (row, text); the bottom row is 10.</summary>
    private List<string> Read(params (int Row, string Text)[] lines)
    {
        _time.Advance(TimeSpan.FromMilliseconds(250));
        return _log.Feed(lines.Select(l => new PickupLogLine(l.Row, l.Text)).ToList())
            .Select(e => $"{e.Kind} {e.Amount}{(e.ItemName is null ? "" : " " + e.ItemName)}").ToList();
    }

    private const string Exp6 = "You received EXP (+6)", Exp4 = "You received EXP (+4)", Mesos14 = "You have gained mesos (+14)";

    [Fact]
    public void Lines_that_moved_with_the_windows_size_are_not_counted_again()
    {
        Assert.Equal(["Exp 6", "Mesos 14"], Read((9, Exp6), (10, Mesos14)));
        Assert.Empty(Read((10, Mesos14)));                                    // the upper one unread for a moment
        _log.Moved(23);
        Assert.Empty(Read((32, Exp6), (33, Mesos14)));
        Assert.Equal(["Exp 4"], Read((31, Exp6), (32, Mesos14), (33, Exp4))); // and it scrolls on from there
        _log.Moved(-23);
        Assert.Empty(Read((8, Exp6), (9, Mesos14), (10, Exp4)));
    }

    [Fact]
    public void Counts_each_message_once_as_the_log_scrolls_and_fades()
    {
        Assert.Equal(["Exp 6"], Read((10, Exp6)));
        Assert.Empty(Read((10, Exp6)));                                       // read again
        Assert.Equal(["Mesos 14"], Read((9, Exp6), (10, Mesos14)));           // pushed up by a new message
        Assert.Equal(["Exp 4"], Read((8, Exp6), (9, Mesos14), (10, Exp4)));
        Assert.Empty(Read((9, Mesos14), (10, Exp4)));                         // the oldest faded out
        Assert.Empty(Read((10, Exp4)));
    }

    [Fact]
    public void Identical_messages_in_a_row_are_counted_separately()
    {
        Assert.Single(Read((10, Exp4)));
        Assert.Single(Read((9, Exp4), (10, Exp4)));
        Assert.Single(Read((8, Exp4), (9, Exp4), (10, Exp4)));
        Assert.Empty(Read((8, Exp4), (9, Exp4), (10, Exp4)));
        Assert.Equal(2, Read((6, Exp4), (7, Exp4), (8, Exp4), (9, Exp6), (10, Exp6)).Count);
    }

    private const string Hat = "Red Feather Hat x1 earned. (Equip)";

    /// <summary>
    /// The player had one Red Feather Hat and the Drops panel said 2 (2026-12): a misread of a counted line, in its
    /// place in the log, was taken for a new message there, and the line read right again after it was counted again.
    /// </summary>
    [Theory]
    [InlineData("Red Feather Hat x7 earned. (Equip)")]   // the amount misread
    [InlineData("Red Feather Hat x1 earned. (Equip)'")]  // nothing parsed differently, text off: still the same line
    [InlineData("Re? Fe??er ?at x1 ea?ned. (E?uip)")]
    [InlineData("Mesos Bag x1 earned. (Etc)")]           // read as something else entirely
    public void A_misread_of_a_counted_line_in_its_place_counts_nothing_more(string misread)
    {
        Assert.Equal(["Item 1 Red Feather Hat"], Read((10, Hat)));
        Assert.Empty(Read((10, misread)));
        Assert.Empty(Read((10, Hat)));
        Assert.Empty(Read((10, Hat)));
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Empty(Read());
        Assert.Empty(Read());
        Assert.Empty(Read());
    }

    [Fact]
    public void Differently_misread_readings_of_one_line_count_once()
    {
        // As in a real session: each read of a line comes out a little different, and lines go missing now and then.
        Assert.Equal(["Exp 10"], Read((10, "You received EXP (+10)")));
        Assert.Empty(Read((9, "You received EX? (+10?"), (10, "?ou have gained mesos (+14)"))); // not sure yet
        Assert.Equal(["Mesos 14"], Read((9, ". '?ou received EXP (+10)"), (10, "You have gained rnesos (+14)")));
        Assert.Equal(["Exp 12"], Read((8, "You received EXP (+10)"), (9, "You ?ave gained mesos (+14)"), (10, "You received EXP (+12)")));
        Assert.Empty(Read((8, "'?ou received EXP (+1.0)"), (10, "?u received EXP.(+12)")));      // mesos line not read
        Assert.Empty(Read((8, "You received EXP (+10)"), (9, "You have qained'meso? (+14)"), (10, "You recejved EXP (+12)")));
    }

    [Fact]
    public void A_line_only_ever_half_read_counts_from_readings_that_agree()
    {
        Assert.Empty(Read((10, "Tree Bran? x1 earned. (Etc)")));
        Assert.Equal(["Item 1 Tree Branch"], Read((10, "Tree Branch ?1 earned. (Etc)")));
        Assert.Empty(Read((10, "Tree Bran?h x1 earned. (Et?)")));
    }

    /// <summary>
    /// As in a recording (2026-12-07): six new messages between two reads replaced every line, and the two that were read
    /// cleanly only once before fading were taken for misreads of the lines in their places and never counted.
    /// </summary>
    [Fact]
    public void A_log_replaced_all_at_once_counts_its_lines_as_new_messages()
    {
        const string exp10 = "You received EXP (+10)", bonus2 = "Bonus EXP for PARTY (+2)", exp20 = "You received EXP (+20)",
            bonus4 = "Bonus EXP for PARTY (+4)";
        Assert.Equal(4, Read((7, exp10), (8, bonus2), (9, exp10), (10, bonus2)).Count);
        Assert.Equal(["Mesos 51", "Item 1 Firewood", "Exp 20", "ExpBonus 4", "Exp 20", "ExpBonus 4"],
            Read((5, "You have gained mesos (+51)"), (6, "Firewood x1 earned. (Etc)"), (7, exp20), (8, bonus4), (9, exp20), (10, bonus4)));
        Assert.Empty(Read((5, "You have gained rn?sos ( ?5 l )"), (7, exp20), (8, bonus4), (9, exp20), (10, bonus4)));
    }

    [Fact]
    public void An_unsure_reading_counts_only_once_another_reading_agrees()
    {
        // A digit half hidden by scenery: read as 1, then 2 (unsure both), then 2 surely.
        _time.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Empty(_log.Feed([new PickupLogLine(10, "Bonus EXP for PARTY (+1)", Yellow: true, Unsure: true)]));
        _time.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Empty(_log.Feed([new PickupLogLine(10, "Bonus EXP for PARTY (+2)", Yellow: true, Unsure: true)]));
        _time.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Equal([2L], _log.Feed([new PickupLogLine(10, "Bonus EXP for PARTY (+2)", Yellow: true)]).Select(e => e.Amount));
    }

    [Fact]
    public void A_line_that_fades_before_it_is_sure_counts_from_its_best_reading()
    {
        Assert.Empty(Read((10, "?ou have gained mesos (+8)")));
        Assert.Empty(Read());
        Assert.Empty(Read());
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["Mesos 8"], Read());
    }

    [Fact]
    public void The_same_message_again_after_the_log_emptied_counts_again()
    {
        Assert.Single(Read((10, Exp6)));
        for (var i = 0; i < 6; i++) Read(); // faded out
        Assert.Single(Read((10, Exp6)));
    }

    [Fact]
    public void Different_numbers_are_different_messages()
    {
        Assert.Single(Read((10, Exp4)));
        Assert.Equal(["Exp 6"], Read((9, Exp4), (10, Exp6)));
        Assert.Empty(Read((9, "You received EXP (+4?"), (10, "You received EXP (+6?")));
    }

    [Fact]
    public void Lines_that_are_not_pickups_keep_their_place_but_are_not_counted()
    {
        Assert.Single(Read((10, Exp6)));
        Assert.Empty(Read((9, Exp6), (10, "You can't get anymore items.")));
        Assert.Single(Read((8, Exp6), (9, "You can? get anyrnore iterns."), (10, Exp6)));
    }

    /// <summary>One read of the log with, per line, the name the reader's drawn names fit best (<see cref="PickupLogLine.NameGuess"/>).</summary>
    private List<string> ReadGuessed(bool guesses, params (int Row, string Text, string? Guess)[] lines)
    {
        _time.Advance(TimeSpan.FromMilliseconds(250));
        return _log.Feed(lines.Select(l => new PickupLogLine(l.Row, l.Text, NameGuess: guesses ? l.Guess : null)).ToList())
            .Where(e => e.Kind == PickupKind.Item).Select(e => e.ItemName!).ToList();
    }

    /// <summary>
    /// One Blue Jester counted as three drops (2026-12-23): over white clouds its line read differently each time, texts
    /// too far apart to be one line. The name the pixels fit best was Blue Jester every time.
    /// </summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)] // as it was
    public void Readings_of_a_line_whose_drawn_name_fits_the_same_are_one_line(bool guesses, int counted)
    {
        const string Jester = "Blue Jester";
        var items = new List<string>();
        items.AddRange(ReadGuessed(guesses, (10, "Blue Jester x1 earned. (Equip)", Jester)));
        items.AddRange(ReadGuessed(guesses, (10, "Brlx Jkwqer x1 earned. (Equip)", Jester)));
        items.AddRange(ReadGuessed(guesses, (10, "Brlx Jkwqer x1 earned. (Equip)", Jester)));
        items.AddRange(ReadGuessed(guesses, (9, "Brlx Jkwqer x1 earned. (Equip)", Jester), (10, Exp6, null)));
        Assert.Equal(counted, items.Count);
    }

    private const string Tooth = "Wild Boar Tooth x1 earned. (Etc)", Opal = "Opal Ore x1 earned. (Etc)";

    /// <summary>
    /// A counted Wild Boar Tooth read again with its start hidden behind clouds, "oth" or "r Tooth", counted again as
    /// an item of its own (2026-12-23, three times in four minutes).
    /// </summary>
    [Theory]
    [InlineData("oth x1 earned. (Etc)")]
    [InlineData("?ooth x1 earned. (Etc)")]
    [InlineData("r Tooth x1 earned. (Etc)")]
    public void A_counted_line_read_with_its_start_cut_off_counts_nothing_more(string cut)
    {
        Assert.Equal(["Item 1 Wild Boar Tooth"], Read((10, Tooth)));
        Assert.Empty(Read((10, cut)));
        Assert.Empty(Read((10, cut)));
        Assert.Empty(Read((10, Tooth)));
    }

    [Fact]
    public void A_line_first_read_with_its_start_cut_off_counts_once()
    {
        Assert.Equal(["Item 1 r Tooth"], Read((10, "r Tooth x1 earned. (Etc)")));
        Assert.Empty(Read((10, Tooth)));
        Assert.DoesNotContain(Read((9, Tooth), (10, Exp6)), e => e.StartsWith("Item"));
    }

    /// <summary>
    /// One Opal Ore counted twice (2026-12-23): unread over clouds for four seconds, it was taken for faded; read again
    /// four rows up, above lines that came after it, it was taken for a new message.
    /// </summary>
    [Fact]
    public void A_line_unread_for_a_while_and_read_again_above_newer_lines_counts_once()
    {
        Assert.Equal(["Item 1 Opal Ore"], Read((10, Opal)));
        Assert.Equal(["Exp 6"], Read((9, Opal), (10, Exp6)));
        for (var i = 0; i < 6; i++) Read((10, Exp6));                         // the Opal Ore unread: taken for faded
        Assert.Equal(["Mesos 14"], Read((9, Exp6), (10, Mesos14)));
        Assert.Empty(Read((8, Opal), (9, Exp6), (10, Mesos14)));             // back, above the newer lines
    }

    [Fact]
    public void A_message_like_one_that_faded_is_new_at_the_bottom()
    {
        Assert.Equal(["Item 1 Opal Ore"], Read((10, Opal)));
        for (var i = 0; i < 6; i++) Read();                                    // faded
        Assert.Equal(["Item 1 Opal Ore"], Read((10, Opal)));                  // another one
    }

    /// <summary>One read 250 ms after the previous one, each line with its strength (145 new, 19 less a second).</summary>
    private List<string> ReadStrong(params (int Row, string Text, int? Strength)[] lines)
    {
        _time.Advance(TimeSpan.FromMilliseconds(250));
        return _log.Feed(lines.Select(l => new PickupLogLine(l.Row, l.Text, Strength: l.Strength)).ToList())
            .Select(e => $"{e.Kind} {e.Amount}{(e.ItemName is null ? "" : " " + e.ItemName)}").ToList();
    }

    [Fact]
    public void A_message_as_strong_as_new_where_a_faded_one_like_it_was_is_new()
    {
        Assert.Equal(["Exp 6"], ReadStrong((10, Exp6, 145)));
        for (var i = 1; i <= 8; i++) Assert.Empty(ReadStrong((10, Exp6, 145 - 5 * i)));   // two seconds: 105
        Assert.Equal(["Exp 6"], ReadStrong((10, Exp6, 145)));                // the one above it unread
        Assert.Empty(ReadStrong((10, Exp6, 140)));
    }

    /// <summary>A new line fades in over its first frame: 107, and 143 a frame later.</summary>
    [Fact]
    public void A_line_fading_in_counts_once()
    {
        Assert.Equal(["Exp 6"], ReadStrong((10, Exp6, 107)));
        Assert.Empty(ReadStrong((10, Exp6, 143)));
        Assert.Empty(ReadStrong((10, Exp6, 138)));
    }

    [Fact]
    public void A_line_taken_for_gone_and_read_again_as_faded_as_it_was_counts_once()
    {
        Assert.Equal(["Item 1 Opal Ore"], ReadStrong((10, Opal, 145)));
        Assert.Empty(ReadStrong((10, Opal, 140)));
        for (var i = 0; i < 6; i++) ReadStrong();                              // unread: taken for gone
        Assert.Empty(ReadStrong((10, Opal, 110)));                            // 1.9 s on: 145 - 36
        Assert.Empty(ReadStrong((10, Opal, 105)));
    }

    [Fact]
    public void A_message_like_one_taken_for_gone_but_new_again_counts()
    {
        Assert.Equal(["Item 1 Opal Ore"], ReadStrong((10, Opal, 145)));
        Assert.Empty(ReadStrong((10, Opal, 140)));
        for (var i = 0; i < 6; i++) ReadStrong();
        Assert.Equal(["Item 1 Opal Ore"], ReadStrong((10, Opal, 145)));
    }

    /// <summary>One read <paramref name="seconds"/> after the previous one, each line with its strength.</summary>
    private List<string> ReadAfter(double seconds, params (int Row, string Text, int? Strength)[] lines)
    {
        _time.Advance(TimeSpan.FromSeconds(seconds));
        return _log.Feed(lines.Select(l => new PickupLogLine(l.Row, l.Text, Strength: l.Strength)).ToList())
            .Select(e => $"{e.Kind} {e.Amount}{(e.ItemName is null ? "" : " " + e.ItemName)}").ToList();
    }

    /// <summary>
    /// The stretched 1920×1080 screen of 2026-12-29: new lines at about 253, fading 43 a second (not 145 and 19). Judged by
    /// the old rate, a stack of lines a second and a half old looked older than it could be: an older "mesos (+74)" two
    /// rows up was taken for the newer one moved up, and the four lines under it counted again, twice.
    /// </summary>
    [Fact]
    public void Lines_that_fade_fast_are_counted_once_once_the_fade_is_measured()
    {
        const string Tail = "Curse Eye Tail x1 earned. (Etc)", Topaz = "Topaz Ore x1 earned. (Etc)";
        const string M74 = "You have gained mesos (+74)", M67 = "You have gained mesos (+67)", M64 = "You have gained mesos (+64)";
        // Earlier kills, read about 10 times a second as the tracker does: they teach it how lines fade here.
        for (var kill = 0; kill < 5; kill++)
        {
            Assert.Equal(["Exp 6"], ReadAfter(1, (10, Exp6, 253)));
            for (var i = 1; i <= 40; i++) Assert.Empty(ReadAfter(0.1, (10, Exp6, 253 - 43 * i / 10)));
        }
        Assert.InRange(_log.Fade.PerSecond, 40, 46);
        Assert.InRange(_log.Fade.NewStrength, 245, 255);

        // The recording, read once a second (#00072-#00078).
        Assert.Equal(["Item 1 Curse Eye Tail", "Mesos 74"], ReadAfter(2, (9, Tail, 254), (10, M74, 254)));
        Assert.Equal(["Mesos 67", "Item 1 Topaz Ore", "Mesos 64"],
            ReadAfter(0.3, (6, Tail, 242), (7, M74, 242), (8, M67, 254), (9, Topaz, 255), (10, M64, 255)));
        Assert.Equal(["Mesos 74"], ReadAfter(0.2, (5, Tail, 233), (6, M74, 233), (7, M67, 237), (8, Topaz, 237), (9, M64, 237), (10, M74, 248)));
        Assert.Empty(ReadAfter(1.1, (5, Tail, 187), (6, M74, 187), (7, M67, 145), (8, Topaz, 145), (9, M64, 145), (10, M74, 156)));
        Assert.Empty(ReadAfter(1.0, (5, Tail, 144), (6, M74, 144), (7, M67, 58), (8, Topaz, 59), (9, M64, 59), (10, M74, 69)));
        Assert.Empty(ReadAfter(1.1, (5, Tail, 98), (6, M74, 98)));
    }
}

public class FuzzyTextTests
{
    [Theory]
    [InlineData("Tree Bran?", "Tree Branch")]
    [InlineData("??en Mushroo", "Green Mushroo")]
    [InlineData("Bran??", "Tree Branch")]        // start of the line hidden
    [InlineData("?guish? ?guid", "?guishy ?guid")]
    public void Same_name(string a, string b)
    {
        Assert.True(FuzzyText.SameName(a, b, allowCutStart: true));
        Assert.True(FuzzyText.SameName(b, a, allowCutStart: true));
    }

    [Theory]
    [InlineData("Red Potion", "Blue Potion")]
    [InlineData("?ed Potion", "Blue Potion")]
    [InlineData("Tree Branch", "?ree ?ranches")]
    [InlineData("tion", "Red Potion")]           // too little of it to tell
    public void Not_the_same_name(string a, string b) => Assert.False(FuzzyText.SameName(a, b, allowCutStart: true));

    [Theory]
    [InlineData("Victoria Road: Henesys Hunting Ground I", "Victoria Road: Henesys Hunting Groundl", true)]
    [InlineData("Victoria Road: Henesys Hunting Ground I", "Victoria Road: Henesys Hunting Ground 1", true)]
    [InlineData("Victoria Road: Henesys Hunting Ground I", "Victoria Road: Henesys Hunting Ground II", false)]
    public void Map_names(string a, string b, bool same) => Assert.Equal(same, MapNames.Same(a, b));
}

public class DropTrackerTests
{
    [Fact]
    public void Names_with_unknown_characters_count_towards_the_same_item()
    {
        var drops = new DropTracker();
        drops.Add("?guish? ?guid", 1, "Etc");
        drops.Add("?guishy ?guid", 1, "Etc");
        drops.Add("?guish? ?guid", 2, "Etc");
        drops.Add("Tree Branch", 1, "Etc");
        drops.Add("?ree ?ranch", 1, "Etc");
        drops.Add("?ree ?ranches", 1, "Etc"); // more letters than '?' can stand for: another item

        Assert.Equal(3, drops.Entries.Count);
        Assert.Equal(4, drops.Entries.Single(e => e.Item == "?guishy ?guid").Count); // most complete spelling kept
        Assert.Equal(2, drops.Entries.Single(e => e.Item == "Tree Branch").Count);
    }

    [Fact]
    public void Misreadings_from_a_real_session_join_their_item()
    {
        var drops = new DropTracker();
        foreach (var name in new[] { "Bran??", "Tree Bran?", "Tree Branch", "??en Mushroo", "Green Mushroo", "Pie Flour" })
            drops.Add(name, 1, "Etc");

        Assert.Equal(["Green Mushroo", "Pie Flour", "Tree Branch"], drops.Entries.Select(e => e.Item).Order());
        Assert.Equal(3, drops.Entries.Single(e => e.Item == "Tree Branch").Count);
        Assert.Equal(2, drops.Entries.Single(e => e.Item == "Green Mushroo").Count);
    }

    [Fact]
    public void A_reading_with_a_wrong_letter_or_two_joins_the_closest_item_of_the_session()
    {
        // From the session of 2026-12-06 (Ant Tunnel I): these were listed as items of their own.
        var drops = new DropTracker();
        foreach (var name in new[] { "Horny Mushroom Cap", "Orange Potion", "Blue Potion", "Arrows for Bows", "Arrows for Crossbows",
                     "Slate", "Wooden Board", "Octopus Leg" })
            drops.Add(name, 10, "Etc", known: true);
        foreach (var name in new[] { "Horn' . Mushroo", "Oranqe Potiorr", "Arrows fo??os?", "??ooder Bgard", "Blate" })
            drops.Add(name, 1, "Etc");
        drops.Add("?r?e ?tion", 1, "Use"); // Orange or Blue Potion: fits both as well

        Assert.Equal(11, drops.Entries.Single(e => e.Item == "Horny Mushroom Cap").Count);
        Assert.Equal(11, drops.Entries.Single(e => e.Item == "Orange Potion").Count);
        Assert.Equal(11, drops.Entries.Single(e => e.Item == "Arrows for Crossbows").Count);
        Assert.Equal(10, drops.Entries.Single(e => e.Item == "Arrows for Bows").Count);
        Assert.Equal(11, drops.Entries.Single(e => e.Item == "Wooden Board").Count);
        Assert.Equal(11, drops.Entries.Single(e => e.Item == "Slate").Count);
        Assert.Contains(drops.Entries, e => e.Item == "?r?e ?tion");
        Assert.Equal(9, drops.Entries.Count);
    }

    [Fact]
    public void A_line_cut_inside_a_word_joins_the_one_item_it_can_be_the_end_of()
    {
        // From the session of 2026-12-04 (Damp Forest): the start of these lines was hidden, and with every item the
        // game data knows, no single name fit them. Among this session's items, one does.
        var drops = new DropTracker();
        foreach (var name in new[] { "Octopus Leg", "Jr. Necki Skin", "Pumpkin Piece", "Omok Piece: Slime", "Red Potion", "Orange Potion" })
            drops.Add(name, 10, "Etc", known: true);
        foreach (var name in new[] { "s Leg", "Leg", "c?opus Leg", "kin", "l Skin", "iece", "ed Potion" })
            drops.Add(name, 1, "Etc");
        drops.Add("ws", 1, "Use"); // too little to go on

        Assert.Equal(13, drops.Entries.Single(e => e.Item == "Octopus Leg").Count);
        Assert.Equal(12, drops.Entries.Single(e => e.Item == "Jr. Necki Skin").Count);
        Assert.Equal(11, drops.Entries.Single(e => e.Item == "Pumpkin Piece").Count);
        Assert.Equal(11, drops.Entries.Single(e => e.Item == "Red Potion").Count);
        Assert.Equal(10, drops.Entries.Single(e => e.Item == "Omok Piece: Slime").Count);
        Assert.Contains(drops.Entries, e => e.Item == "ws");
    }

    [Fact]
    public void Known_characters_must_match()
    {
        var drops = new DropTracker();
        drops.Add("Red Potion", 1, "Use");
        drops.Add("Blue Potion", 1, "Use");
        drops.Add("?ed Potion", 1, "?se");
        Assert.Equal(2, drops.Entries.Single(e => e.Item == "Red Potion").Count);
        Assert.Equal("Use", drops.Entries.Single(e => e.Item == "Red Potion").Tab);
        Assert.Equal(1, drops.Entries.Single(e => e.Item == "Blue Potion").Count);
    }
}

public class ExpTrackerTests
{
    private readonly FakeTimeProvider _time = new();

    private ExpTracker Feed(ExpTracker t, long exp, decimal pct, int seconds = 1, int times = 2)
    {
        for (var i = 0; i < times; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(seconds));
            t.Feed(exp, pct);
        }
        return t;
    }

    [Fact]
    public void First_reading_must_be_seen_twice()
    {
        var t = new ExpTracker(_time);
        Assert.False(t.Feed(1000, 10.00m));
        Assert.True(t.Feed(1000, 10.00m));
    }

    [Fact]
    public void Learns_requirement_and_rate()
    {
        var t = new ExpTracker(_time); // level needs 34,320 EXP
        Feed(t, 23785, 69.30m);
        Feed(t, 24128, 70.30m, seconds: 30);
        Feed(t, 24471, 71.30m, seconds: 30);

        Assert.InRange(t.Requirement!.Value, 34_300, 34_340);
        var s = t.Stats();
        Assert.Equal(686, s.GainedSession);
        Assert.True(s.PerHourRecent > 0);
        Assert.InRange(s.ExpToLevel!.Value, 9_830, 9_870);
        Assert.NotNull(s.TimeToLevel);
    }

    [Fact]
    public void Rejects_a_one_off_misread()
    {
        var t = new ExpTracker(_time);
        Feed(t, 23785, 69.30m);
        Feed(t, 24128, 70.30m);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(t.Feed(84128, 70.31m)); // digit misread: doesn't fit 34,320 per level
        Feed(t, 24130, 70.31m);
        Assert.Equal(24130 - 23785, t.GainedSession);
    }

    [Fact]
    public void Level_up_counts_the_rest_of_the_old_level()
    {
        var t = new ExpTracker(_time);
        Feed(t, 30000, 87.41m);
        Feed(t, 34000, 99.07m);
        Feed(t, 100, 0.25m); // new level (40,000 needed)

        Assert.Equal(1, t.LevelUps);
        Assert.InRange(t.GainedSession, 4000 + 320 + 100 - 10, 4000 + 320 + 100 + 10);
    }

    [Fact]
    public void Small_drop_is_a_death()
    {
        var t = new ExpTracker(_time);
        Feed(t, 30000, 87.41m);
        Feed(t, 27000, 78.67m);
        Assert.Equal(1, t.Deaths);
        Assert.Equal(3000, t.LostSession);
        Assert.Equal(0, t.LevelUps);
    }

    [Fact]
    public void Long_gaps_are_not_play_time()
    {
        var t = new ExpTracker(_time);
        Feed(t, 1000, 10.00m);
        _time.Advance(TimeSpan.FromMinutes(30)); // alt-tabbed
        Feed(t, 1100, 11.00m);
        Assert.True(t.PlayTime < TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void Misread_percentage_flipping_back_and_forth_counts_nothing()
    {
        var t = new ExpTracker(_time);
        Feed(t, 23785, 69.30m);
        // A dropped % digit read twice in a row ("6.93" for "69.30"), then the right value again, many times.
        // This used to count as a level-up (and a whole level of EXP) every time.
        for (var i = 0; i < 5; i++)
        {
            Feed(t, 23785, 6.93m);
            Feed(t, 23785, 69.30m);
        }
        Assert.Equal(0, t.GainedSession);
        Assert.Equal(0, t.LevelUps);
        Assert.Equal(0, t.Deaths);

        // Real gains still count afterwards.
        Feed(t, 24128, 70.30m);
        Feed(t, 24471, 71.30m);
        Assert.Equal(686, t.GainedSession);
    }

    [Fact]
    public void Misread_exp_digit_read_twice_counts_nothing()
    {
        var t = new ExpTracker(_time);
        Feed(t, 23785, 69.30m);
        Feed(t, 2378, 69.30m);  // lost a digit, read twice
        Feed(t, 23785, 69.30m); // and back
        Feed(t, 24128, 70.30m);
        Assert.Equal(0, t.LevelUps);
        Assert.Equal(0, t.Deaths);
        Assert.InRange(t.GainedSession, 0, 343);
    }

    [Fact]
    public void A_step_from_a_followed_misread_counts_nothing()
    {
        // From a 1920×1080 session (level 25, 47,200 EXP per level): a misread "0" was read twice and followed,
        // and the next correct reading then counted all 2,822 EXP as gained.
        static decimal Pct(long exp) => Math.Round(exp * 100m / 47_200m, 2);
        var t = new ExpTracker(_time);
        foreach (var e in new long[] { 2600, 2700, 2775 }) Feed(t, e, Pct(e));
        var before = t.GainedSession;

        Feed(t, 0, 5.88m);           // misread, read twice: followed
        Feed(t, 2822, Pct(2822));    // correct again
        Assert.Equal(before, t.GainedSession);

        Feed(t, 47, 6.87m);          // "3.?47[6.87%]" before the parser rejected it
        Feed(t, 3241, Pct(3241));
        Assert.Equal(before, t.GainedSession);
        Assert.Equal(0, t.LevelUps);
        Assert.Equal(0, t.Deaths);

        Feed(t, 3300, Pct(3300));    // normal gains count again
        Feed(t, 3400, Pct(3400));
        Assert.Equal(before + 159, t.GainedSession);
    }

    [Fact]
    public void No_rate_in_the_first_minute()
    {
        var t = new ExpTracker(_time);
        Feed(t, 23785, 69.30m);
        Feed(t, 24128, 70.30m);
        Assert.Equal(0, t.Stats().PerHourRecent);
        Assert.Equal(0, t.Stats().PerHourSession);

        for (var i = 1; i <= 30; i++) Feed(t, 24128 + 10 * i, Math.Round((24128 + 10 * i) * 100m / 34_320m, 2));
        var s = t.Stats();
        Assert.Equal(343 + 300, s.GainedSession);
        Assert.InRange(s.PerHourRecent, 30_000, 40_000); // 643 EXP in 64 s
    }
}

public class MesoAndProfitTests
{
    [Fact]
    public void Inventory_mesos_need_two_equal_readings()
    {
        var m = new MesoTracker(new FakeTimeProvider());
        Assert.False(m.FeedInventory(443173));
        Assert.True(m.FeedInventory(443173));
        m.FeedInventory(450000);
        m.FeedInventory(450000);
        Assert.Equal(6827, m.Stats(TimeSpan.FromMinutes(10)).NetChange);
    }

    [Fact]
    public void Session_combines_pickups_prices_and_potions()
    {
        var prices = new PriceBook();
        prices.Set(new ItemPrice("Charm of the Undead", 15, null, 40, PriceSource.Manual));
        prices.Set(new ItemPrice("Red Potion", 25, 50, null, PriceSource.Manual));
        var time = new FakeTimeProvider();
        var s = new TrackerSession(prices, time: time);

        s.FeedPickupLog(["You have gained mesos (+16)", "Charm of the Undead (+1) earned (Etc)"]);
        s.FeedPickupLog(["You have gained mesos (+16)", "Charm of the Undead (+1) earned (Etc)", "Mystery Item (+1) earned (Etc)"]);
        foreach (var c in new[] { 100, 100, 97, 97 }) s.FeedPotionCount("Red Potion", c);

        var snap = s.Snapshot();
        Assert.Equal(16, snap.Mesos.PickedUp);
        Assert.Equal(2, snap.Drops.Count);
        var charm = snap.Drops.Single(d => d.Item == "Charm of the Undead");
        Assert.Equal("FM", charm.BetterChannel);
        Assert.Equal(15, snap.Profit.DropsNpcValue);
        Assert.Equal(40, snap.Profit.DropsFreeMarketValue);
        Assert.Equal(150, snap.Profit.PotionCost); // 3 potions × 50
        Assert.Equal(16 + 15 - 150, snap.Profit.Profit);
        Assert.Equal(1, snap.Profit.UnpricedItems);
    }

    [Fact]
    public void Price_book_round_trips()
    {
        var path = Path.Combine(Path.GetTempPath(), "mct-tests", Guid.NewGuid() + ".json");
        try
        {
            var book = new PriceBook();
            book.Set(new ItemPrice("Red Potion", 25, 50, null, PriceSource.Manual));
            book.Save(path);
            Assert.Equal(50, PriceBook.Load(path).Get("red potion")?.NpcBuyPrice);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Price_book_reads_a_price_from_the_old_online_source_as_typed()
    {
        var path = Path.Combine(Path.GetTempPath(), "mct-tests", Guid.NewGuid() + ".json");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """[{"Item":"Red Potion","NpcSellPrice":25,"NpcBuyPrice":50,"FreeMarketPrice":40,"Source":1}]""");
            var price = PriceBook.Load(path).All.Single();
            Assert.Equal(("Red Potion", 40L, PriceSource.Manual), (price.Item, price.FreeMarketPrice!.Value, price.Source));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
