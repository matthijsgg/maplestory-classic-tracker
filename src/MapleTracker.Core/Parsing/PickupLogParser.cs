using System.Text.RegularExpressions;

namespace MapleTracker.Core.Parsing;

public enum PickupKind
{
    Mesos,
    Item,
    Exp,

    /// <summary>
    /// The party bonus: "Bonus EXP for PARTY (+2)", a yellow line right under the EXP line of a kill shared with the
    /// party (yours or a party member's).
    /// </summary>
    ExpBonus,

    /// <summary>
    /// A kill by a party member: "You received EXP (+15)" like <see cref="Exp"/>, but in yellow. Never parsed from text
    /// alone; <see cref="Tracking.PickupLogTracker"/> gives it to an EXP line read in yellow.
    /// </summary>
    ExpPartner,
}

/// <param name="SureName">
/// For an item: its name was read for certain, every letter recognised or drawn names fitting it clearly better than any
/// other (<see cref="Tracking.PickupLogLine.WeakName"/>). Only a sure name is taken for an item not expected on the map.
/// </param>
/// <param name="Guess">
/// For an item: the known name that, drawn, fit the line's pixels best, sure or not (<see cref="Tracking.PickupLogLine.NameGuess"/>).
/// Not a name to count by, but the same for every reading of one line, however differently its letters read.
/// </param>
public sealed record PickupEvent(PickupKind Kind, long Amount, string? ItemName = null, string? Tab = null, bool SureName = false,
    string? Guess = null);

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
        // Classic: "Maple Leaf x1 earned. (Etc)", "Green Mushroo... x1 earned. (Etc)"; playtest:
        // "Charm of the Undead (+1) earned (Etc)". The quantity is required, so a half-read line is no drop.
        // '?' is a character the glyph reader doesn't know yet ("?ree ?ranch ?1 earned. (Etc)"): the name
        // may contain some (see PickupLogParser), and the x before the quantity may be one or two of them.
        @"^(?:You\s+have\s+gained\s+)?(?<item>[A-Za-z'?][\w' :\-\.?]*?)\s*(?:\(\s*\+?\s*(?<amount>\d+)\s*\)|(?:[x×]|\?{1,2})\s*(?<amount>\d+))\s*earned\.?\s*(?:\((?<tab>[A-Za-z\-?]+)\))?",
        // Old GMS: "You have gained an item (Red Potion)" / "You have gained items (Red Potion x 3)"
        @"gained\s+(?:an\s+)?items?\s*\((?<item>[^)]+?)(?:\s*[x×]\s*(?<amount>\d+))?\)",
    ];

    public List<string> Exp { get; set; } =
    [
        // "EXP" with any 1–3 characters for the X, which the pickup glyph reader sometimes splits in two.
        @"(?:gained\s+experience|received\s+E\S{1,3}P)\s*\(\s*\+?\s*(?<amount>[\d.,]+)\s*\)",
    ];

    /// <summary>
    /// The yellow party bonus line, "Bonus EXP for PARTY (+2)" in Classic (seen 2026-12-04). These defaults also accept
    /// "Party Bonus (+4)" and "(+4) Party Bonus" (not an item "Bonus Box (+1) earned"). Checked before <see cref="Exp"/>.
    /// </summary>
    public List<string> BonusExp { get; set; } =
    [
        @"bonus\b[^()]{0,24}\(\s*\+?\s*(?<amount>[\d.,]+)\s*\)(?!\s*earned)",
        @"^\(\s*\+\s*(?<amount>[\d.,]+)\s*\)\s*(?:party\s+)?bonus",
        ..PartyEnd,
    ];

    /// <summary>
    /// Classic's bonus line by its end, "for PARTY (+2)", when "Bonus" was lost (2026-12-06, a party of three: "?or PAR? (+2)",
    /// "Bonu ? EXP for PAR? (+2)", "P??r PAR? (+4)"). No other message has "for" or "PAR" before its amount.
    /// </summary>
    private static readonly string[] PartyEnd =
    [
        @"(?:\bf\S?[r?]|\?or|\?\?r)\s*P[A?][R?]\S{0,3}\s*\(\s*\+\s*(?<amount>\d{1,3})\s*\)\s*\W?$",
        @"\bPAR\S{0,3}\s*\(\s*\+\s*(?<amount>\d{1,3})\s*\)\s*\W?$",
    ];

    /// <summary>Earlier default patterns, replaced by the current defaults when settings are loaded.</summary>
    private static readonly Dictionary<string, string> Replaced = new()
    {
        [@"^(?:You\s+have\s+gained\s+)?(?<item>[A-Za-z'][\w' :\-\.]*?)\s*(?:\(\s*\+?\s*(?<amount>\d+)\s*\)|[x×]\s*(?<amount>\d+))\s*earned\.?\s*(?:\((?<tab>[A-Za-z\-]+)\))?"] =
            new PickupPatterns().Items[0],
        [@"^(?:You\s+have\s+gained\s+)?(?<item>[A-Za-z'][\w' :\-\.]*?)\s*(?:\(\s*\+?\s*(?<amount>\d+)\s*\)|[x×]\s*(?<amount>\d+))?\s*earned\.?\s*(?:\((?<tab>[A-Za-z\-]+)\))?"] =
            new PickupPatterns().Items[0],
        [@"(?:gained\s+experience|received\s+EXP)\s*\(\s*\+?\s*(?<amount>[\d.,]+)\s*\)"] = new PickupPatterns().Exp[0],
    };

    /// <summary>
    /// Settings files keep the patterns they were saved with. Patterns that are an earlier default are
    /// replaced by the current one; patterns the user changed are left alone.
    /// </summary>
    public void Upgrade()
    {
        foreach (var list in new[] { Mesos, Items, Exp })
            for (var i = 0; i < list.Count; i++)
                if (Replaced.TryGetValue(list[i], out var current)) list[i] = current;
        // Patterns added to the bonus line's defaults later, for settings that still have the first default.
        BonusExp ??= new PickupPatterns().BonusExp;
        if (BonusExp.Contains(new PickupPatterns().BonusExp[0]))
            foreach (var added in PartyEnd)
                if (!BonusExp.Contains(added)) BonusExp.Add(added);
    }
}

