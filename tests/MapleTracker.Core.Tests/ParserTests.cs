using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Tests;

public class StatusTextParserTests
{
    [Theory]
    [InlineData("?P23.785[69.30%]", 23785, 69.30)]       // Classic playtest, label letters read as ?/P
    [InlineData("?P212.746[2.08%]", 212746, 2.08)]
    [InlineData("?P1734360[46.75%]", 1734360, 46.75)]    // old GMS: no thousands separators
    [InlineData("?P5247[0.70%]", 5247, 0.70)]
    [InlineData("EXP.23,785[69.30?]", 23785, 69.30)]     // '%' unreadable
    [InlineData("?P23785[6930%]", 23785, 69.30)]         // separators missed: % always has two decimals
    [InlineData("?P5.581?11.82%?", 5581, 11.82)]         // 1920×1080 mode: the green brackets read as '?'
    [InlineData("?P10.064?21.31%?", 10064, 21.31)]
    [InlineData("?P8.702[18.43%?", 8702, 18.43)]
    public void Reads_exp_and_percent(string text, long exp, double pct)
    {
        var r = StatusTextParser.ParseExp(text);
        Assert.NotNull(r);
        Assert.Equal(exp, r.Value.Exp);
        Assert.Equal((decimal)pct, r.Value.Percent);
    }

    [Theory]
    [InlineData("?P23.785")]           // no percentage
    [InlineData("?P23.785[169.30%]")]  // impossible percentage
    [InlineData("?P3.?47[6.87%]")]     // a digit unreadable: not EXP 47 (seen at 1920×1080, where it counted as a gain)
    [InlineData("?P2.8?0[5.98%]")]
    [InlineData("?P?505[3.19%]")]
    [InlineData("?P?.505[3.19%]")]
    [InlineData("?P5.5?1?11.82%?")]    // '?' brackets and an unreadable digit
    [InlineData("?P5.581?11.82??")]    // '?' brackets need the '%' to be read
    [InlineData("?P5.581?1182%?")]     // '?' brackets need the percentage read in full
    [InlineData("?P5.5?1[11.82%]")]
    [InlineData("")]
    public void Rejects_incomplete_exp(string text) => Assert.Null(StatusTextParser.ParseExp(text));

    [Theory]
    [InlineData("EXP.[58.47%]", 58.47)]
    [InlineData("EXP[58.47%]", 58.47)]
    [InlineData("?P[58.47%]", 58.47)]     // as the glyph reader gives the label
    [InlineData("?P.[0.00%]", 0.00)]
    [InlineData("?P[100.00%?", 100.00)]
    public void Reads_a_bar_with_only_a_percentage(string text, double pct)
    {
        var r = StatusTextParser.ParseExp(text);
        Assert.NotNull(r);
        Assert.Null(r.Value.Exp);
        Assert.Equal((decimal)pct, r.Value.Percent);
    }

    [Theory]
    [InlineData("EXP.?3.785[69.30%]")]   // a number is there, but not readable
    [InlineData("EXP.?[69.30%]")]
    [InlineData("EXP.23.7?5[69.30%]")]
    [InlineData("?P??.???[69.30%]")]
    [InlineData("?P?58.47%?")]           // the '?' may be a digit
    [InlineData("???[58.47%]")]          // no label to tell where the number would be
    [InlineData("[58.47%]")]
    [InlineData("EXP.58.47%")]           // no bracket
    [InlineData("EXP.[5847%]")]          // not read in full: nothing to check it with
    [InlineData("EXP.[58.4?%]")]
    [InlineData("EXP.[58.47?]")]
    [InlineData("EXP.[158.47%]")]
    public void Never_takes_an_unread_number_for_a_bar_with_only_a_percentage(string text) =>
        Assert.Null(StatusTextParser.ParseExp(text));

