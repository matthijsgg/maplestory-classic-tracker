using System.Globalization;
using System.Text;

namespace MapleTracker.Core.Pricing;

/// <summary>One potion or food read from a CSV. Null (or no shops): the file leaves that part as it was.</summary>
/// <param name="Line">The first line it was on (1 is the header), for messages.</param>
/// <param name="Effect">Null when the HP, MP, Buffs and Minutes cells are all empty.</param>
public sealed record ConsumableCsvRow(
    int Line,
    string Name,
    ConsumableKind? Kind,
    ConsumableEffect? Effect,
    long? NpcSellPrice,
    IReadOnlyList<ShopOffer> Shops,
    int? ItemId);

/// <param name="Problems">Lines that were skipped or cells that were ignored, as "line 5: …".</param>
public sealed record ConsumableCsvResult(IReadOnlyList<ConsumableCsvRow> Rows, IReadOnlyList<string> Problems);

/// <summary>
/// The potion and food list as a CSV file. Columns, in any order, with a header row:
/// <list type="bullet">
/// <item><c>Name</c> (required): the item as the game spells it.</item>
/// <item><c>Type</c>: <c>Potion</c> or <c>Food</c>.</item>
/// <item><c>HP</c>, <c>MP</c>: what it restores, a number ("300") or a share of the maximum ("35%"); may be
/// negative ("-200").</item>
/// <item><c>Buffs</c>: stats it raises, as "stat amount" separated by <c>|</c> ("Attack Power +15 | ACC -5"), and
/// <c>Minutes</c>: how long they last.</item>
/// <item><c>NpcSell</c>: what an NPC shop pays you for one: the value of a drop.</item>
/// <item><c>Shops</c>: where it's sold and for how much, as "map: price" separated by <c>|</c>
/// ("Henesys Market: 50 | Ellinia: 48"). The map is the name the minimap shows where the shop stands. An item may
/// also take several lines, one shop each; its shops are then added up.</item>
/// <item><c>ItemId</c>: the game's item id (2000000 is Red Potion), optional.</item>
/// </list>
/// Other columns are ignored. Separators and numbers as in <see cref="PriceCsv"/>.
/// </summary>
public static class ConsumableCsv
{
    public const string NameColumn = "Name", TypeColumn = "Type", HpColumn = "HP", MpColumn = "MP", BuffsColumn = "Buffs",
        MinutesColumn = "Minutes", SellColumn = "NpcSell", ShopsColumn = "Shops", IdColumn = "ItemId";

    private static readonly string[] NameKeys = ["name", "item", "itemname"];
    private static readonly string[] TypeKeys = ["type", "kind", "subtype"];
    private static readonly string[] HpKeys = ["hp"];
    private static readonly string[] MpKeys = ["mp"];
    private static readonly string[] BuffKeys = ["buffs", "buff", "boosts", "stats"];
    private static readonly string[] MinuteKeys = ["minutes", "duration", "min"];
    private static readonly string[] SellKeys = ["npcsell", "npcsellprice", "sell", "sellprice"];
    private static readonly string[] ShopKeys = ["shops", "shop", "soldat", "boughtat"];
    private static readonly string[] IdKeys = ["itemid", "id"];

    /// <summary>Separates the shops, or the buffs, inside one cell.</summary>
    private static readonly char[] ListSeparators = ['|', ';'];

    public static ConsumableCsvResult Parse(string text)
    {
        var problems = new List<string>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var headerIndex = Array.FindIndex(lines, l => l.Trim().Length > 0);
        if (headerIndex < 0) return new ConsumableCsvResult([], ["the file is empty"]);

        var separator = PriceCsv.Separator(lines[headerIndex]);
        var header = PriceCsv.Split(lines[headerIndex], separator).Select(PriceCsv.Key).ToList();
        int Col(string[] keys) => header.FindIndex(keys.Contains);
        int name = Col(NameKeys), type = Col(TypeKeys), hp = Col(HpKeys), mp = Col(MpKeys), buffs = Col(BuffKeys),
            minutes = Col(MinuteKeys), sell = Col(SellKeys), shops = Col(ShopKeys), id = Col(IdKeys);
        if (name < 0)
            return new ConsumableCsvResult([],
                [$"line {headerIndex + 1}: no \"{NameColumn}\" column; the first line must name the columns " +
                 $"({NameColumn},{TypeColumn},{HpColumn},{MpColumn},{NpcSellAndShops})"]);

        // Lines of one item are joined, in the order the items first appear.
        var order = new List<string>();
        var byName = new Dictionary<string, ConsumableCsvRow>(StringComparer.OrdinalIgnoreCase);
        for (var i = headerIndex + 1; i < lines.Length; i++)
        {
            if (lines[i].Trim().Length == 0) continue;
            var line = i + 1;
            var cells = PriceCsv.Split(lines[i], separator);
            var item = PriceCsv.Cell(cells, name).Trim();
            if (item.Length == 0)
            {
                problems.Add($"line {line}: no name, skipped");
                continue;
            }
            var row = new ConsumableCsvRow(line, item,
                Kind(PriceCsv.Cell(cells, type), line, problems),
                Effect(PriceCsv.Cell(cells, hp), PriceCsv.Cell(cells, mp), PriceCsv.Cell(cells, buffs),
                    PriceCsv.Cell(cells, minutes), line, problems),
                PriceCsv.Number(PriceCsv.Cell(cells, sell), SellColumn, "mesos", line, problems),
                Shops(PriceCsv.Cell(cells, shops), line, problems),
                ItemId(PriceCsv.Cell(cells, id), line, problems));

            if (!byName.TryGetValue(item, out var known))
            {
                order.Add(item);
                byName[item] = row;
                continue;
            }
            byName[item] = known with
            {
                Kind = known.Kind ?? row.Kind,
                Effect = known.Effect ?? row.Effect,
                NpcSellPrice = known.NpcSellPrice ?? row.NpcSellPrice,
                Shops = [.. known.Shops, .. row.Shops.Where(s => !known.Shops.Contains(s))],
                ItemId = known.ItemId ?? row.ItemId,
            };
        }
        return new ConsumableCsvResult(order.Select(n => byName[n]).ToList(), problems);
    }

