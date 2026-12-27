using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MapleTracker.Core.GameData;

namespace MapleTracker.App.Overlay;

/// <summary>
/// Item icons for the Drops grid, from the game data (the PNG that comes with an item's details), decoded once per
/// item. Only shown in MapleTracker's own windows, and in a session picture the player makes
/// (<see cref="SessionPicturePainter"/>). Use from the UI thread.
/// </summary>
internal sealed class ItemIcons(Func<GameDataStore?> data)
{
    private readonly Dictionary<int, ImageSource?> _byId = new();

    /// <summary>The icon of the item with this name; null without game data, for a name not in it, or until its details arrive.</summary>
    public ImageSource? For(string item)
    {
        if (data() is not { } store || store.Item(item) is not { } known) return null;
        if (_byId.TryGetValue(known.Id, out var icon)) return icon;
        if (store.ItemDetail(known.Id) is not { } detail) return null; // asked for; try again next time
        return _byId[known.Id] = Decode(detail.Icon);
    }

    /// <summary>A PNG at its pixel size, whatever DPI it claims; null when it can't be read.</summary>
    internal static BitmapSource? Decode(byte[]? png)
    {
        if (png is not { Length: > 0 }) return null;
        try
        {
            using var stream = new MemoryStream(png);
            var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            // Draw at the icon's pixel size, whatever DPI the PNG claims.
            var pixels = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
            var stride = pixels.PixelWidth * 4;
            var buffer = new byte[stride * pixels.PixelHeight];
            pixels.CopyPixels(buffer, stride, 0);
            var bitmap = BitmapSource.Create(pixels.PixelWidth, pixels.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, buffer, stride);
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