    [Theory]
    [InlineData("?P?58.47%?", ".[58.47%]", 58.47)]
    [InlineData("?P?58.47%?", "[58.47%]", 58.47)]
    [InlineData("?P?58.47%?", "?58.47%?", null)]     // no bracket seen: it may be a digit
    [InlineData("?P??58.47%?", "[58.47%]", null)]    // a digit unreadable before the bracket
    [InlineData("?P5?58.47%?", "[58.47%]", null)]
    [InlineData("?P?58.47%?", "[53.47%]", null)]
    [InlineData("?58.47%?", "[58.47%]", null)]       // no label
    public void Two_reads_together_tell_a_blurred_bracket_from_a_digit(string plain, string lowCut, double? pct) =>
        Assert.Equal((decimal?)pct, StatusTextParser.ParsePercentOnly(plain, lowCut));

    [Theory]
    [InlineData("HP[332/562]", 332, 562)]
    [InlineData("HP[2188%2201]", 2188, 2201)]  // slash misread as '%'
    [InlineData("MP[2705?2705]", 2705, 2705)]
    [InlineData("HP?753/974?", 753, 974)]      // 1920×1080 mode: the green brackets read as '?'
    [InlineData("HP[813/974?", 813, 974)]
    [InlineData("MP?150/443?", 150, 443)]
    public void Reads_ratios(string text, int cur, int max)
    {
        var r = StatusTextParser.ParseRatio(text);
        Assert.Equal((cur, max), r);
    }

    [Theory]
    [InlineData("HP[600/562]")] // current above max: misread
    [InlineData("HP[332/0]")]
    [InlineData("HP?753?974?")]  // '?' brackets need the slash
    [InlineData("HP[7?3/974?")]  // an unreadable digit is not a bracket
    public void Rejects_impossible_ratios(string text) => Assert.Null(StatusTextParser.ParseRatio(text));
}

public class PickupLogParserTests
{
    private readonly PickupLogParser _parser = new();

    [Theory]
    [InlineData("You have gained mesos (+16)", 16)]
    [InlineData("You have gained mesos (+1,234)", 1234)]
    [InlineData("You have gained mesos ( +7 )", 7)]
    [InlineData("YOLI have gained mesos (+19)", 19)]
    [InlineData("You have gained mesos (+21)", 21)] // live Classic, 2026-11
    // A letter of a fixed word unreadable or misread (often at 1920×1080): the amount is intact, so it counts.
    [InlineData("You have gained ?nesos (+15)", 15)]
    [InlineData("Y?u h?v? gained ?nesos (+7)", 7)]
    [InlineData("You ha?e uained rnesos (+14)", 14)]
    [InlineData("'?ou have gained mesos'(+12)", 12)]
    public void Mesos(string line, long amount)
    {
        var e = _parser.Parse(line);
        Assert.Equal(new PickupEvent(PickupKind.Mesos, amount), e);
    }

    [Theory]
    [InlineData("?ra?ge Potion x1 earned. (Use)", "?ra?ge Potion")]
    [InlineData("?ooden ?oard x1 ea?ned. (Etc)", "?ooden ?oard")]
    public void A_garbled_item_name_is_not_repaired_into_a_message_word(string line, string item)
    {
        // 2026-12-06: "gained Potion" and "gained Board" were listed as items.
        var e = _parser.Parse(line);
        Assert.Equal(PickupKind.Item, e?.Kind);
        Assert.Equal(item, e!.ItemName);
    }

    [Theory]
    [InlineData("You ?ceived EXP (+6)", 6)]
    [InlineData("You received ?XP (+8)", 8)]
    [InlineData("'?ou received EX? (+26)", 26)]
    public void Exp_with_an_unreadable_letter(string line, long amount) =>
        Assert.Equal(new PickupEvent(PickupKind.Exp, amount), _parser.Parse(line));

    [Theory]
    [InlineData("You re?eived EXP ?+?")]          // the amount itself unreadable: never guessed
    [InlineData("You have gained ?nesos (+1?)")]
    [InlineData("?? ?????? ??sos (+11)")]          // too little read to be sure it is mesos
    public void Unreadable_amounts_or_words_count_nothing(string line) =>
        Assert.True(_parser.Parse(line) is null or { Kind: PickupKind.Item });

    [Fact]
    public void Item_names_are_not_repaired_into_message_words() =>
        Assert.Equal(new PickupEvent(PickupKind.Item, 1, "Meso Sack", "Etc"), _parser.Parse("Meso Sack x1 earned. (Etc)"));

