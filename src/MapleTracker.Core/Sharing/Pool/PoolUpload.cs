using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace MapleTracker.Core.Sharing.Pool;

/// <summary>
/// One upload body (docs/shared-data/CONTRACT.md, section 1), serialized once: these bytes are what the preview shows and
/// what is sent (gzipped on the way). Never rebuilt.
/// </summary>
/// <param name="Body">Compact UTF-8 JSON.</param>
/// <param name="Session">When the session it comes from started (local only: not in the body).</param>
public sealed record PoolUpload(byte[] Body, DateTimeOffset Session, int Stretches, int Maps)
{
    /// <summary>The same bytes, indented for reading. Nothing is added, left out or reordered.</summary>
    public string Pretty() => PrettyOf(Body);

    /// <summary>A body's bytes indented for reading (a queued one's, read back from its file).</summary>
    public static string PrettyOf(byte[] body)
    {
        using var doc = JsonDocument.Parse(body);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            doc.WriteTo(writer);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The body's "job" (a job key), null when it has none.</summary>
    public static string? JobOf(byte[] body)
    {
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("job", out var j) && j.ValueKind == JsonValueKind.String ? j.GetString() : null;
    }

    /// <summary>Its size gzipped, as it goes over the network.</summary>
    public int GzipLength => GzipLengthOf(Body);

    public static int GzipLengthOf(byte[] body)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(body);
        return (int)output.Length;
    }
}
