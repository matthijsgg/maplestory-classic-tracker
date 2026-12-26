using System.Buffers.Binary;
using System.Text;

namespace MapleTracker.Core.Sharing;

/// <summary>Leaves only the picture in a PNG: no text, time, EXIF or other extras an encoder may add.</summary>
public static class PngMetadata
{
    private static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly HashSet<string> Kept = ["IHDR", "PLTE", "tRNS", "sRGB", "gAMA", "IDAT", "IEND"];

    /// <exception cref="InvalidDataException">Not a whole PNG.</exception>
    public static byte[] Remove(byte[] png)
    {
        if (!png.AsSpan().StartsWith(Signature)) throw new InvalidDataException("Not a PNG.");
        using var kept = new MemoryStream(png.Length);
        kept.Write(Signature);
        for (var at = Signature.Length; at + 12 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at)); // the data; length, type and checksum are 12 more
            if (length > png.Length - at - 12) break;
            var type = Encoding.ASCII.GetString(png, at + 4, 4);
            if (Kept.Contains(type)) kept.Write(png, at, (int)length + 12);
            if (type == "IEND") return kept.ToArray(); // and nothing after it
            at += (int)length + 12;
        }
        throw new InvalidDataException("The PNG is cut off.");
    }
}
