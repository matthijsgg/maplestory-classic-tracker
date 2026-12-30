namespace MapleTracker.Core.Parsing;

/// <summary>
/// Snaps an item name read from the pickup log to the real name it is a reading of, out of a list of known names
/// (the price book, imported potions and food, the monster list's drops). See ITEM-NAMES-PLAN, part C0.
/// <para>
/// The distance is an edit distance in quarters: a letter that matches costs nothing, '?' stands for one or two
/// letters for free, a letter this pixel font confuses with another ("BI0e" for "Blue", "rn" for "m") costs a
/// quarter, a missing or extra space or punctuation mark a half and any other letter a whole. Only look-alikes are
/// cheap, so names that differ in a real letter ("Blue Snail Shell", "Red Snail Shell") stay far apart.
/// </para>
/// </summary>
public static class ItemNameMatcher
{
    // Costs, in quarters.
    private const int LookAlike = 1, Gap = 2, Edit = 4, CutStart = 1, CutEnd = 2, EmptyUnknown = 1;

    /// <summary>The closest must beat the second closest by this much.</summary>
    private const int Margin = Edit;

    /// <summary>
    /// The known name <paramref name="reading"/> is a reading of; null when none fits well enough, or two fit
    /// about equally.
    /// </summary>
    public static string? Snap(string reading, IEnumerable<string> names)
    {
        var read = Clean(reading, out var cutShort);
        var known = Known(read);
        if (known < 3) return null;

        var budget = 3 + Edit * (known / 8);
        // A reading starting mid-word: '?', a small letter, or an I that is the "i" or "l" of a cut word ("Ie Flour").
        var cutAnywhere = known >= 5 && (read[0] is '?' or 'I' || char.IsLower(read[0]));
        // The game cuts names only at their end: a reading that starts with a capital (not an I) is the name's start.
        // Only a reading whose first letters were lost starts at a later word.
        var cutAtWord = known >= 4 && !(char.IsUpper(read[0]) && read[0] != 'I');
        // The game cuts a name by its width, so a long reading may be one, however many of its letters were read.
        var cutEnd = cutShort || read.Count(c => c != ' ') >= 10;

        string? best = null;
        int bestCost = int.MaxValue, second = int.MaxValue;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // a name in two lists is one name
        foreach (var raw in names)
        {
            var name = raw.Trim();
            if (name.Length == 0 || !seen.Add(name)) continue;
            if (string.Equals(name, reading.Trim(), StringComparison.OrdinalIgnoreCase)) return name;
            var cost = Cost(read, name, cutAnywhere, cutAtWord, cutEnd, Math.Min(second, budget + Margin));
            if (cost < bestCost)
            {
                (second, bestCost, best) = (bestCost, cost, name);
            }
            else if (cost < second)
            {
                second = cost;
            }
        }
        return best is not null && bestCost <= budget && second - bestCost >= Margin ? best : null;
    }