    private const string NpcSellAndShops = SellColumn + "," + ShopsColumn;

    /// <summary>The CSV for these items: one line each, shops and buffs joined with " | ".</summary>
    public static string Write(IEnumerable<ConsumableItem> items, char separator = ',')
    {
        var sb = new StringBuilder();
        sb.AppendJoin(separator, NameColumn, TypeColumn, HpColumn, MpColumn, BuffsColumn, MinutesColumn, SellColumn,
            ShopsColumn, IdColumn).Append("\r\n");
        foreach (var i in items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
        {
            var e = i.Effect;
            sb.AppendJoin(separator,
                PriceCsv.Quote(i.Name, separator),
                i.Kind,
                Restore(e.Hp, e.HpPercent),
                Restore(e.Mp, e.MpPercent),
                PriceCsv.Quote(string.Join(" | ", (e.Buffs ?? []).Select(b => $"{b.Stat} {b.Amount:+0;-0}")), separator),
                e.BuffMinutes,
                i.NpcSellPrice,
                PriceCsv.Quote(string.Join(" | ", i.Shops.Select(s => $"{s.Map}: {s.Price}")), separator),
                i.ItemId).Append("\r\n");
        }
        return sb.ToString();
    }

    private static string Restore(int amount, int percent) =>
        percent != 0 ? $"{percent}%" : amount != 0 ? amount.ToString(CultureInfo.InvariantCulture) : "";

    private static ConsumableKind? Kind(string cell, int line, List<string> problems)
    {
        var raw = cell.Trim();
        if (raw.Length == 0) return null;
        if (Enum.TryParse<ConsumableKind>(raw, ignoreCase: true, out var kind) && Enum.IsDefined(kind)) return kind;
        problems.Add($"line {line}: {TypeColumn} \"{raw}\" isn't Potion or Food, left out");
        return null;
    }

    private static ConsumableEffect? Effect(string hpCell, string mpCell, string buffCell, string minuteCell, int line,
        List<string> problems)
    {
        if (hpCell.Trim().Length + mpCell.Trim().Length + buffCell.Trim().Length + minuteCell.Trim().Length == 0) return null;
        var (hp, hpPct) = Restore(hpCell, HpColumn, line, problems);
        var (mp, mpPct) = Restore(mpCell, MpColumn, line, problems);
        var buffs = new List<StatBuff>();
        foreach (var part in buffCell.Split(ListSeparators).Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            var cut = part.LastIndexOf(' ');
            if (cut > 0 && Signed(part[(cut + 1)..], BuffsColumn, "points", line, problems) is { } amount)
                buffs.Add(new StatBuff(part[..cut].Trim(), (int)amount));
            else if (cut <= 0)
                problems.Add($"line {line}: {BuffsColumn} \"{part}\" isn't \"stat amount\", left out");
        }
        var minutes = PriceCsv.Number(minuteCell, MinutesColumn, "minutes", line, problems);
        return new ConsumableEffect(hp, mp, hpPct, mpPct, buffs.Count > 0 ? buffs : null, (int?)minutes);
    }

    /// <summary>"300" → (300, 0); "35%" → (0, 35); empty → (0, 0).</summary>
    private static (int Amount, int Percent) Restore(string cell, string column, int line, List<string> problems)
    {
        var raw = cell.Trim();
        var percent = raw.EndsWith('%');
        var value = Signed(percent ? raw[..^1] : raw, column, column, line, problems) ?? 0;
        return percent ? (0, (int)value) : ((int)value, 0);
    }

    /// <summary>A whole number with an optional sign ("+50", "-200", "1,500"); null when empty or not one.</summary>
    private static long? Signed(string cell, string column, string unit, int line, List<string> problems)
    {
        var raw = cell.Trim();
        var negative = raw.StartsWith('-') || raw.StartsWith('−');
        var digits = raw.TrimStart('+', '-', '−');
        if (PriceCsv.Number(digits, column, unit, line, problems) is not { } n) return null;
        return negative ? -n : n;
    }

    private static int? ItemId(string cell, int line, List<string> problems)
    {
        var raw = cell.Trim();
        if (raw.Length == 0) return null;
        if (int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return id;
        problems.Add($"line {line}: {IdColumn} \"{raw}\" isn't an item id, left out");
        return null;
    }

    /// <summary>"Henesys Market: 50 | Ellinia: 48".</summary>
    private static List<ShopOffer> Shops(string cell, int line, List<string> problems)
    {
        var shops = new List<ShopOffer>();
        foreach (var part in cell.Split(ListSeparators).Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            var cut = part.LastIndexOf(':');
            var map = cut > 0 ? part[..cut].Trim() : "";
            if (map.Length == 0)
            {
                problems.Add($"line {line}: {ShopsColumn} \"{part}\" isn't \"map: price\", left out");
                continue;
            }
            if (PriceCsv.Number(part[(cut + 1)..], ShopsColumn, "mesos", line, problems) is { } price)
                shops.Add(new ShopOffer(map, price));
        }
        return shops;
    }
}
