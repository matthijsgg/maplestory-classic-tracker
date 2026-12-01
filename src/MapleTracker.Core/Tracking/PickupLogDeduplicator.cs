namespace MapleTracker.Core.Tracking;

/// <summary>
/// The pickup log scrolls: new lines appear at the bottom, older ones move up and fade out. Between two
/// readings, the new reading starts with the tail of the previous one. This finds that overlap, so each
/// message is counted once, even when identical messages (e.g. "mesos (+7)") legitimately repeat.
/// </summary>
public sealed class PickupLogDeduplicator
{
    private List<string> _previous = [];

    /// <summary>Lines top to bottom as read now. Returns the lines that were not on screen last time.</summary>
    public IReadOnlyList<string> Feed(IReadOnlyList<string> current)
    {
        var cur = current.Select(Key).ToList();
        var overlap = 0;
        // Largest k: the last k previous lines equal the first k current lines.
        for (var k = Math.Min(_previous.Count, cur.Count); k > 0; k--)
        {
            var match = true;
            for (var i = 0; i < k && match; i++)
                match = Similar(_previous[_previous.Count - k + i], cur[i]);
            if (match)
            {
                overlap = k;
                break;
            }
        }

        // Lines can also fade out at the top while nothing new arrives: then the whole current list is a
        // contiguous part of the previous list, and nothing is new.
        if (overlap == 0 && cur.Count > 0 && IsSublist(_previous, cur))
            overlap = cur.Count;

        _previous = cur;
        return current.Skip(overlap).ToList();
    }

    public void Reset() => _previous = [];

    private static bool IsSublist(List<string> haystack, List<string> needle)
    {
        for (var start = 0; start + needle.Count <= haystack.Count; start++)
        {
            var ok = true;
            for (var i = 0; i < needle.Count && ok; i++) ok = Similar(haystack[start + i], needle[i]);
            if (ok) return true;
        }
        return false;
    }

    private static string Key(string line) =>
        new(line.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Equal, or nearly equal (OCR may misread a character between frames).</summary>
    private static bool Similar(string a, string b)
    {
        if (a == b) return true;
        if (a.Length == 0 || b.Length == 0) return false;
        // Numbers must match exactly: "(+7)" vs "(+1)" are different pickups.
        if (!new string(a.Where(char.IsAsciiDigit).ToArray()).Equals(new string(b.Where(char.IsAsciiDigit).ToArray())))
            return false;
        var distance = Levenshtein(a, b);
        return distance <= Math.Max(1, Math.Max(a.Length, b.Length) / 8);
    }

    private static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= b.Length; j++)
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length];
    }
}