    [Theory]
    [InlineData("Charm of the Undead (+1) earned (Etc)", "Charm of the Undead", 1, "Etc")]
    [InlineData("Red Potion (+3) earned (Use)", "Red Potion", 3, "Use")]
    [InlineData("Snail Shell x2 earned (Etc)", "Snail Shell", 2, "Etc")]
    // Live Classic wording (user's screenshots, 2026-11)
    [InlineData("Maple Leaf x1 earned. (Etc)", "Maple Leaf", 1, "Etc")]
    [InlineData("Pumpkin Piece x1 earned. (Etc)", "Pumpkin Piece", 1, "Etc")]
    [InlineData("Pumpkin Piece x1 earned.(Etc)", "Pumpkin Piece", 1, "Etc")]
    [InlineData("You have gained an item (Red Potion)", "Red Potion", 1, null)]
    [InlineData("You have gained items (Blue Potion x 3)", "Blue Potion", 3, null)]
    // Glyph reader: '?' for characters it has no template for yet, scenery in front of the line.
    [InlineData("'?ree ?ranch x1 earned. (Etc)", "?ree ?ranch", 1, "Etc")]
    [InlineData("?ree ?ranch ??1 earned. (Etc)", "?ree ?ranch", 1, "Etc")]   // x broken in two
    [InlineData("?rro?s for ?o?s ?20 earned. (?se)", "?rro?s for ?o?s", 20, "?se")]
    [InlineData("?'' '?? Maple Leaf x1 earned. (Etc)", "Maple Leaf", 1, "Etc")]
    [InlineData("Gr?en Mushroom x1 earned. (Etc)", "Gr?en Mushroom", 1, "Etc")]
    [InlineData("Gold ?r' x1 earned. (Etc)", "Gold ?r?", 1, "Etc")] // fading: only the top of the e read (2026-12-04)
    public void Items(string line, string item, long qty, string? tab)
    {
        var e = _parser.Parse(line);
        Assert.NotNull(e);
        Assert.Equal(PickupKind.Item, e.Kind);
        Assert.Equal(item, e.ItemName);
        Assert.Equal(qty, e.Amount);
        Assert.Equal(tab, e.Tab);
    }

    [Theory]
    [InlineData("You have gained experience (+5)", 5)]
    [InlineData("You have received EXP (+6)", 6)]
    [InlineData("You received EXP (+19)", 19)] // live Classic
    [InlineData("You received EXP (+2,021)", 2021)]
    [InlineData("You received E??P (+10)", 10)]          // glyph reader: X broken in two
    [InlineData("????'You received EXP (+26)", 26)]      // glyph reader: scenery before the line
    // Crowded logs, 2026-12-05: the bracket, plus or a 1 misread, "received" and "EXP" in pieces.
    [InlineData("You received EXP ?+22)", 22)]
    [InlineData("You received EXP ('9)", 9)]
    [InlineData("?ou ?ecelved EXP ( '9)", 9)]
    [InlineData("You ?ecelved E??P (+ l 3)", 13)]
    [InlineData("You received E? (+15)", 15)]
    [InlineData("?'ou re? eived EXP (+56)", 56)]
    [InlineData("?'ou ?e? elved E??P ?+22)", 22)]
    [InlineData("'?ou received ?X? (+56)", 56)]
    public void Exp(string line, long amount) =>
        Assert.Equal(new PickupEvent(PickupKind.Exp, amount), _parser.Parse(line));

    [Fact]
    public void Reads_an_m_read_as_rn() =>
        Assert.Equal(new PickupEvent(PickupKind.Mesos, 13), _parser.Parse("You have gained rnesos (+13)"));

