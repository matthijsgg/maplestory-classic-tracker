using System.Drawing;
using System.Drawing.Imaging;
using MapleTracker.Vision.Diagnostics;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;

/// <summary>
/// Contact sheets of a pickup-log recording, for writing its truth.json: for every read whose lines changed,
/// the log's bottom three rows (each new message appears at the bottom row once), doubled in size, with the
/// read's number and what the replay read and counted beside them.
/// </summary>
internal static class RecordingSheet
{
    private const int Rows = 3, Scale = 2, Width = 330, PerPage = 25, Gutter = 70, TextWidth = 460;

    public static List<string> Draw(IReadOnlyList<PickupReplay.Step> steps, string prefix)
    {
        var picked = new List<PickupReplay.Step>();
        string? previous = null;
        foreach (var s in steps)
        {
            var text = string.Join("|", s.Lines.Select(l => $"{l.Row}:{l.Text}"));
            if (s.Lines.Count > 0 && s.Crop is not null && (text != previous || s.Counted.Count > 0)) picked.Add(s);
            previous = text;
        }

        var pages = new List<string>();
        var bandHeight = Rows * ShadowTextLines.LinePitch + 4;
        using var font = new Font("Consolas", 11, GraphicsUnit.Pixel);
        for (var p = 0; p * PerPage < picked.Count; p++)
        {
            var chunk = picked.Skip(p * PerPage).Take(PerPage).ToList();
            var entryHeight = bandHeight * Scale + 6;
            using var bmp = new Bitmap(Gutter + Width * Scale + TextWidth, entryHeight * chunk.Count);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(40, 40, 40));
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                for (var i = 0; i < chunk.Count; i++)
                {
                    var s = chunk[i];
                    var y0 = i * entryHeight;
                    var bottomRow = s.Lines.Max(l => l.Row);
                    var top = s.RowTop(bottomRow - (Rows - 1)) - 2;
                    var crop = s.Crop!;
                    var band = crop.Crop(PixelRect.FromEdges(Math.Max(0, crop.Width - Width), Math.Max(0, top),
                        crop.Width, Math.Min(crop.Height, top + bandHeight)));
                    using (var piece = ToBitmap(band))
                        g.DrawImage(piece, Gutter, y0, band.Width * Scale, band.Height * Scale);
                    g.DrawString($"#{s.Record.Index}\n{s.Record.At:HH:mm:ss}", font, Brushes.White, 4, y0 + 4);
                    var lines = s.Lines.OrderBy(l => l.Row).TakeLast(Rows).Select(l => $"{l.Row}: {l.Text}");
                    var counted = s.Counted.Select(MapleTracker.Core.Diagnostics.PickupScore.Describe).ToList();
                    var note = string.Join("\n", lines) + (counted.Count > 0 ? "\n=> " + string.Join(", ", counted) : "");
                    g.DrawString(note, font, Brushes.Gainsboro, Gutter + Width * Scale + 8, y0 + 2);
                    g.DrawLine(Pens.DimGray, 0, y0 + entryHeight - 3, bmp.Width, y0 + entryHeight - 3);
                }
            }
            var path = $"{prefix}-{p + 1:00}.png";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            bmp.Save(path, ImageFormat.Png);
            pages.Add(path);
        }
        return pages;
    }

    internal static Bitmap ToBitmap(Frame f)
    {
        var bmp = new Bitmap(f.Width, f.Height, PixelFormat.Format32bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, f.Width, f.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        for (var y = 0; y < f.Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(f.Bgra, y * f.Width * 4, data.Scan0 + y * data.Stride, f.Width * 4);
        bmp.UnlockBits(data);
        return bmp;
    }
}
