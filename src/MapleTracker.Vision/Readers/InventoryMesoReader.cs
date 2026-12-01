using System.Text.RegularExpressions;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// Reads the meso count at the bottom of the inventory window, wherever the window is.
/// The "meso"/"mesos" label is found first, and the number left of it is read.
/// UNVERIFIED on Classic World: the only inventory screenshot available is from 2007 GMS at 640×480,
/// which is too small to read. Needs a live screenshot with the inventory open.
/// </summary>
public sealed partial class InventoryMesoReader(TextFinder ocr)
{
    /// <summary>The "meso" label, ignoring pickup messages such as "You have gained mesos (+19)".</summary>
    public static TextWord? FindLabel(IReadOnlyList<TextLine> lines) =>
        lines.Where(l => !l.Text.Contains('(') && !l.Text.Contains("gain", StringComparison.OrdinalIgnoreCase))
            .SelectMany(l => l.Words).FirstOrDefault(w => LabelPattern().IsMatch(w.Text));

    /// <summary>Where the number is: left of the label.</summary>
    public static PixelRect NumberArea(TextWord label, int frameWidth, int frameHeight)
    {
        var h = Math.Max(8, label.Box.Height);
        return PixelRect.FromEdges(Math.Max(0, label.Box.X - 14 * h), label.Box.Y - h / 3,
            label.Box.X - 1, label.Box.Bottom + h / 3).ClampTo(frameWidth, frameHeight);
    }

    public Task<long?> ReadAsync(Frame frame, TextWord label) =>
        ReadAreaAsync(frame.Crop(NumberArea(label, frame.Width, frame.Height)));

    /// <summary>Read the number from a copy of <see cref="NumberArea"/>.</summary>
    public async Task<long?> ReadAreaAsync(Frame area)
    {
        var lines = await ocr.ReadAsync(area, scale: 3);
        foreach (var line in lines.OrderByDescending(l => l.Box.Right))
        {
            var m = NumberPattern().Match(line.Text.Replace(" ", ""));
            if (!m.Success) continue;
            var digits = new string(m.Value.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length is > 0 and <= 11) return long.Parse(digits);
        }
        return null;
    }

    [GeneratedRegex(@"^mesos?$", RegexOptions.IgnoreCase)]
    private static partial Regex LabelPattern();

    [GeneratedRegex(@"\d{1,3}(?:[.,]\d{3})*|\d+")]
    private static partial Regex NumberPattern();
}
