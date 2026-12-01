using System.Text.RegularExpressions;

namespace MapleTracker.Core.Parsing;

public enum PickupKind
{
    Mesos,
    Item,
    Exp,
}

public sealed record PickupEvent(PickupKind Kind, long Amount, string? ItemName = null, string? Tab = null);

/// <summary>
/// Message patterns for the pickup log. They are settings, not code, because the live client's wording
/// may differ from the playtest and old-GMS screenshots these defaults were written from.
/// Each pattern uses named groups: <c>amount</c> (mesos/EXP/quantity), <c>item</c> and optionally <c>tab</c>.
/// </summary>
public sealed class PickupPatterns
{
    public List<string> Mesos { get; set; } =
    [
        @"gained\s+mesos\s*\(\s*\+?\s*(?<amount>[\d.,]+)\s*\)",
    ];

    public List<string> Items { get; set; } =
    [
        // Classic playtest: "Charm of the Undead (+1) earned (Etc)" (exact live wording still to be confirmed)
        @"^(?:You\s+have\s+gained\s+)?(?<item>[A-Za-z'][\w' :\-\.]*?)\s*(?:\(\s*\+?\s*(?<amount>\d+)\s*\)|[x×]\s*(?<amount>\d+))?\s*earned\.?\s*(?:\((?<tab>[A-Za-z\-]+)\))?",
        // Old GMS: "You have gained an item (Red Potion)" / "You have gained items (Red Potion x 3)"
        @"gained\s+(?:an\s+)?items?\s*\((?<item>[^)]+?)(?:\s*[x×]\s*(?<amount>\d+))?\)",
    ];

    public List<string> Exp { get; set; } =
    [
        @"(?:gained\s+experience|received\s+EXP)\s*\(\s*\+?\s*(?<amount>[\d.,]+)\s*\)",
    ];
}

public sealed class PickupLogParser
{
    private readonly (PickupKind Kind, Regex Regex)[] _patterns;

    public PickupLogParser(PickupPatterns? patterns = null)
    {
        patterns ??= new PickupPatterns();
        _patterns = patterns.Mesos.Select(p => (PickupKind.Mesos, Compile(p)))
            .Concat(patterns.Exp.Select(p => (PickupKind.Exp, Compile(p))))
            .Concat(patterns.Items.Select(p => (PickupKind.Item, Compile(p))))
            .ToArray();
    }

    private static Regex Compile(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    public PickupEvent? Parse(string line)
    {
        var text = Normalize(line);
        foreach (var (kind, regex) in _patterns)
        {
            Match m;
            try
            {
                m = regex.Match(text);
            }
            catch (RegexMatchTimeoutException)
            {
                continue;
            }
            if (!m.Success) continue;

            var amountText = m.Groups["amount"].Success ? m.Groups["amount"].Value : "";
            var digits = new string(amountText.Where(char.IsAsciiDigit).ToArray());
            switch (kind)
            {
                case PickupKind.Item:
                    var item = m.Groups["item"].Value.Trim(' ', '.', ':', '-');
                    if (item.Length < 2) continue;
                    var qty = digits.Length is > 0 and <= 5 ? long.Parse(digits) : 1;
                    var tab = m.Groups["tab"].Success ? m.Groups["tab"].Value : null;
                    return new PickupEvent(PickupKind.Item, qty, item, tab);
                default:
                    if (digits.Length is 0 or > 12) continue;
                    return new PickupEvent(kind, long.Parse(digits));
            }
        }
        return null;
    }

    /// <summary>Undo the most common OCR slips in this font before matching.</summary>
    public static string Normalize(string line) =>
        Regex.Replace(line, @"\s+", " ").Trim()
            .Replace("YOLI", "You", StringComparison.Ordinal)
            .Replace("Y0u", "You", StringComparison.Ordinal);
}
