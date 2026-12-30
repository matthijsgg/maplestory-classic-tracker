using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MapleTracker.App.Overlay;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Sharing;

namespace MapleTracker.App;

/// <summary>
/// Paints a <see cref="SessionPicture"/> and turns it into a PNG. What is on it, and where, is decided in Core; nothing here comes
/// from the screen. With the map's scenery (<see cref="SessionPicture.Scene"/>), that is behind everything, darkened most behind the
/// text on the left, and the boxes let a little of it through.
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
            var page = new Rect(0, 0, picture.Width, picture.Height);
            dc.DrawRectangle(BrushFor(PictureColor.Background), null, page);
            var scenery = picture.Scene is { } scene ? Scenery(scene, picture.Width, picture.Height) : null;
            if (scenery is not null)
            {
                // Scaled smoothly as a whole: it is painted art, and drawn piece by piece it would show seams.
                var group = new DrawingGroup();
                RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.HighQuality);
                using (var g = group.Open()) g.DrawImage(scenery, page);
                dc.DrawDrawing(group);
                dc.DrawRectangle(Shade(SceneShade), null, page);
                dc.DrawRectangle(new LinearGradientBrush(Shade(TextShade).Color, Shade(0).Color, 0) { EndPoint = new Point(0.7, 0) }, null, page);
            }
            Brush Fill(PictureColor color) => scenery is null ? BrushFor(color) : SeeThrough(color);
            foreach (var element in picture.Elements)
            {
                var bounds = new Rect(element.Bounds.X, element.Bounds.Y, element.Bounds.Width, element.Bounds.Height);
                switch (element)
                {
                    case PictureBox box:
                        const double line = 1.5;
                        if (box.Outlined) bounds.Inflate(-line / 2, -line / 2);
                        dc.DrawRoundedRectangle(Fill(box.Fill), box.Outlined ? new Pen(BrushFor(PictureColor.Line), line) : null, bounds, box.Radius, box.Radius);
                        break;
                    case PictureText { Outlined: true } count:
                        var shape = Line(count.Text, count.Size, true, Brushes.White);
                        var geometry = shape.BuildGeometry(new Point(bounds.X, count.Baseline - shape.Baseline));
                        dc.DrawGeometry(null, CountOutline, geometry);
                        dc.DrawGeometry(Brushes.White, null, geometry);
                        break;
                    case PictureText text:
                        var letters = Line(text.Text, text.Size, text.Bold, BrushFor(text.Color));
                        dc.DrawText(letters, new Point(bounds.X, text.Baseline - letters.Baseline));
                        break;
                    case PictureIcon icon when icons(icon.Item) is { } image:
                        dc.DrawImage(image, bounds);
                        break;
                    case PicturePlatform platform:
                        foreach (var piece in platform.Platform.Pieces)
                            if (SceneImages.GetValue(piece.Image, i => ItemIcons.Decode(i.Png)) is { } tile)
                                dc.DrawImage(tile, new Rect(bounds.X + piece.X * platform.Scale, bounds.Y + piece.Y * platform.Scale,
                                    piece.Image.Width * platform.Scale, piece.Image.Height * platform.Scale));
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

    /// <summary>As the HUD's counts (<see cref="OutlinedText"/>), at the picture's size.</summary>
    private static readonly Pen CountOutline = FrozenPen(new Pen(new SolidColorBrush(Color.FromRgb(16, 16, 16)), 5) { LineJoin = PenLineJoin.Round });

    private static Pen FrozenPen(Pen pen)
    {
        pen.Freeze();
        return pen;
    }

    /// <summary>How much of the window's colour lies over the scenery everywhere, and how much more at the left edge, behind the title.</summary>
    private const double SceneShade = 0.52, TextShade = 0.3;

    /// <summary>How much of the scenery a box hides.</summary>
    private const double BoxCover = 0.82;

    private static SolidColorBrush Shade(double opacity)
    {
        var c = Palette.Window.Color;
        return new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 255), c.R, c.G, c.B));
    }

    /// <summary>A box over the scenery: its colour, a little see-through. Dots, the mark and text stay solid.</summary>
    private static Brush SeeThrough(PictureColor color)
    {
        if (color is not (PictureColor.Surface or PictureColor.IconBack) || BrushFor(color) is not SolidColorBrush solid) return BrushFor(color);
        var brush = new SolidColorBrush(solid.Color) { Opacity = color == PictureColor.Surface ? BoxCover : 0.9 };
        brush.Freeze();
        return brush;
    }

    private static readonly ConditionalWeakTable<SceneImage, BitmapSource?> SceneImages = new();

    /// <summary>The scenery at the size the game draws it (<see cref="MapSceneLayout"/>), every piece at whole pixels; null when nothing of it shows.</summary>
    private static BitmapSource? Scenery(MapScene scene, int width, int height)
    {
        var view = MapSceneLayout.Place(scene, width, height);
        if (view.Pieces.Count == 0) return null;
        byte[] Draw(bool backdrop)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                foreach (var piece in view.Pieces)
                    if ((backdrop || !piece.Backdrop) && SceneImages.GetValue(piece.Image, i => ItemIcons.Decode(i.Png)) is { } image)
                        dc.DrawImage(image, new Rect(piece.X, piece.Y, piece.Image.Width, piece.Image.Height));
            }
            var rendered = new RenderTargetBitmap(view.Width, view.Height, 96, 96, PixelFormats.Pbgra32);
            rendered.Render(visual);
            var drawn = new byte[view.Width * 4 * view.Height];
            rendered.CopyPixels(drawn, view.Width * 4, 0);
            return drawn;
        }
        var stride = view.Width * 4;
        var pixels = Draw(backdrop: true);
        MapSceneLayout.FillBottom(pixels, view.Width, view.Height, view.Pieces.Any(p => p.Backdrop) ? Draw(backdrop: false) : null);
        var bitmap = BitmapSource.Create(view.Width, view.Height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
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
