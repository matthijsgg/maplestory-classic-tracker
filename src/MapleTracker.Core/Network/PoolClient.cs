using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MapleTracker.Core.Network;

/// <param name="RetryAfter">From a 429's <c>Retry-After</c>; null otherwise.</param>
/// <param name="Body">The server's answer, at most <see cref="PoolClient.MaxAnswerBytes"/>.</param>
public sealed record PoolAnswer(HttpStatusCode Status, string Body, TimeSpan? RetryAfter = null);

/// <param name="ETag">The answer's ETag, to send back as <c>If-None-Match</c> next time.</param>
/// <param name="Body">The file (200 only); empty otherwise.</param>
public sealed record PoolFile(HttpStatusCode Status, string Body, string? ETag);

/// <summary>
/// Sends shared counts (docs/shared-data/CONTRACT.md, section 1), and fetches everyone's totals back (section 4.2 and 4.8),
/// and nothing else. Apart from
/// <see cref="GatedHttpClient"/>, which stays GET-only, this is the only code that may send anything, and a test checks
/// that no other file can POST or DELETE.
/// <list type="bullet">
/// <item>One host: <see cref="PoolEndpoint.Current"/>. While that is null (not live) <see cref="Create"/> gives no client,
/// so nothing can be sent.</item>
/// <item>Two fixed requests that send: <c>POST /api/v1/contributions</c> and <c>DELETE /api/v1/installs/{id}</c>. HTTPS only (a local
/// Worker in Debug builds), redirects never followed, no cookies.</item>
/// <item>One that asks: <c>GET /data/v1/{file}</c> for the files in <see cref="DataFiles"/> only, with <c>If-None-Match</c>, no secret
/// and no body (<see cref="GetDataAsync"/>).</item>
/// <item>The body is gzipped and capped (<see cref="MaxBodyBytes"/>, <see cref="MaxGzipBytes"/>); the only header beyond the
/// content's is the install's secret.</item>
/// </list>
/// </summary>
public sealed partial class PoolClient : IDisposable
{
    public const string ContributionsPath = "api/v1/contributions";
    public const string InstallsPath = "api/v1/installs/";
    public const string DataPath = "data/v1/";

    /// <summary>The only files <see cref="GetDataAsync"/> may ask for: everyone's totals, for the app (CONTRACT §4.2, §4.8).</summary>
    public static IReadOnlyList<string> DataFiles { get; } = ["drop-rates.json", "training.json"];

    /// <summary>The largest totals file taken; anything larger is refused unread.</summary>
    public const int MaxDataBytes = 8 * 1024 * 1024;

    /// <summary>The contract's caps: decompressed and compressed.</summary>
    public const int MaxBodyBytes = 256 * 1024, MaxGzipBytes = 64 * 1024;

    public const int MaxAnswerBytes = 64 * 1024;

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>The status of a request that got no answer: no connection, or <see cref="Timeout"/>.</summary>
    public const HttpStatusCode NotReached = 0;

    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly string _userAgent;

