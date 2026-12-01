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
    [InlineData("")]
    public void Rejects_incomplete_exp(string text) => Assert.Null(StatusTextParser.ParseExp(text));

    [Theory]
    [InlineData("HP[332/562]", 332, 562)]
    [InlineData("HP[2188%2201]", 2188, 2201)]  // slash misread as '%'
    [InlineData("MP[2705?2705]", 2705, 2705)]
    public void Reads_ratios(string text, int cur, int max)
    {
        var r = StatusTextParser.ParseRatio(text);
        Assert.Equal((cur, max), r);
    }

    [Theory]
    [InlineData("HP[600/562]")] // current above max: misread
    [InlineData("HP[332/0]")]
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
    public void Mesos(string line, long amount)
    {
        var e = _parser.Parse(line);
        Assert.Equal(new PickupEvent(PickupKind.Mesos, amount), e);
    }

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
    public void Exp(string line, long amount) =>
        Assert.Equal(new PickupEvent(PickupKind.Exp, amount), _parser.Parse(line));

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
