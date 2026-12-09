using System.Net;
using System.Net.Http.Headers;

namespace MapleTracker.Core.Network;

public sealed class NetworkPolicyException(string message) : Exception(message);

/// <param name="ETag">The response's ETag, to send back as <c>If-None-Match</c> next time.</param>
public sealed record GatedResponse(HttpStatusCode StatusCode, Uri FinalUri, string Body, string? ETag = null);

/// <summary>
/// The only component in this program that opens network connections.
/// <list type="bullet">
/// <item>GET requests only: there is no method here that can upload or post anything, and none that writes a download to disk.</item>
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

    private static bool IsRedirect(HttpStatusCode code) => (int)code is >= 300 and < 400;

    public void Dispose() => _http.Dispose();
}
