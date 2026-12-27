using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MapleTracker.Core.Characters;
using MapleTracker.Core.Sharing;

namespace MapleTracker.App;

/// <summary>
/// The characters' pictures (characters\{id}.png), decoded once per picture taken. Only shown in MapleTracker's own windows, and on a session
/// picture when the player ticks it. Use from the UI thread.
/// </summary>
internal sealed class CharacterImages(CharacterBook book)
{
    private readonly Dictionary<string, (DateTimeOffset? Taken, BitmapSource? Image)> _cache = new();

    /// <summary>The picture of the character with this id; null without one.</summary>
    public BitmapSource? For(string id)
    {
        if (book.Get(id) is not { PictureTaken: { } taken }) return null;
        if (_cache.TryGetValue(id, out var cached) && cached.Taken == taken) return cached.Image;
        var image = Decode(book.PicturePath(id));
        _cache[id] = (taken, image);
        return image;
    }

    /// <summary>What a session picture needs to know about the character with this id.</summary>
    public PictureCharacter? Describe(string id) =>
        book.Get(id) is not { } c ? null : new PictureCharacter(c.Id, For(c.Id) is { } image ? new IconSize(image.PixelWidth, image.PixelHeight) : null, c.Name);

    private static BitmapSource? Decode(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            // At its pixel size, whatever DPI the PNG claims.
            var pixels = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            var stride = pixels.PixelWidth * 4;
            var buffer = new byte[stride * pixels.PixelHeight];
            pixels.CopyPixels(buffer, stride, 0);
            var bitmap = BitmapSource.Create(pixels.PixelWidth, pixels.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, buffer, stride);
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException
                                       or InvalidOperationException)
        {
            return null;
        }
    }
}
