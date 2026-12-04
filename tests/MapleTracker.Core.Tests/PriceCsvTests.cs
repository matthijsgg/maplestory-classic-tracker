using MapleTracker.Core.Pricing;

namespace MapleTracker.Core.Tests;

public class PriceCsvTests
{
    [Fact]
    public void Reads_names_and_prices_with_a_header()
    {
        var result = PriceCsv.Parse("Name,NpcSell,NpcBuy\nSquishy Liquid,24,\nRed Potion,25,50\n");

        Assert.Empty(result.Problems);
        Assert.Equal(
            [new PriceCsvRow(2, "Squishy Liquid", 24, null), new PriceCsvRow(3, "Red Potion", 25, 50)],
            result.Rows);
    }

    [Fact]
    public void Columns_may_be_in_any_order_spelled_loosely_with_extra_columns_ignored()
    {
        var result = PriceCsv.Parse("Tab,NPC buy,Item,npc_sell,Notes\r\nUse,50,Red Potion,25,restock\r\n");

        Assert.Empty(result.Problems);
        Assert.Equal([new PriceCsvRow(2, "Red Potion", 25, 50)], result.Rows);
    }

    [Fact]
    public void Excel_with_a_semicolon_list_separator_and_dutch_thousands()
    {
        var result = PriceCsv.Parse("﻿Name;NpcSell;NpcBuy\nWorkglove;1.000;\nArrows for Bows;1;\nElixir;\"2.500\";5 000\n");

        Assert.Empty(result.Problems);
        Assert.Equal(
            [
                new PriceCsvRow(2, "Workglove", 1000, null), new PriceCsvRow(3, "Arrows for Bows", 1, null),
                new PriceCsvRow(4, "Elixir", 2500, 5000),
            ],
            result.Rows);
    }

    [Fact]
    public void Tabs_from_a_spreadsheet_paste()
    {
        var result = PriceCsv.Parse("Name\tNpcSell\nBlue Snail Shell\t6\n");

        Assert.Equal([new PriceCsvRow(2, "Blue Snail Shell", 6, null)], result.Rows);
    }

    [Fact]
    public void Quoted_names_may_hold_the_separator_and_quotes()
    {
        var result = PriceCsv.Parse("Name,NpcSell\n\"Pig's Ribbon, pink\",10\n\"The \"\"Big\"\" One\",3\n");

        Assert.Equal(["Pig's Ribbon, pink", "The \"Big\" One"], result.Rows.Select(r => r.Name));
    }

    [Fact]
    public void Bad_lines_are_reported_and_the_rest_read()
    {
        var result = PriceCsv.Parse("Name,NpcSell,NpcBuy\n,5,\nTree Branch,abc,\nSnail Shell,12.5,\n\nOrange Mushroom Cap,40,-3\n");

        Assert.Equal(["Tree Branch", "Snail Shell", "Orange Mushroom Cap"], result.Rows.Select(r => r.Name));
        Assert.All(result.Rows, r => Assert.Null(r.NpcBuyPrice));
        Assert.Equal(40, result.Rows[2].NpcSellPrice);
        Assert.Equal(
            [
                "line 2: no name, skipped",
                "line 3: NpcSell \"abc\" isn't a whole number of mesos, left out",
                "line 4: NpcSell \"12.5\" isn't a whole number of mesos, left out",
                "line 6: NpcBuy \"-3\" isn't a whole number of mesos, left out",
            ],
            result.Problems);
    }

    [Fact]
    public void Without_a_name_column_nothing_is_read()
    {
        var result = PriceCsv.Parse("Squishy Liquid,24\nRed Potion,25\n");

        Assert.Empty(result.Rows);
        Assert.Single(result.Problems);
        Assert.Contains("no \"Name\" column", result.Problems[0]);
    }

    [Fact]
    public void An_empty_file_is_a_problem_not_a_crash()
    {
        Assert.Equal(["the file is empty"], PriceCsv.Parse("  \n\n").Problems);
    }

    [Theory]
    [InlineData(',')]
    [InlineData(';')]
    public void What_is_written_reads_back(char separator)
    {
        ItemPrice[] prices =
        [
            new("Red Potion", 25, 50, 40, PriceSource.MeowDb),
            new("Odd, name", 3, null, null, PriceSource.Manual),
            new("Squishy Liquid", 24, null, null, PriceSource.Manual),
        ];

        var text = PriceCsv.Write(prices, separator);
        var back = PriceCsv.Parse(text);

        Assert.StartsWith($"Name{separator}NpcSell{separator}NpcBuy{separator}FmPrice\r\n", text);
        Assert.Equal(40, back.Rows.Single(r => r.Name == "Red Potion").FreeMarketPrice); // typed FM prices round-trip
        Assert.Empty(back.Problems);
        Assert.Equal(
            [("Odd, name", 3L, (long?)null), ("Red Potion", 25L, 50L), ("Squishy Liquid", 24L, null)],
            back.Rows.Select(r => (r.Name, r.NpcSellPrice!.Value, r.NpcBuyPrice)));
    }
}

public class PriceBookLookupTests
{
    [Fact]
    public void A_name_with_unread_letters_gets_the_one_price_it_can_be()
    {
        var book = new PriceBook();
        book.Set(new ItemPrice("Pig's Ribbon", 10, null, null, PriceSource.Manual));
        book.Set(new ItemPrice("Blue Snail Shell", 6, null, null, PriceSource.Manual));

        Assert.Equal(10, book.Get("Pig's Ribb?n")?.NpcSellPrice);
        Assert.Equal(6, book.Get("blue snail shell")?.NpcSellPrice);
        Assert.Null(book.Get("Red Snail Shell"));
    }

    [Fact]
    public void A_reading_that_fits_two_items_gets_no_price()
    {
        var book = new PriceBook();
        book.Set(new ItemPrice("Red Potion", 25, 50, null, PriceSource.Manual));
        book.Set(new ItemPrice("Rad Potion", 1, 2, null, PriceSource.Manual));

        Assert.Null(book.Get("R?d Potion"));
        Assert.Equal(25, book.Get("Red Potion")?.NpcSellPrice);
    }
}
