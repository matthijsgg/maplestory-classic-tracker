namespace MapleTracker.Core.Parsing;

/// <summary>
/// Comparing text read from the screen. '?' is a character the reader didn't recognise; it may also stand for
/// two narrow letters read as one ("Bran?" for "Branch").
/// </summary>
public static class FuzzyText
{
    public static int Unknown(string? s) => s?.Count(c => c == '?') ?? int.MaxValue;

    /// <summary>How much of a name was read: known letters, minus unknown characters.</summary>
    public static int Quality(string s) => s.Count(char.IsLetter) - Unknown(s);

    /// <summary>
    /// Whether two readings can be the same name: letters match ignoring case and look-alikes (l, I, 1), and '?' (on either side)
    /// stands for one or two characters. With <paramref name="allowCutStart"/>, one may also be the other
    /// from a word on: the start of a line hidden behind scenery ("Bran??" for "Tree Branch"). That needs at
    /// least 4 known letters, so a short fragment doesn't join any item that happens to end like it.
    /// </summary>
    public static bool SameName(string a, string b, bool allowCutStart = false)
    {
        a = a.Trim();
        b = b.Trim();
        if (a.Length == 0 || b.Length == 0) return false;
        if (Match(a, b, 0)) return true;
        if (!allowCutStart) return false;
        return CutMatch(a, b) || CutMatch(b, a);
    }

    /// <summary><paramref name="part"/> matches <paramref name="whole"/> from one of its later words on.</summary>
    private static bool CutMatch(string part, string whole)
    {
        if (part.Count(char.IsLetter) < 4) return false;
        for (var k = 1; k < whole.Length; k++)
            if (whole[k - 1] == ' ' && whole[k] != ' ' && Match(part, whole, k))
                return true;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="part"/> can be the end of <paramref name="whole"/> cut anywhere, even inside a word: the
    /// start of a line hidden behind scenery ("iece" for "Pumpkin Piece", "l Skin" for "Jr. Necki Skin", with its "i"
    /// read as "l"). Needs 3 known letters; a fragment fits many names, so this is only for telling apart the few
    /// items of one session.
    /// </summary>
    public static bool EndOf(string part, string whole)
    {
        part = part.Trim();
        whole = whole.Trim();
        if (part.Count(char.IsLetter) < 3 || part.Length >= whole.Length) return false;
        for (var k = 1; k < whole.Length; k++)
            if (Match(part, whole, k))
                return true;
        return false;
    }

    /// <summary>Letters the pickup log's font draws alike: l, I, i, 1 and |.</summary>
    private static char Fold(char c) => c is 'l' or 'L' or 'I' or 'i' or '1' or '|' ? 'i' : char.ToUpperInvariant(c);

    private static bool Match(string a, string b, int bStart)
    {
        int n = a.Length, m = b.Length;
        var reach = new bool[n + 1, m + 1];
        reach[0, bStart] = true;
        for (var i = 0; i < n; i++)
        for (var j = bStart; j < m; j++)
        {
            if (!reach[i, j]) continue;
            if (a[i] == '?')
            {
                reach[i + 1, j + 1] = true;
                if (j + 2 <= m) reach[i + 1, j + 2] = true;
            }
            if (b[j] == '?')
            {
                reach[i + 1, j + 1] = true;
                if (i + 2 <= n) reach[i + 2, j + 1] = true;
            }
            if (Fold(a[i]) == Fold(b[j])) reach[i + 1, j + 1] = true;
        }
        return reach[n, m];
    }

    /// <summary>Letters, digits and '?', lower case: what is compared of a line.</summary>
    public static string Key(string line) =>
        new(PickupLogParser.Normalize(line).Where(c => char.IsLetterOrDigit(c) || c == '?').Select(char.ToLowerInvariant).ToArray());

    /// <summary>
    /// Whether two readings can be the same line of text: few edits apart, where '?' matches anything.
    /// Numbers must agree: one may lack digits the other has ("+1??" and "+14"), but "+6" is not "+4".
    /// </summary>
    public static bool SimilarLine(string a, string b)
    {
        var (ka, kb) = (Key(a), Key(b));
        if (ka.Length == 0 || kb.Length == 0) return false;
        var (da, db) = (Digits(ka), Digits(kb));
        if (da.Length > 0 && db.Length > 0 && !IsSubsequence(da, db) && !IsSubsequence(db, da)) return false;
        return Distance(ka, kb) <= Math.Max(2, Math.Max(ka.Length, kb.Length) * 3 / 10);
    }

    private static string Digits(string s) => new(s.Where(char.IsAsciiDigit).ToArray());

    private static bool IsSubsequence(string small, string big)
    {
        var i = 0;
        foreach (var c in big)
            if (i < small.Length && small[i] == c) i++;
        return i == small.Length;
    }

    /// <summary>Edit distance in which '?' on either side matches any one character for free.</summary>
    public static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var same = a[i - 1] == b[j - 1] || a[i - 1] == '?' || b[j - 1] == '?';
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + (same ? 0 : 1));
            }
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length];
    }
}

/// <summary>
/// Map names read from the minimap. OCR reads the "I" of "Hunting Ground I" as I, l or 1, and sometimes
/// loses the space before it ("Groundl"): those readings are the same map.
/// </summary>
public static class MapNames
{
    public static string Key(string name) =>
        new(name.Where(char.IsLetterOrDigit)
            .Select(c => c is 'l' or 'L' or '1' or '|' ? 'i' : char.ToLowerInvariant(c)).ToArray());

    public static bool Same(string a, string b) => Key(a) == Key(b);

    /// <summary>
    /// Whether a minimap reading counts: a new map counts once it is read twice out of the last three reads (OCR now
    /// and then drops an "I", or reads one name two ways by turns: "Sleepywoorl", "Sleepywoot", "Sleepywoorl").
    /// Readings are compared by <paramref name="key"/>: the <see cref="Key"/> of the reading as the game data spells
    /// it, so differently garbled readings of one map count together.
    /// </summary>
    /// <param name="keys">The last readings' keys, newest last; kept up to date here.</param>
    public static bool Confirmed(List<string> keys, string key)
    {
        var confirmed = keys.Contains(key);
        keys.Add(key);
        if (keys.Count > 2) keys.RemoveAt(0);
        return confirmed;
    }

    /// <summary>Of two readings of one map, the better spelling: OCR loses spaces more often than it adds them.</summary>
    public static string Better(string current, string candidate) =>
        candidate.Count(c => c == ' ') > current.Count(c => c == ' ') ? candidate : current;

    public static readonly IEqualityComparer<string> Comparer = new KeyComparer();

    private sealed class KeyComparer : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => x is null || y is null ? x == y : Key(x) == Key(y);
        public int GetHashCode(string s) => Key(s).GetHashCode(StringComparison.Ordinal);
    }
}
