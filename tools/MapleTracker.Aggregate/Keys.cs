using System.Text;

namespace MapleTracker.Aggregate;

/// <summary>Keys for aggregates and URLs (CONTRACT §0).</summary>
public static class Keys
{
    /// <summary>
    /// The name lowercased, every run of characters other than a–z and 0–9 turned into one "-", trimmed of "-".
    /// "Forest Up North IX" → "forest-up-north-ix". A name with nothing left gives "x".
    /// </summary>
    public static string Slug(string name)
    {
        var sb = new StringBuilder(name.Length);
        var dash = false;
        foreach (var c in name.ToLowerInvariant())
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (dash && sb.Length > 0) sb.Append('-');
                dash = false;
                sb.Append(c);
            }
            else
            {
                dash = true;
            }
        }
        return sb.Length == 0 ? "x" : sb.ToString();
    }

    /// <summary>
    /// Keys for a set of names: when two names give the same key, the later one in name order (ordinal) gets "-2", "-3", …
    /// (skipping any key another name already has).
    /// </summary>
    public static IReadOnlyDictionary<string, string> For(IEnumerable<string> names)
    {
        var sorted = names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var natural = sorted.Select(Slug).ToHashSet(StringComparer.Ordinal);
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in sorted)
        {
            var key = Slug(name);
            if (!taken.Add(key))
            {
                var n = 2;
                while (natural.Contains($"{key}-{n}") || taken.Contains($"{key}-{n}")) n++;
                key = $"{key}-{n}";
                taken.Add(key);
            }
            result[name] = key;
        }
        return result;
    }
}
