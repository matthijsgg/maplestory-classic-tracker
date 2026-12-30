using System.Buffers.Binary;
using System.IO.Compression;

namespace MapleTracker.Core.GameData;

/// <summary>Reads a PNG's pixels for what a platform needs: where a tile's grass becomes solid ground, and whether there is anything to see.</summary>
public static class PngRows
{
    /// <summary>
    /// The first row, from the top, at least <paramref name="share"/> opaque; 0 when the PNG has no alpha channel (all of it is), null when
    /// it can't be read or no row is. Only 8-bit RGBA without interlacing is read pixel by pixel, which is what maplestory.io serves.
    /// </summary>
    public static int? FirstSolidRow(byte[] png, double share = 0.5)
    {
        if (Header(png) is not { } h) return null;
        if (h.Colour is 0 or 2) return 0; // grey or RGB: no alpha
        var y = 0;
        int? found = null;
        if (!Rows(png, h, row =>
            {
                var opaque = 0;
                for (var x = 0; x < h.Width; x++)
                    if (row[x * 4 + 3] >= 128) opaque++;
                if (opaque >= share * h.Width) found = y;
                y++;
                return found is null;
            }))
            return null;
        return found;
    }

    /// <summary>How bright its opaque pixels are on average, 0 to 255 (the brightest of each pixel's red, green and blue); null when it can't be
    /// read or has none.</summary>
    public static double? Brightness(byte[] png)
    {
        if (Header(png) is not { Colour: 6 } h) return null;
        long sum = 0, count = 0;
        if (!Rows(png, h, row =>
            {
                for (var x = 0; x < h.Width; x++)
                {
                    if (row[x * 4 + 3] < 128) continue;
                    sum += Math.Max(row[x * 4], Math.Max(row[x * 4 + 1], row[x * 4 + 2]));
                    count++;
                }
                return true;
            }))
            return null;
        return count > 0 ? (double)sum / count : null;
    }

    private readonly record struct PngHeader(int Width, int Height, byte Depth, byte Colour, byte Interlace);

    private static PngHeader? Header(byte[] png)
    {
        if (png.Length < 33) return null;
        var h = new PngHeader(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)), png[24], png[25], png[28]);
        return h.Width is > 0 and <= MapSceneLoader.MaxImageSide && h.Height is > 0 and <= MapSceneLoader.MaxImageSide ? h : null;
    }

    /// <summary>Gives each row's RGBA bytes, top first, until <paramref name="row"/> says stop; false when it can't be read.</summary>
    private static bool Rows(byte[] png, PngHeader h, Func<byte[], bool> row)
    {
        if (h.Colour != 6 || h.Depth != 8 || h.Interlace != 0) return false;
        try
        {
            using var data = new MemoryStream();
            for (var i = 8; i + 12 <= png.Length;)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(i));
                if (length < 0 || i + 12 + length > png.Length) return false;
                if (png.AsSpan(i + 4, 4).SequenceEqual("IDAT"u8)) data.Write(png, i + 8, length);
                i += 12 + length;
            }
            data.Position = 0;
            using var z = new ZLibStream(data, CompressionMode.Decompress);
            const int bpp = 4;
            var stride = h.Width * bpp;
            var line = new byte[stride];
            var previous = new byte[stride];
            for (var y = 0; y < h.Height; y++)
            {
                var filter = z.ReadByte();
                z.ReadExactly(line);
                for (var x = 0; x < stride; x++)
                {
                    int a = x >= bpp ? line[x - bpp] : 0, b = previous[x], c = x >= bpp ? previous[x - bpp] : 0;
                    line[x] = (byte)(line[x] + filter switch
                    {
                        1 => a,
                        2 => b,
                        3 => (a + b) / 2,
                        4 => Paeth(a, b, c),
                        _ => 0,
                    });
                }
                if (!row(line)) return true;
                (line, previous) = (previous, line);
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException)
        {
            return false;
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
