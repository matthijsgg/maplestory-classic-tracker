using System.Text.RegularExpressions;

namespace MapleTracker.Core.Parsing;

/// <summary>
/// Parses status-bar text as produced by the glyph reader, e.g. <c>EXP.23.785[69.30%]</c> or <c>HP[332/562]</c>.
/// '?' marks a glyph that could not be read. Thousands separators are ignored ('.' and ',' look alike in the
/// game font); the EXP percentage always has two decimals, so its separator is not needed either.
/// </summary>
public static partial class StatusTextParser
{
    public static (long Exp, decimal Percent)? ParseExp(string text)
    {
        foreach (Match m in ExpPattern().Matches(text))
        {
            var expDigits = Digits(m.Groups["exp"].Value);
            var pctDigits = Digits(m.Groups["pct"].Value);
            if (expDigits.Length is 0 or > 15 || pctDigits.Length is < 3 or > 5) continue;
            var exp = long.Parse(expDigits);
            var pct = decimal.Parse(pctDigits) / 100m;
            if (pct > 100m) continue;
            return (exp, pct);
        }
        return null;
    }

    public static (int Current, int Max)? ParseRatio(string text) =>
        ParseRatios(text).Cast<(int, int)?>().FirstOrDefault();

    public static IEnumerable<(int Current, int Max)> ParseRatios(string text)
    {
        foreach (Match m in RatioPattern().Matches(text))
        {
            var cur = Digits(m.Groups["cur"].Value);
            var max = Digits(m.Groups["max"].Value);
            if (cur.Length is 0 or > 7 || max.Length is 0 or > 7) continue;
            int c = int.Parse(cur), x = int.Parse(max);
            if (x == 0 || c > x) continue;
            yield return (c, x);
        }
    }

    private static string Digits(string s) => new(s.Where(char.IsAsciiDigit).ToArray());

    // The EXP number must be whole: "3.?47[6.87%]" (a digit unreadable) is not EXP 47.
    [GeneratedRegex(@"(?<![\d?])(?<!\?[.,])(?<exp>\d[\d.,]*)\[(?<pct>\d[\d.,]*)[%?]?\]")]
    private static partial Regex ExpPattern();

    // The slash is tiny at low resolutions and is sometimes read as '%' or '?'; inside [a?b] it can only be a slash.
    [GeneratedRegex(@"\[(?<cur>\d[\d.,]*)[/%?](?<max>\d[\d.,]*)\]")]
    private static partial Regex RatioPattern();
}
