using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace MapleTracker.Vision.Imaging;

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public PixelRect ClampTo(int width, int height)
    {
        var x = Math.Clamp(X, 0, width);
        var y = Math.Clamp(Y, 0, height);
        var r = Math.Clamp(Right, 0, width);
        var b = Math.Clamp(Bottom, 0, height);
        return new PixelRect(x, y, r - x, b - y);
    }

    public static PixelRect FromEdges(int left, int top, int right, int bottom) =>
        new(left, top, right - left, bottom - top);
}

/// <summary>A captured image: 32-bit BGRA pixels, rows packed without padding.</summary>
public sealed class Frame(int width, int height, byte[] bgra)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Bgra { get; } = bgra;

    public PixelRect Bounds => new(0, 0, Width, Height);

    public (byte B, byte G, byte R) Pixel(int x, int y)
    {
        var i = (y * Width + x) * 4;
        return (Bgra[i], Bgra[i + 1], Bgra[i + 2]);
    }

    public Frame Crop(PixelRect rect)
    {
        var r = rect.ClampTo(Width, Height);
        var data = new byte[r.Width * r.Height * 4];
        for (var y = 0; y < r.Height; y++)
            System.Buffer.BlockCopy(Bgra, ((r.Y + y) * Width + r.X) * 4, data, y * r.Width * 4, r.Width * 4);
        return new Frame(r.Width, r.Height, data);
    }

    public SoftwareBitmap ToSoftwareBitmap()
    {
        var bmp = new SoftwareBitmap(BitmapPixelFormat.Bgra8, Width, Height, BitmapAlphaMode.Premultiplied);
        bmp.CopyFromBuffer(Bgra.AsBuffer());
        return bmp;
    }

    public static Frame FromSoftwareBitmap(SoftwareBitmap bitmap)
    {
        using var converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var data = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyToBuffer(data.AsBuffer());
        return new Frame(converted.PixelWidth, converted.PixelHeight, data);
    }

    /// <summary>
    /// Saves the frame as a PNG on this PC. Screen captures carry no usable alpha, so it is ignored unless <paramref name="keepAlpha"/>
    /// (a cut-out, whose alpha is straight).
    /// </summary>
    public async Task SavePngAsync(string path, bool keepAlpha = false)
    {
        using var memory = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, memory);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, keepAlpha ? BitmapAlphaMode.Straight : BitmapAlphaMode.Ignore, (uint)Width, (uint)Height, 96, 96, Bgra);
        await encoder.FlushAsync();
        memory.Seek(0);
        var temp = path + ".tmp";
        await using (var file = File.Create(temp))
            await memory.AsStreamForRead().CopyToAsync(file);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Decode a PNG (an item icon from the game data). Alpha is kept as is, not premultiplied: pixels with alpha
    /// below 128 are not part of the icon.
    /// </summary>
    public static async Task<Frame?> FromPngAsync(byte[] png)
    {
        try
        {
            using var memory = new InMemoryRandomAccessStream();
            await memory.WriteAsync(png.AsBuffer());
            memory.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(memory);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight);
            var data = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyToBuffer(data.AsBuffer());
            return new Frame(bitmap.PixelWidth, bitmap.PixelHeight, data);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>Load a screenshot from disk (used by tests and the calibration tool).</summary>
    public static async Task<Frame> LoadAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        return FromSoftwareBitmap(bitmap);
    }
}
