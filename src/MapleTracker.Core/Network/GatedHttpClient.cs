using System.Net;
using System.Net.Http.Headers;

namespace MapleTracker.Core.Network;

public sealed class NetworkPolicyException(string message) : Exception(message);

/// <param name="ETag">The response's ETag, to send back as <c>If-None-Match</c> next time.</param>
public sealed record GatedResponse(HttpStatusCode StatusCode, Uri FinalUri, string Body, string? ETag = null);

/// <summary>
/// The only component in this program that opens network connections.
/// <list type="bullet">
/// <item>GET requests only: there is no method here that can upload or post anything. <see cref="DownloadAsync"/> is a GET
/// too, written to a file instead of memory (an update, when the player chooses to update).</item>
/// <item>Only hosts in <see cref="AllowedHosts"/>, over HTTPS. Redirects are followed by hand and re-checked.</item>
/// <item>No cookies, no Referer, no identifiers beyond the User-Agent the caller passes in, and an API key only where
/// the caller passes one (cozy.markets). A key goes only to the host it was meant for, never on to a redirect elsewhere.</item>
/// </list>
/// A test (NetworkIsolationTests) fails the build if any other source file uses networking APIs.
/// </summary>
public sealed class GatedHttpClient : IDisposable
{
    private const int MaxRedirects = 3;
    private readonly HttpClient _http;

    public GatedHttpClient()
        : this(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
        })
    {
    }

    internal GatedHttpClient(HttpMessageHandler handler)
    {
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 8 * 1024 * 1024,
        };
    }

    /// <param name="accept">The media type asked for: "text/html" (meowdb pages) or "application/json" (maplestory.io).</param>
    /// <param name="bearerToken">An API key, sent as <c>Authorization: Bearer</c> to <paramref name="uri"/>'s host only.</param>
    /// <param name="ifNoneMatch">The ETag of the copy already here: the server answers 304 while it hasn't changed.</param>
    public async Task<GatedResponse> GetAsync(Uri uri, string userAgent, CancellationToken ct = default, string accept = "text/html",
        string? bearerToken = null, string? ifNoneMatch = null)
    {
        var (response, final) = await SendAsync(uri, userAgent, accept, bearerToken, ifNoneMatch,
            HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new GatedResponse(response.StatusCode, final, body, response.Headers.ETag?.ToString());
        }
    }

    /// <summary>
    /// Downloads a large file (an update) straight to <paramref name="destination"/>, without holding it in memory. The same
    /// rules as <see cref="GetAsync"/>: GET only, allowlisted hosts only, each redirect checked again. Nothing is written
    /// unless the answer is 200; a file larger than <paramref name="maxBytes"/>, or one that stalls for
    /// <see cref="StallTimeout"/>, is stopped and removed.
    /// </summary>
    /// <param name="progress">Bytes written so far.</param>
    /// <returns>The status code, and the bytes written (0 unless 200).</returns>
    public async Task<(HttpStatusCode StatusCode, long Bytes)> DownloadAsync(Uri uri, string userAgent, string destination,
        long maxBytes, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var (response, _) = await SendAsync(uri, userAgent, "application/octet-stream", null, null,
            HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        using (response)
        {
            if (response.StatusCode != HttpStatusCode.OK) return (response.StatusCode, 0);
            if (response.Content.Headers.ContentLength > maxBytes)
                throw new NetworkPolicyException($"The file at {uri} is larger than {maxBytes} bytes.");

            var total = 0L;
            try
            {
                await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                var buffer = new byte[81920];
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                while (true)
                {
                    stall.CancelAfter(StallTimeout);
                    var read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                    if (total > maxBytes)
                        throw new NetworkPolicyException($"The file at {uri} is larger than {maxBytes} bytes.");
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    progress?.Report(total);
                }
            }
            catch
            {
                TryDelete(destination);
                throw;
            }
            return (response.StatusCode, total);
        }
    }

    /// <summary>How long a download may go without receiving anything before it is stopped.</summary>
    public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Sends a GET, following redirects by hand: every hop is checked against the allowlist first.</summary>
    private async Task<(HttpResponseMessage Response, Uri Final)> SendAsync(Uri uri, string userAgent, string accept,
        string? bearerToken, string? ifNoneMatch, HttpCompletionOption completion, CancellationToken ct)
    {
        var current = uri;
        for (var hop = 0; ; hop++)
        {
            if (!AllowedHosts.IsAllowed(current))
                throw new NetworkPolicyException($"Blocked request to a host that is not on the allowlist: {current}");

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
            var sameHost = string.Equals(current.IdnHost, uri.IdnHost, StringComparison.OrdinalIgnoreCase);
            if (bearerToken is not null && sameHost)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            if (ifNoneMatch is not null && sameHost && EntityTagHeaderValue.TryParse(ifNoneMatch, out var tag))
                request.Headers.IfNoneMatch.Add(tag);

            var response = await _http.SendAsync(request, completion, ct).ConfigureAwait(false);

            if (response.StatusCode != HttpStatusCode.NotModified && IsRedirect(response.StatusCode) &&
                response.Headers.Location is { } location)
            {
                response.Dispose();
                if (hop >= MaxRedirects)
                    throw new NetworkPolicyException($"Too many redirects starting from {uri}");
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            return (response, current);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool IsRedirect(HttpStatusCode code) => (int)code is >= 300 and < 400;

    public void Dispose() => _http.Dispose();
}