    /// <summary>A client for <see cref="PoolEndpoint.Current"/>, or null when sharing isn't live (nothing can be sent).</summary>
    public static PoolClient? Create(string userAgent) =>
        PoolEndpoint.Current is { } baseUri
            ? new PoolClient(baseUri, new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli,
            }, userAgent)
            : null;

    internal PoolClient(Uri baseUri, HttpMessageHandler handler, string userAgent)
    {
        if (!PoolEndpoint.IsValidBase(baseUri))
            throw new NetworkPolicyException($"Blocked: {baseUri} is not a place shared counts may go.");
        _base = baseUri;
        _userAgent = userAgent;
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout, MaxResponseContentBufferSize = MaxAnswerBytes };
    }

    /// <summary>The host it sends to, for the Sharing page.</summary>
    public string Host => _base.Authority;

    /// <summary><c>POST /api/v1/contributions</c>: one upload body, exactly these bytes, gzipped.</summary>
    public async Task<PoolAnswer> SendAsync(string secret, byte[] body, CancellationToken ct = default)
    {
        CheckSecret(secret);
        if (body.Length is 0 or > MaxBodyBytes || body[0] != (byte)'{')
            throw new NetworkPolicyException($"An upload must be one JSON object of at most {MaxBodyBytes} bytes.");
        var gzip = Gzip(body);
        if (gzip.Length > MaxGzipBytes)
            throw new NetworkPolicyException($"An upload must be at most {MaxGzipBytes} bytes gzipped.");

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_base, ContributionsPath));
        var content = new ByteArrayContent(gzip);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        content.Headers.ContentEncoding.Add("gzip");
        request.Content = content;
        return await SendAsync(request, secret, ct).ConfigureAwait(false);
    }

    /// <summary><c>DELETE /api/v1/installs/{id}</c>: everything this install shared is deleted on the server.</summary>
    public async Task<PoolAnswer> DeleteInstallAsync(string installId, string secret, CancellationToken ct = default)
    {
        if (!InstallIdPattern().IsMatch(installId)) throw new NetworkPolicyException("Not an install id.");
        CheckSecret(secret);
        using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri(_base, InstallsPath + installId));
        return await SendAsync(request, secret, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>GET /data/v1/{file}</c>: one of everyone's totals (<see cref="DataFiles"/>), with the ETag of the copy already here so an
    /// unchanged file costs a bodiless 304. Sends nothing but the User-Agent: no secret, no id. A redirect is not followed (it is
    /// an answer like any other); a file over <see cref="MaxDataBytes"/> is refused. No connection or the timeout:
    /// <see cref="NotReached"/>.
    /// </summary>
    public async Task<PoolFile> GetDataAsync(string file, string? ifNoneMatch, CancellationToken ct = default)
    {
        if (!DataFiles.Contains(file, StringComparer.Ordinal)) throw new NetworkPolicyException($"Not a totals file: {file}");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_base, DataPath + file));
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (!string.IsNullOrEmpty(ifNoneMatch)) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var etag = response.Headers.ETag?.ToString();
            if (response.StatusCode != HttpStatusCode.OK) return new PoolFile(response.StatusCode, "", etag);
            if (response.Content.Headers.ContentLength > MaxDataBytes)
                throw new NetworkPolicyException($"{file} is larger than {MaxDataBytes} bytes.");
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var copy = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (copy.Length + read > MaxDataBytes) throw new NetworkPolicyException($"{file} is larger than {MaxDataBytes} bytes.");
                copy.Write(buffer, 0, read);
            }
            return new PoolFile(HttpStatusCode.OK, Encoding.UTF8.GetString(copy.GetBuffer(), 0, (int)copy.Length), etag);
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new PoolFile(NotReached, "", null);
        }
    }

    private async Task<PoolAnswer> SendAsync(HttpRequestMessage request, string secret, CancellationToken ct)
    {
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        request.Headers.TryAddWithoutValidation("X-Install-Secret", secret);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new PoolAnswer(NotReached, ""); // no connection, or the timeout
        }
        using var _ = response;
        // A redirect is never followed (the body would go elsewhere): it is an answer like any other.
        var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var text = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, MaxAnswerBytes));
        var retry = response.Headers.RetryAfter is { } r
            ? r.Delta ?? (r.Date is { } date ? date - DateTimeOffset.UtcNow : null)
            : null;
        return new PoolAnswer(response.StatusCode, text, retry);
    }

    private static void CheckSecret(string secret)
    {
        if (!SecretPattern().IsMatch(secret)) throw new NetworkPolicyException("Not an install secret.");
    }

    internal static byte[] Gzip(byte[] body)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(body);
        return output.ToArray();
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex InstallIdPattern();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex SecretPattern();

    public void Dispose() => _http.Dispose();
}