public sealed class PickupLogParser
{
    private readonly (PickupKind Kind, Regex Regex)[] _patterns;

    public PickupLogParser(PickupPatterns? patterns = null)
    {
        patterns ??= new PickupPatterns();
        _patterns = patterns.Mesos.Select(p => (PickupKind.Mesos, Compile(p)))
            .Concat((patterns.BonusExp ?? []).Select(p => (PickupKind.ExpBonus, Compile(p))))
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
                    if (ItemName(m.Groups["item"].Value) is not { } item) continue;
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

    /// <summary>
    /// Messages the log shows that are no pickup, as the game words them: lines to recognise and then ignore (not an
    /// unread line, no "pickup-unrecognized" screenshot). Compared without spaces and punctuation.
    /// </summary>
    private static readonly string[] Dismissed = ["youcantgetanymoreitems"];

    /// <summary>
    /// Whether a line is a known message that is no pickup ("You can't get anymore items." when the inventory is full),
    /// also as the glyph reader misreads it: an m read as "rn" ("anyrnore iterns"), letters unknown ("car?? ge? anymo?e"),
    /// or its first word lost behind scenery. A few letters may differ, the more the longer the line.
    /// </summary>
    public static bool IsDismissed(string line)
    {
        // The raw reading, not Normalize's: its word repair turns a garbled "car??" into a pickup word ("earned").
        var key = new string(line.Where(c => char.IsLetterOrDigit(c) || c == '?').Select(char.ToLowerInvariant).ToArray())
            .Replace("rn", "m", StringComparison.Ordinal);
        if (key.Count(char.IsLetter) < 10) return false;
        foreach (var message in Dismissed)
            // From any letter on, as long as two thirds of the message are left (its start can be hidden).
            for (var cut = 0; cut <= message.Length / 3; cut++)
            {
                var rest = message[cut..];
                if (FuzzyText.Distance(key, rest) <= Math.Max(2, rest.Length / 7)) return true;
            }
        return false;
    }

    /// <summary>
    /// The item name, or null if too little of it was read (fewer than three letters). Leading words without letters are scenery in
    /// front of the line ("?'' '?? Maple Leaf"). Characters the glyph reader doesn't know yet come out as
    /// '?': a name with a few ("?ree ?ranch") still counts, as long as most of it are letters.
    /// </summary>
    private static string? ItemName(string raw)
    {
        var all = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // A garbled name can be repaired into the message's own word ("??r?le" → "earned", see RepairWords): no name
        // holds it, so what comes before it is scenery or a lost line, not the item.
        var lastWord = Array.FindLastIndex(all, w => string.Equals(w.Trim('.', '\'', '?'), "earned", StringComparison.OrdinalIgnoreCase));
        var words = all.Skip(lastWord + 1).SkipWhile(w => !w.Any(char.IsLetter));
        var name = string.Join(' ', words).Trim(' ', '.', ':', '-');
        // A quote straight after the last letter is a faint letter caught by its top only ("Gold ?r'" for
        // "Gold Ore" as the line fades): keep its place as an unknown letter, so the name can still be matched.
        if (name.Length >= 2 && name[^1] == '\'' && char.IsLetter(name[^2])) name = name[..^1] + '?';
        name = name.Trim(' ', '.', ':', '-', '\'');
        var letters = name.Count(char.IsLetter);
        // Two letters ("re", "?le") can be the end of too many names to count as one.
        return letters >= 3 && letters >= 2 * name.Count(c => c == '?') ? name : null;
    }

    /// <summary>Undo the most common OCR slips in this font before matching.</summary>
    public static string Normalize(string line) =>
        RepairExpLine(RepairWords(RepairAmount(Regex.Replace(line, @"\s+", " ").Trim()
            .Replace("YOLI", "You", StringComparison.Ordinal)
            .Replace("Y0u", "You", StringComparison.Ordinal)
            .Replace("rnesos", "mesos", StringComparison.Ordinal)))); // an m read as "rn"

    /// <summary>
    /// The amount at a line's end, "(+22)", as the glyph reader can get it wrong when lines crowd (2026-12-05): the
    /// bracket read as '?' ("?+22)"), the plus as a quote ("('9)", "( '9)"), a 1 as l or I ("(+ l 3)"). Rewritten
    /// as "(+N)". A '?' where a digit or the plus could be ("(+?6)", "(?56)", "?22)") stays: it can't be told apart.
    /// </summary>
    private static string RepairAmount(string line)
    {
        var m = AmountAtEnd.Match(line);
        if (!m.Success) return line;
        var open = m.Groups["open"].Value;
        var plus = m.Groups["plus"].Value.Replace(" ", "");
        if (open == "?" && plus != "+" || open == "(" && plus is not ("+" or "'")) return line;
        var digits = new string(m.Groups["num"].Value.Where(c => c != ' ').Select(c => c is 'l' or 'I' or '|' ? '1' : c).ToArray());
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit) || !m.Groups["num"].Value.Any(char.IsAsciiDigit)) return line;
        return line[..m.Index].TrimEnd() + " (+" + digits + ")";
    }

    private static readonly Regex AmountAtEnd = new(@"(?<open>[(?])\s*(?<plus>[+'](?:\s*')?)?\s*(?<num>[\dlI|](?:\s?[\dlI|])*)\s*\)\s*['.]?$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    /// <summary>
    /// "You received EXP (+56)" read in pieces as lines crowd: "?'ou re? eived EXP (+56)", "?e? e??e? E??P (+22)",
    /// "You received E? (+9)". A line ending in an amount, whose last word before it can be EXP (E, X or P with
    /// '?' for the rest) and whose one or two words before that can be "received" ('?' for any letter), is that
    /// message. Party bonus, meso and item lines have other words there, so they are left alone.
    /// </summary>
    private static string RepairExpLine(string line)
    {
        if (Regex.IsMatch(line, @"bonus|mesos|earned|\bfor\b", RegexOptions.IgnoreCase)) return line;
        var m = ExpAtEnd.Match(line);
        if (!m.Success) return line;
        var exp = m.Groups["exp"].Value;
        if (!exp.Any(c => c is 'E' or 'X' or 'P') || exp[0] is not ('E' or '?')) return line;
        var words = m.Groups["before"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var take = 1; take <= Math.Min(2, words.Length); take++)
        {
            var word = string.Concat(words[^take..]).Trim('\'', '.').ToLowerInvariant();
            if (word.Length is >= 7 and <= 9 && word.Count(char.IsLetter) >= 3 && FuzzyText.Distance(word, "received") <= 1)
                return "You received EXP (+" + m.Groups["amount"].Value + ")";
        }
        return line;
    }

    private static readonly Regex ExpAtEnd = new(@"^(?<before>.*?)\s(?<exp>[EXP?'.]{1,4})\s*\(\+(?<amount>\d+)\)$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    /// <summary>The fixed words the message patterns need ("You have" is optional in all of them).</summary>
    private static readonly string[] MessageWords = ["gained", "mesos", "received", "EXP", "earned", "bonus"];

    /// <summary>
    /// Repairs the fixed words of the messages when the reader lost a letter or two ("?ceived", "ga?ned",
    /// "EX?", "?nesos", "uained"), so the line still matches; one unreadable letter used to lose the whole line.
    /// Only words with an unknown character ('?') are repaired, or long ones a single letter off, and short
    /// ones ("EXP") only letter for letter, so item names ("Meso Sack", "?o?s") are left alone. Words with
    /// digits (amounts, "x1") are never touched.
    /// </summary>
    private static string RepairWords(string line)
    {
        // An item line ("Orange Potion x1 earned. (Use)") has none of the other messages' words: a garbled item name
        // ("?ra?ge Potion") must not be "repaired" into one of them ("gained Potion", 2026-12-06).
        // Likewise the bonus line's "PARTY" read as "PAR??" is no "earned".
        var words = ItemQuantity.IsMatch(line) ? ItemWords : BonusLine.IsMatch(line) ? BonusWords : MessageWords;
        return Regex.Replace(line, @"[^\s(]+", m => RepairWord(m.Value, words));
    }

    private static readonly string[] ItemWords = ["earned"], BonusWords = ["bonus", "EXP"];

    /// <summary>"for PARTY" before the amount: the party bonus line.</summary>
    private static readonly Regex BonusLine = new(@"(?:\bf\S?[r?]|\?or)\s*P[A?][R?]|\bPAR",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    /// <summary>The quantity of an item line, "x1" (its x may be read as '?').</summary>
    private static readonly Regex ItemQuantity = new(@"(?:^|\s)(?:[x×]|\?{1,2})\s*\d{1,5}\s+\S*e\S*\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    private static string RepairWord(string token, string[] messageWords)
    {
        if (token.Any(char.IsAsciiDigit)) return token;
        var word = token.Trim('\'', '"', '`', '.');
        if (word.Length == 0) return token;
        var unknown = word.Contains('?');
        foreach (var kw in messageWords)
        {
            if (string.Equals(word, kw, StringComparison.OrdinalIgnoreCase)) return kw;
            if (word.Count(char.IsLetter) < (kw.Length + 1) / 2) continue;
            if (kw.Length < 5)
            {
                if (unknown && word.Length == kw.Length && FuzzyText.Distance(word.ToUpperInvariant(), kw) == 0) return kw;
                continue;
            }
            var allowed = unknown ? (kw.Length >= 6 ? 2 : 1) : word.Length >= 6 && kw.Length >= 6 ? 1 : 0;
            if (allowed == 0) continue;
            if (FuzzyText.Distance(word.ToLowerInvariant(), kw.ToLowerInvariant()) <= allowed) return kw;
        }
        return token;
    }
}