    [Theory]
    [InlineData("at KI earned. (Et")]                    // OCR fragment of "Maple Leaf x1 earned. (Etc)"
    [InlineData("?? ?. ? x1 earned. (Etc)")]             // no name: scenery
    [InlineData("??a?? ?? x1 earned. (Etc)")]            // too little of the name read
    [InlineData("Maple Leaf x? earned. (Etc)")]          // unknown quantity
    [InlineData("You have gained mesos (+2?)")]          // unknown digit: dropped, not read as 2
    [InlineData("You received EXP (+?6)")]
    // The session of 2026-12-05: a garbled name repaired into "earned", and names too short to tell apart.
    [InlineData("You received EXP (+?6)")]               // a digit or nothing: can't tell
    [InlineData("You received EXP (?56)")]               // the plus, or a digit before 56
    [InlineData("?'ou ?e? e??e? E??P ?? 22)")]
    [InlineData("Bonus EXP for P?? ?1)")]
    [InlineData("'? ???. ??r?le ?1 earned. (Etc)")]
    [InlineData("?le x1 earned. ?Etc)")]
    [InlineData("re x1 earned. (Etc)")]
    public void Drops_partly_read_lines(string line) => Assert.Null(_parser.Parse(line));

    [Fact]
    public void Old_default_patterns_are_upgraded_and_custom_ones_kept()
    {
        var saved = new PickupPatterns
        {
            Items = [@"^(?:You\s+have\s+gained\s+)?(?<item>[A-Za-z'][\w' :\-\.]*?)\s*(?:\(\s*\+?\s*(?<amount>\d+)\s*\)|[x×]\s*(?<amount>\d+))?\s*earned\.?\s*(?:\((?<tab>[A-Za-z\-]+)\))?", "custom"],
            Exp = [@"(?:gained\s+experience|received\s+EXP)\s*\(\s*\+?\s*(?<amount>[\d.,]+)\s*\)"],
        };
        saved.Upgrade();
        var defaults = new PickupPatterns();
        Assert.Equal([defaults.Items[0], "custom"], saved.Items);
        Assert.Equal(defaults.Exp, saved.Exp);
        Assert.Null(new PickupLogParser(saved).Parse("at KI earned. (Et"));

        // The default before names with unknown characters were allowed.
        var previous = new PickupPatterns
        {
            Items = [@"^(?:You\s+have\s+gained\s+)?(?<item>[A-Za-z'][\w' :\-\.]*?)\s*(?:\(\s*\+?\s*(?<amount>\d+)\s*\)|[x×]\s*(?<amount>\d+))\s*earned\.?\s*(?:\((?<tab>[A-Za-z\-]+)\))?"],
        };
        previous.Upgrade();
        Assert.Equal(defaults.Items[0], previous.Items[0]);
    }

    [Theory]
    [InlineData("XooRebelooX : they have it up there")]
    [InlineData("[Notice] Impersonating an Administrator may result in a ban.")]
    [InlineData("Your pet is running low on the allotted HP potions.")]
    [InlineData("You can't get anymore items.")] // live Classic: inventory full
    public void Ignores_chat_and_notices(string line) => Assert.Null(_parser.Parse(line));

    [Fact]
    public void Patterns_are_configurable()
    {
        var custom = new PickupPatterns { Mesos = [@"Mesos\s*\+(?<amount>\d+)"] };
        Assert.Equal(new PickupEvent(PickupKind.Mesos, 42), new PickupLogParser(custom).Parse("Mesos +42"));
    }
}

public class DismissedLineTests
{
    [Theory]
    [InlineData("You can't get anymore items.")]
    [InlineData("?ou can? get anymo?e Items.")] // misreads from diag frames, 2026-12-02 to 12-07
    [InlineData("You car?? get anymore Items.")]
    [InlineData("You can? get anyrnore ?tems.")]
    [InlineData("??o0 can? get anyrnore iterns.")]
    [InlineData("You can? ge? anymore items.")]
    [InlineData("'?ou can? get anymore items.")]
    [InlineData("get anymore items.")] // its start hidden behind scenery
    public void Recognises_the_inventory_full_message(string line) => Assert.True(PickupLogParser.IsDismissed(line));

    [Theory]
    [InlineData("You received EXP (+26)")]
    [InlineData("You have gained mesos (+45)")]
    [InlineData("Bonus EXP for PARTY (+2)")]
    [InlineData("Maple Leaf x1 earned. (Etc)")]
    [InlineData("You can")]
    [InlineData("")]
    public void Does_not_dismiss_other_lines(string line) => Assert.False(PickupLogParser.IsDismissed(line));
}