    /// <summary>
    /// The item of this session that <paramref name="reading"/> is a reading of, out of the few picked up so far: looser
    /// than <see cref="Snap"/>, which chooses among thousands of names. A real letter wrong per five read is allowed
    /// ("Oranqe Potiorr", "??ooder Bgard", "Blate" for "Slate"), and the closest needs to beat the next by only half a
    /// letter. Two items that fit about as well ("?r?e ?tion": Orange or Blue Potion) still give null.
    /// </summary>
    public static string? SnapAmong(string reading, IEnumerable<string> sessionItems)
    {
        var read = Clean(reading, out var cutShort);
        var known = Known(read);
        if (known < 4) return null;
        var budget = 3 + Edit * (known / 5);
        var cutAnywhere = read[0] is '?' or 'I' || char.IsLower(read[0]);
        var cutEnd = cutShort || read.Count(c => c != ' ') >= 10;
        var lastWord = read.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1].Length;
        string? best = null;
        int bestCost = int.MaxValue, second = int.MaxValue;
        foreach (var item in sessionItems.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // An item that was itself a poor reading is no name to snap to.
            if (item.Contains('?')) continue;
            // A last word longer than any of the item's: another item that starts alike ("?ree ?ranches", "Tree Branch").
            if (lastWord > item.Split(' ').Max(w => w.Length) + 1) continue;
            var cost = Cost(read, item, cutAnywhere, cutAtWord: true, cutEnd, Math.Min(second, budget + Gap));
            if (cost < bestCost) (second, bestCost, best) = (bestCost, cost, item);
            else if (cost < second) second = cost;
        }
        return best is not null && bestCost <= budget && second - bestCost >= Gap ? best : null;
    }

    /// <summary>
    /// Whether no name of <paramref name="everyName"/> is closer to <paramref name="reading"/> than <paramref name="chosen"/>
    /// is. Snapping among the items likely here may break a tie, never overrule the letters: "Blu? Jester" is no Brown
    /// Jester, however likely that one is on the map (2026-12-23: one Blue Jester counted as a Brown and a Pink one).
    /// </summary>
    public static bool NoneCloser(string reading, string chosen, IEnumerable<string> everyName)
    {
        var read = Clean(reading, out var cutShort);
        if (read.Length == 0) return true;
        var cutAnywhere = read[0] is '?' or 'I' || char.IsLower(read[0]);
        var cutEnd = cutShort || read.Count(c => c != ' ') >= 10;
        var cost = Cost(read, chosen.Trim(), cutAnywhere, cutAtWord: true, cutEnd);
        if (cost == 0) return true;
        foreach (var name in everyName)
        {
            var n = name.Trim();
            if (n.Length == 0 || string.Equals(n, chosen.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (Cost(read, n, cutAnywhere, cutAtWord: true, cutEnd, cost - 1) < cost) return false;
        }
        return true;
    }

    /// <summary>
    /// The <paramref name="count"/> known names closest to <paramref name="reading"/> (by the same distance as <see cref="Snap"/>,
    /// with no budget or margin): candidates for a closer look at the pixels. A reading may have lost its first letters.
    /// </summary>
    public static IReadOnlyList<string> Closest(string reading, IEnumerable<string> names, int count)
    {
        var read = Clean(reading, out var cutShort);
        if (Known(read) < 2) return [];
        var cutAnywhere = read[0] is '?' or 'I' || char.IsLower(read[0]);
        var cutEnd = cutShort;
        var best = new List<(string Name, int Cost)>(count + 1);
        var limit = int.MaxValue;
        foreach (var name in names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var cost = Cost(read, name, cutAnywhere, cutAtWord: true, cutEnd, limit);
            if (cost >= limit) continue;
            var at = best.FindIndex(b => b.Cost > cost);
            best.Insert(at < 0 ? best.Count : at, (name, cost));
            if (best.Count > count) best.RemoveAt(count);
            if (best.Count == count) limit = best[^1].Cost + 1;
        }
        return best.Select(b => b.Name).ToList();
    }

    /// <summary>
    /// Whether <paramref name="reading"/> reads as one of <paramref name="names"/> from a later word on clearly better than any
    /// of them from its start: the line's first words were hidden behind scenery, even though what was read starts with a
    /// capital. 2026-12-29: "Curse Eye Tail" with "Curse" behind a tree trunk read as "Eye Tail", and only names as wide as
    /// that were drawn, so "Emerald" was taken for it 67 times in one evening.
    /// </summary>
    public static bool StartsAtLaterWord(string reading, IEnumerable<string> names)
    {
        var read = Clean(reading, out var cutShort);
        var known = Known(read);
        if (known < 4) return false;
        var cutEnd = cutShort || read.Count(c => c != ' ') >= 10;
        int fromStart = int.MaxValue, fromWord = int.MaxValue;
        foreach (var name in names.Select(n => n.Trim()).Where(n => n.Length > 0))
        {
            fromStart = Math.Min(fromStart, Cost(read, name, cutAnywhere: false, cutAtWord: false, cutEnd));
            fromWord = Math.Min(fromWord, Cost(read, name, cutAnywhere: false, cutAtWord: true, cutEnd));
        }
        // A wrong letter in six or so ("Eve Tail") still reads as that name's end.
        var budget = 3 + Edit * Math.Max(1, known / 6);
        return fromWord <= budget && fromWord + Edit <= fromStart;
    }

    /// <summary>Letters and digits read, '?' not counted.</summary>
    private static int Known(string s) => s.Count(char.IsLetterOrDigit);

    /// <summary>
    /// The reading trimmed, and cut at a "..." (the game's mark for a name too long to show). The cut-off
    /// "Green Mushraa... HI" is compared as "Green Mushraa", allowed to stop short of the name's end. Dots between
    /// letters are no such mark: "Jr..Necki Skin" is "Jr. Necki Skin" with its space read as a dot.
    /// </summary>
    private static string Clean(string reading, out bool cutShort)
    {
        var s = reading.Trim();
        cutShort = false;
        for (var dots = s.IndexOf("..", StringComparison.Ordinal); dots > 0; dots = s.IndexOf("..", dots + 1, StringComparison.Ordinal))
        {
            var end = dots;
            while (end < s.Length && s[end] == '.') end++;
            if (end < s.Length && char.IsLetterOrDigit(s[end])) continue;
            cutShort = true;
            s = s[..dots];
            break;
        }
        return s.Trim(' ', '.');
    }

    /// <summary>
    /// Weighted edit distance from <paramref name="read"/> to <paramref name="name"/>, in quarters. Stops early
    /// (returning something over <paramref name="limit"/>) once every alignment costs more than that.
    /// </summary>
    internal static int Cost(string read, string name, bool cutAnywhere, bool cutAtWord, bool cutEnd, int limit = int.MaxValue)
    {
        var a = read.ToLowerInvariant();
        var b = name.ToLowerInvariant();
        int n = a.Length, m = b.Length;
        const int inf = int.MaxValue / 2;
        // d[i, j]: the cheapest way to read a[..i] as b[start..j].
        var d = new int[n + 1, m + 1];
        for (var i = 0; i <= n; i++)
        for (var j = 0; j <= m; j++)
            d[i, j] = inf;
        d[0, 0] = 0;
        // A cut start: the reading begins somewhere inside the name.
        for (var j = 1; j < m; j++)
            if (cutAnywhere || cutAtWord && b[j - 1] == ' ' && b[j] != ' ')
                d[0, j] = CutStart;

        for (var i = 0; i <= n; i++)
        {
            var rowMin = inf;
            for (var j = 0; j <= m; j++)
            {
                var here = d[i, j];
                if (here >= inf) continue;
                rowMin = Math.Min(rowMin, here);
                // A letter of the name that wasn't read.
                if (j < m) Relax(d, i, j + 1, here + GapCost(b[j]));
                if (i == n) continue;
                // A letter read that isn't in the name.
                Relax(d, i + 1, j, here + (a[i] == '?' ? EmptyUnknown : GapCost(a[i])));
                if (a[i] == '?')
                {
                    if (j < m) Relax(d, i + 1, j + 1, here);
                    if (j + 1 < m) Relax(d, i + 1, j + 2, here);
                    continue;
                }
                if (j < m) Relax(d, i + 1, j + 1, here + Substitute(a[i], b[j]));
                // Two letters read as one, or one as two.
                if (i + 1 < n && j < m && Pair(a, i, 2, b, j, 1)) Relax(d, i + 2, j + 1, here + LookAlike);
                if (j + 1 < m && Pair(b, j, 2, a, i, 1)) Relax(d, i + 1, j + 2, here + LookAlike);
                if (i + 1 < n && j + 1 < m && Pair(a, i, 2, b, j, 2)) Relax(d, i + 2, j + 2, here + LookAlike);
            }
            if (rowMin > limit) return rowMin;
        }

        var cost = d[n, m];
        if (cutEnd)
            for (var j = 1; j < m; j++)
                cost = Math.Min(cost, d[n, j] + CutEnd);
        return cost;
    }

    private static void Relax(int[,] d, int i, int j, int cost)
    {
        if (cost < d[i, j]) d[i, j] = cost;
    }

    private static int GapCost(char c) => char.IsLetterOrDigit(c) ? Edit : Gap;

    private static int Substitute(char read, char real)
    {
        if (read == real) return 0;
        if (Group(read) is { } g && g == Group(real)) return LookAlike;
        if (read is 'u' && real is 'o' || read is 'o' or '0' && real is 'u') return LookAlike; // blurred, stretched mode
        return char.IsLetterOrDigit(read) || char.IsLetterOrDigit(real) ? Edit : Gap;
    }

    /// <summary>Single characters this pixel font draws alike (lower case).</summary>
    private static int? Group(char c) => c switch
    {
        'l' or 'i' or '1' or '|' or '!' => 1,
        '0' or 'o' => 2,
        'g' or 'q' or '9' => 3,
        's' or '5' => 4,
        'b' or '8' => 5,
        _ => null,
    };

    /// <summary>
    /// Letter groups read as other letter groups: "rn" for "m", "aa" for "oo", a U broken at the bottom into
    /// its stem and its hook ("Charm of the IJ..." for "Charm of the U..."), and "ri" run together into an n
    /// ("Aquamanne Ore" for "Aquamarine Ore").
    /// </summary>
    private static readonly (string, string)[] Pairs =
        [("rn", "m"), ("cl", "d"), ("vv", "w"), ("aa", "oo"), ("ij", "u"), ("lj", "u"), ("ri", "n")];

    /// <summary>Whether <paramref name="x"/> at <paramref name="xi"/> and <paramref name="y"/> at <paramref name="yi"/> are a look-alike pair, either way round.</summary>
    private static bool Pair(string x, int xi, int xLen, string y, int yi, int yLen)
    {
        var xs = x.AsSpan(xi, xLen);
        var ys = y.AsSpan(yi, yLen);
        foreach (var (p, q) in Pairs)
            if (xs.SequenceEqual(p) && ys.SequenceEqual(q) || xs.SequenceEqual(q) && ys.SequenceEqual(p))
                return true;
        return false;
    }
}
