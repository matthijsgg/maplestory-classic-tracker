using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// The NPC shop window (docs/MAPLESTORY-IO-PLAN.md, step 8). For now only found, by its "LEAVE STORE" and "BUY ITEM"
/// buttons, so diagnostics can save a frame of it the first time it opens in a session (<c>shop-window</c>): reading
/// its rows and prices is built from those frames.
/// </summary>
public static class ShopWindowReader
{
    /// <summary>Whether any line read from the whole frame is one of the shop window's buttons.</summary>
    public static bool IsOpen(IReadOnlyList<TextLine> lines) => lines.Any(l => IsButton(l.Text));

    /// <summary>"LEAVE STORE" or "BUY ITEM", as OCR reads them: case, spaces and a look-alike letter or two don't matter.</summary>
    public static bool IsButton(string text)
    {
        var letters = new string(text.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray())
            .Replace('0', 'O').Replace('1', 'I').Replace('L', 'I').Replace('5', 'S');
        return letters.Contains("IEAVESTORE") || letters.Contains("BUYITEM");
    }
}
