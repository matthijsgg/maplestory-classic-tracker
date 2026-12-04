using System.Text;

namespace MapleTracker.Core.Pricing;

/// <summary>One item from a price CSV. A null price is an empty cell: it leaves the price already known unchanged.</summary>
/// <param name="Line">The line in the file (1 is the header), for messages.</param>
public sealed record PriceCsvRow(int Line, string Name, long? NpcSellPrice, long? NpcBuyPrice, long? FreeMarketPrice = null);

/// <param name="Problems">Lines that were skipped or cells that were ignored, as "line 5: …".</param>
public sealed record PriceCsvResult(IReadOnlyList<PriceCsvRow> Rows, IReadOnlyList<string> Problems);

/// <summary>
/// The item list as a CSV file, for the Prices page's import and export. Columns, in any order, with a header row:
/// <list type="bullet">
/// <item><c>Name</c> (required): the item as the game spells it.</item>
/// <item><c>NpcSell</c>: what an NPC shop pays you for one; optional, it overrides the game data's price.</item>
/// <item><c>NpcBuy</c>: what an NPC shop charges for one: the cost of a potion.</item>
/// <item><c>FmPrice</c>: what one fetches on the Free Market, typed in by you; it wins over online FM prices.</item>
/// </list>
/// Other columns are ignored. Separated by commas, semicolons (Excel with a Dutch or German list separator) or tabs;
/// prices are whole mesos, with or without thousands separators ("1,000", "1.000", "1 000").
/// </summary>
public static class PriceCsv
{
    public const string NameColumn = "Name", SellColumn = "NpcSell", BuyColumn = "NpcBuy", FmColumn = "FmPrice";

    private static readonly string[] NameKeys = ["name", "item", "itemname"];
    private static readonly string[] SellKeys = ["npcsell", "npcsellprice", "sell", "sellprice"];
    private static readonly string[] BuyKeys = ["npcbuy", "npcbuyprice", "buy", "buyprice", "shop", "shopprice"];
    private static readonly string[] FmKeys = ["fmprice", "fm", "freemarket", "freemarketprice"];

    public static PriceCsvResult Parse(string text)
    {
        var rows = new List<PriceCsvRow>();
        var problems = new List<string>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var headerIndex = Array.FindIndex(lines, l => l.Trim().Length > 0);
        if (headerIndex < 0) return new PriceCsvResult(rows, ["the file is empty"]);

        var separator = Separator(lines[headerIndex]);
        var header = Split(lines[headerIndex], separator).Select(Key).ToList();
        var name = header.FindIndex(h => NameKeys.Contains(h));
        var sell = header.FindIndex(h => SellKeys.Contains(h));
        var buy = header.FindIndex(h => BuyKeys.Contains(h));
        var fm = header.FindIndex(h => FmKeys.Contains(h));
        if (name < 0)
            return new PriceCsvResult(rows,
                [$"line {headerIndex + 1}: no \"{NameColumn}\" column; the first line must name the columns ({NameColumn},{SellColumn},{BuyColumn})"]);

        for (var i = headerIndex + 1; i < lines.Length; i++)
        {
            if (lines[i].Trim().Length == 0) continue;
            var line = i + 1;
            var cells = Split(lines[i], separator);
            var item = Cell(cells, name).Trim();
            if (item.Length == 0)
            {
                problems.Add($"line {line}: no name, skipped");
                continue;
            }
            var sellPrice = Price(cells, sell, SellColumn, line, problems);
            var buyPrice = Price(cells, buy, BuyColumn, line, problems);
            var fmPrice = Price(cells, fm, FmColumn, line, problems);
            rows.Add(new PriceCsvRow(line, item, sellPrice, buyPrice, fmPrice));
        }
        return new PriceCsvResult(rows, problems);
    }

    /// <summary>The CSV for these prices, with the Free Market prices typed in.</summary>
    /// <param name="separator">The list separator Excel expects on this PC (',' or ';').</param>
    public static string Write(IEnumerable<ItemPrice> prices, char separator = ',')
    {
        var sb = new StringBuilder();
        sb.Append(NameColumn).Append(separator).Append(SellColumn).Append(separator).Append(BuyColumn).Append(separator)
            .Append(FmColumn).Append("\r\n");
        foreach (var p in prices.OrderBy(p => p.Item, StringComparer.OrdinalIgnoreCase))
            sb.Append(Quote(p.Item, separator)).Append(separator).Append(p.NpcSellPrice).Append(separator)
                .Append(p.NpcBuyPrice).Append(separator).Append(p.FreeMarketPrice).Append("\r\n");
        return sb.ToString();
    }

    /// <summary>The separator used most on the header line, outside quotes; a comma when none is.</summary>
    internal static char Separator(string header)
    {
        var counts = new Dictionary<char, int> { [','] = 0, [';'] = 0, ['\t'] = 0 };
        var quoted = false;
        foreach (var c in header)
        {
            if (c == '"') quoted = !quoted;
            else if (!quoted && counts.ContainsKey(c)) counts[c]++;
        }
        var best = counts.MaxBy(kv => kv.Value);
        return best.Value == 0 ? ',' : best.Key;
    }

    /// <summary>One line's cells; "quoted" cells may hold the separator, and "" is a quote inside them.</summary>
    internal static List<string> Split(string line, char separator)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < line.Length && line[i + 1] == '"') cell.Append(line[++i]);
                else quoted = false;
            }
            else if (c == '"' && cell.ToString().Trim().Length == 0)
            {
                cell.Clear();
                quoted = true;
            }
            else if (c == separator)
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else cell.Append(c);
        }
        cells.Add(cell.ToString());
        return cells;
    }

    internal static string Quote(string value, char separator) =>
        value.Contains(separator) || value.Contains('"') || value != value.Trim()
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;

    /// <summary>A header cell compared without case, spaces, '_' or '-' ("NPC sell", "npc_sell" → "npcsell").</summary>
    internal static string Key(string header) =>
        new(header.Trim().TrimStart('﻿').Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    internal static string Cell(List<string> cells, int index) => index >= 0 && index < cells.Count ? cells[index] : "";

    /// <summary>A price cell: empty is null; otherwise whole mesos, thousands separators allowed.</summary>
    private static long? Price(List<string> cells, int index, string column, int line, List<string> problems) =>
        Number(Cell(cells, index), column, "mesos", line, problems);

    /// <summary>A whole number, thousands separators allowed ("1.000", "1,000", "1 000"); null when empty or not one.</summary>
    internal static long? Number(string cell, string column, string unit, int line, List<string> problems)
    {
        var raw = cell.Trim();
        if (raw.Length == 0) return null;
        // Thousands separators only between groups of three digits: "1.000" is 1000, "12.5" is a mistake.
        var groups = new string(raw.Where(c => c is not (' ' or ' ' or '_' or '\'')).ToArray()).Split(',', '.');
        var valid = groups.All(g => g.Length > 0 && g.All(char.IsAsciiDigit)) &&
                    (groups.Length == 1 || (groups[0].Length <= 3 && groups.Skip(1).All(g => g.Length == 3)));
        if (valid && long.TryParse(string.Concat(groups), out var value))
            return value;
        problems.Add($"line {line}: {column} \"{raw}\" isn't a whole number of {unit}, left out");
        return null;
    }
}
