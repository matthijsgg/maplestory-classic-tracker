using System.Text.RegularExpressions;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// Reads the meso count at the bottom of the inventory window, wherever the window is.
/// Classic draws the count as dark digits in a white field with a small "MESOS" label to its right. The label
/// is too small for OCR on the whole window, but the count is not: numbers in a white field are found first,
/// then the label is looked for right of each, enlarged. A "mesos" word elsewhere (chat, other windows) is
/// never taken for the label, because it has no white number field to its left.
/// </summary>
public sealed partial class InventoryMesoReader(TextFinder ocr)
{
    /// <summary>The "MESOS" label of the inventory, from OCR of the whole window plus enlarged checks.</summary>
    public static async Task<TextWord?> FindLabelAsync(TextFinder ocr, Frame frame, IReadOnlyList<TextLine> lines)
    {
        foreach (var number in lines.Where(l => AmountPattern().IsMatch(l.Text.Replace(" ", ""))))
        {
            if (!InWhiteField(frame, number.Box)) continue;
            var h = Math.Max(8, number.Box.Height);
            var right = PixelRect.FromEdges(number.Box.Right + 1, number.Box.Y - h / 2, number.Box.Right + 8 * h,
                number.Box.Bottom + h / 2).ClampTo(frame.Width, frame.Height);
            // The label is white on blue-grey; in the stretched 1920×1080 mode, shrunk back, it is blurred to light
            // grey (≈ 205 against ≈ 175), so lower thresholds are tried next (195 and below take in the background).
            foreach (var minLuminance in LabelThresholds)
            {
                var found = await ocr.ReadAsync(frame, right, scale: 3, pad: 4,
                    preprocess: f => ImageOps.LightTextToBlackOnWhite(f, minLuminance, maxSaturation: 60));
                if (found.SelectMany(l => l.Words).FirstOrDefault(w => LabelPattern().IsMatch(w.Text)) is { } label)
                    return label;
            }
        }
        return null;
    }

    /// <summary>Where the number is: left of the label, with room above and below (OCR needs a margin).</summary>
    public static PixelRect NumberArea(TextWord label, int frameWidth, int frameHeight)
    {
        var h = Math.Max(8, label.Box.Height);
        return PixelRect.FromEdges(Math.Max(0, label.Box.X - 14 * h), label.Box.Y - 2 * h,
            label.Box.X - 1, label.Box.Bottom + 2 * h).ClampTo(frameWidth, frameHeight);
    }

    public Task<long?> ReadAsync(Frame frame, TextWord label) =>
        ReadAreaAsync(frame.Crop(NumberArea(label, frame.Width, frame.Height)));

    /// <summary>
    /// Read the number from a copy of <see cref="NumberArea"/>. Only a line that is entirely an amount counts,
    /// so a misread such as "zg,ga7" is dropped instead of becoming 7 mesos.
    /// </summary>
    public async Task<long?> ReadAreaAsync(Frame area)
    {
        // Dark digits on white, at their own size, read best with both English and Dutch OCR.
        foreach (var (scale, dark) in new[] { (1, true), (2, true), (2, false) })
        {
            var lines = await ocr.ReadAsync(area, scale: scale, pad: dark ? 4 : 0,
                preprocess: dark ? f => ImageOps.DarkTextToBlackOnWhite(f, maxLuminance: 128) : null);
            var amount = lines
                .Select(l => (Text: DigitLookalikes(l.Text.Replace(" ", "")), Center: l.Box.Y + l.Box.Height / 2))
                .Where(l => AmountPattern().IsMatch(l.Text))
                .OrderBy(l => Math.Abs(l.Center - area.Height / 2)) // the label's row is the middle of the area
                .Select(l => new string(l.Text.Where(char.IsAsciiDigit).ToArray()))
                .FirstOrDefault(d => d.Length <= 11);
            if (amount is not null) return long.Parse(amount);
        }
        return null;
    }


    /// <summary>
    /// The field holds only digits and separators, so letters OCR reads for blurred digits (stretched 1920×1080 mode:
    /// "gz,651" for 92,651) are taken as those digits. A line that isn't an amount after this is still dropped.
    /// </summary>
    private static string DigitLookalikes(string text) =>
        text.Count(char.IsAsciiDigit) * 2 < text.Count(char.IsLetterOrDigit)
            ? text
            : new string(text.Select(c => c switch
            {
                'g' or 'q' => '9',
                'z' or 'Z' => '2',
                'S' or 's' => '5',
                'O' or 'o' or 'D' => '0',
                'I' or 'l' or '|' => '1',
                'B' => '8',
                _ => c,
            }).ToArray());

    private static readonly int[] LabelThresholds = [230, 210, 200];

    /// <summary>
    /// Dark text on a white field. The field is only a few rows taller than the digits (about 3 white rows above
    /// them, 1 below), so: one of the rows just above the text is (nearly) all white, or most of the box around the
    /// text is. The first holds up in the stretched mode, where the blurred digits grey half of the box.
    /// </summary>
    private static bool InWhiteField(Frame frame, PixelRect box)
    {
        for (var y = box.Y - 4; y < box.Y; y++)
            if (WhiteShare(frame, PixelRect.FromEdges(box.X, y, box.Right, y + 1)) >= 0.8) return true;
        return WhiteShare(frame, PixelRect.FromEdges(box.X - 2, box.Y - 2, box.Right + 2, box.Bottom + 2)) >= 0.6;
    }

    private static double WhiteShare(Frame frame, PixelRect area)
    {
        var r = area.ClampTo(frame.Width, frame.Height);
        if (r.IsEmpty) return 0;
        int white = 0, total = 0;
        for (var y = r.Y; y < r.Bottom; y++)
        for (var x = r.X; x < r.Right; x++)
        {
            var i = (y * frame.Width + x) * 4;
            int b = frame.Bgra[i], g = frame.Bgra[i + 1], red = frame.Bgra[i + 2];
            if (Math.Min(red, Math.Min(g, b)) >= 215) white++;
            total++;
        }
        return white / (double)total;
    }

    [GeneratedRegex(@"^mesos?$", RegexOptions.IgnoreCase)]
    private static partial Regex LabelPattern();

    /// <summary>A whole OCR line that is only an amount: "0", "980", "29,987", "1.234.567".</summary>
    [GeneratedRegex(@"^(?:\d{1,3}(?:[.,]\d{3})+|\d{1,10})$")]
    private static partial Regex AmountPattern();
}
