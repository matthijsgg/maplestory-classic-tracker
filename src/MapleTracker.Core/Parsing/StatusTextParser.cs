using System.Text.RegularExpressions;

namespace MapleTracker.Core.Parsing;

/// <summary>
/// Parses status-bar text as produced by the glyph reader, e.g. <c>EXP.23.785[69.30%]</c> or <c>HP[332/562]</c>.
/// '?' marks a glyph that could not be read. Thousands separators are ignored ('.' and ',' look alike in the
/// game font); the EXP percentage always has two decimals, so its separator is not needed either.
/// <para>The brackets are lime green and, in the game's 1920×1080 mode (its picture shrunk back to 1366×768), can
/// come out as '?': <c>?P5.581?11.82%?</c>, <c>HP?753/974?</c>. A '?' is taken as a bracket only where nothing
/// else fits: the EXP percentage must then read in full as <c>12.34%</c>, and a ratio must have its slash.</para>
/// <para>When a level needs about 1M EXP or more, the game leaves the number out: <c>EXP.[58.47%]</c>.</para>
/// </summary>
public static partial class StatusTextParser
{
    /// <summary>
    /// The EXP field. Exp is null when the bar shows only a percentage. That is never read from a number that couldn't
    /// be: the label's P must be followed by the opening bracket, with nothing between but separators.
    /// </summary>
    public static (long? Exp, decimal Percent)? ParseExp(string text)
    {
        foreach (Match m in ExpPattern().Matches(text))
        {
            if ((m.Groups["open"].Value == "?" || m.Groups["close"].Value == "?") &&
                !(m.Groups["sign"].Value == "%" && FullPercent().IsMatch(m.Groups["pct"].Value))) continue;
            var expDigits = Digits(m.Groups["exp"].Value);
            var pctDigits = Digits(m.Groups["pct"].Value);
            if (expDigits.Length is 0 or > 15 || pctDigits.Length is < 3 or > 5) continue;
            var exp = long.Parse(expDigits);
            var pct = decimal.Parse(pctDigits) / 100m;
            if (pct > 100m) continue;
            return (exp, pct);
        }
        if (PercentOnlyPattern().Match(text) is { Success: true } only &&
            decimal.Parse(Digits(only.Groups["pct"].Value)) / 100m is <= 100m and var percent)
            return (null, percent);
        return null;
    }

    /// <summary>
    /// A bar with only a percentage in the 1920×1080 mode. A read with a higher ink cut-off shows the label, but the bracket after it as a '?'
    /// (<c>?P?58.47%?</c>), which may be a digit; one with a lower ink cut-off shows the bracket, but not the label
    /// (<c>[58.47%]</c>). Together they are certain: one glyph between the label and the percentage, and it is the bracket.
    /// </summary>
    public static decimal? ParsePercentOnly(string highCut, string lowCut) =>
        LabelThenUnread().Match(highCut) is { Success: true } label && BracketedPercent().Match(lowCut) is { Success: true } bracketed &&
        Digits(label.Groups["pct"].Value) == Digits(bracketed.Groups["pct"].Value) &&
        decimal.Parse(Digits(label.Groups["pct"].Value)) / 100m is <= 100m and var percent
            ? percent
            : null;

    public static (int Current, int Max)? ParseRatio(string text) =>
        ParseRatios(text).Cast<(int, int)?>().FirstOrDefault();

    public static IEnumerable<(int Current, int Max)> ParseRatios(string text)
    {
        foreach (Match m in RatioPattern().Matches(text))
        {
            if ((m.Groups["open"].Value == "?" || m.Groups["close"].Value == "?") && m.Groups["sep"].Value != "/") continue;
            var cur = Digits(m.Groups["cur"].Value);
            var max = Digits(m.Groups["max"].Value);
            if (cur.Length is 0 or > 7 || max.Length is 0 or > 7) continue;
            int c = int.Parse(cur), x = int.Parse(max);
            if (x == 0 || c > x) continue;
            yield return (c, x);
        }
    }

    private static string Digits(string s) => new(s.Where(char.IsAsciiDigit).ToArray());

    // The EXP number must be whole: "3.?47[6.87%]" (a digit unreadable) is not EXP 47, nor "?3.785[69.30%]" EXP 785.
    [GeneratedRegex(@"(?<![\d?])(?<![\d?][.,])(?<exp>\d[\d.,]*)(?<open>[\[?])(?<pct>\d[\d.,]*)(?<sign>[%?]?)(?<close>[\]?])")]
    private static partial Regex ExpPattern();

    // Nothing checks this percentage, as the number does in the other format, so it must be read in full, and its opening
    // bracket for certain: a '?' there may be a digit.
    [GeneratedRegex(@"P[.,\s]*\[(?<pct>\d{1,3}[.,]\d\d)%[\]?]")]
    private static partial Regex PercentOnlyPattern();

    [GeneratedRegex(@"P[.,\s]*\?(?<pct>\d{1,3}[.,]\d\d)%[\]?]")]
    private static partial Regex LabelThenUnread();

    [GeneratedRegex(@"\[(?<pct>\d{1,3}[.,]\d\d)%[\]?]")]
    private static partial Regex BracketedPercent();

    [GeneratedRegex(@"^\d{1,3}[.,]\d\d$")]
    private static partial Regex FullPercent();

    // The slash is tiny at low resolutions and is sometimes read as '%' or '?'; inside [a?b] it can only be a slash.
    // A '?' bracket must not follow a digit: in "[7?3/974]" the '?' is an unreadable digit, not a bracket.
    [GeneratedRegex(@"(?<open>\[|(?<![\d.,])\?)(?<cur>\d[\d.,]*)(?<sep>[/%?])(?<max>\d[\d.,]*)(?<close>[\]?])")]
    private static partial Regex RatioPattern();
}
