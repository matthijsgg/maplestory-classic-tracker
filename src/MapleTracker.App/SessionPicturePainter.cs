using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MapleTracker.Core.Sharing;

namespace MapleTracker.App;

/// <summary>
/// Paints a <see cref="SessionPicture"/> and turns it into a PNG. What is on it, and where, is decided in Core; nothing here comes
/// from the screen.
/// </summary>
internal static class SessionPicturePainter
{
    private static readonly FontFamily Font = new("Segoe UI");
    private static readonly Typeface Regular = new(Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Semibold = new(Font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    /// <summary>For <see cref="SessionPictureLayout.Build"/>: the width in the font it is painted with.</summary>
    public static double Measure(string text, double size, bool bold) => Line(text, size, bold, Brushes.White).WidthIncludingTrailingWhitespace;

    /// <summary>One picture pixel per layout unit, whatever the scaling of the screen.</summary>
    /// <param name="characters">A character's picture by its id (<see cref="PictureCharacterImage"/>), drawn at whole pixels.</param>
    public static BitmapSource Paint(SessionPicture picture, Func<string, ImageSource?> icons, Func<string, ImageSource?>? characters = null)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(BrushFor(PictureColor.Background), null, new Rect(0, 0, picture.Width, picture.Height));
            foreach (var element in picture.Elements)
            {
                var bounds = new Rect(element.Bounds.X, element.Bounds.Y, element.Bounds.Width, element.Bounds.Height);
                switch (element)
                {
                    case PictureBox box:
                        const double line = 1.5;
                        if (box.Outlined) bounds.Inflate(-line / 2, -line / 2);
                        dc.DrawRoundedRectangle(BrushFor(box.Fill), box.Outlined ? new Pen(BrushFor(PictureColor.Line), line) : null, bounds, box.Radius, box.Radius);
                        break;
                    case PictureText text:
                        var letters = Line(text.Text, text.Size, text.Bold, BrushFor(text.Color));
                        dc.DrawText(letters, new Point(bounds.X, text.Baseline - letters.Baseline));
                        break;
                    case PictureIcon icon when icons(icon.Item) is { } image:
                        dc.DrawImage(image, bounds);
                        break;
                    case PictureCharacterImage character when characters?.Invoke(character.Id) is { } image:
                        dc.DrawImage(image, bounds);
                        break;
                }
            }
        }
        var bitmap = new RenderTargetBitmap(picture.Width, picture.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        // Without transparency: some programs show a copied picture's see-through pixels black, others white.
        var opaque = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
        opaque.Freeze();
        return opaque;
    }

    /// <summary>The picture as a PNG with nothing else in it (<see cref="PngMetadata"/>).</summary>
    public static byte[] Png(BitmapSource picture)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return PngMetadata.Remove(stream.ToArray());
    }

    private static FormattedText Line(string text, double size, bool bold, Brush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? Semibold : Regular, size, brush, 1.0);

    private static Brush BrushFor(PictureColor color) => color switch
    {
        PictureColor.Background => Palette.Window,
        PictureColor.Surface => Palette.Surface,
        PictureColor.Line => Palette.Line,
        PictureColor.IconBack => Palette.Input,
        PictureColor.TextDim => Palette.TextDim,
        PictureColor.Accent => Palette.Accent,
        PictureColor.OnAccent => Brushes.White, // as Theme.Logo
        PictureColor.Exp => Palette.ExpAccent,
        PictureColor.Profit => Palette.ProfitAccent,
        PictureColor.Mesos => Palette.MesosAccent,
        PictureColor.Kills => Palette.KillsAccent,
        PictureColor.Drops => Palette.DropsAccent,
        _ => Palette.Text,
    };
}
