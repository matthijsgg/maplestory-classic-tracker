using System.Globalization;

namespace MapleTracker.Core.Parsing;

/// <summary>Amounts typed by the player, as the game and the overlay write them: "5M", "2.5m", "200k", "1,000,000".</summary>
public static class AmountText
{
    /// <summary>A positive amount, or false. K, M and B (any case) multiply by a thousand, million, billion.</summary>
    public static bool TryParse(string? text, out double amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim().Replace(",", "").Replace(" ", "").Replace("_", "");
        var factor = 1d;
        switch (char.ToUpperInvariant(t[^1]))
        {
            case 'K': factor = 1e3; t = t[..^1]; break;
            case 'M': factor = 1e6; t = t[..^1]; break;
            case 'B': factor = 1e9; t = t[..^1]; break;
        }
        if (!double.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) || n <= 0) return false;
        amount = Math.Round(n * factor);
        return amount > 0;
    }
}
