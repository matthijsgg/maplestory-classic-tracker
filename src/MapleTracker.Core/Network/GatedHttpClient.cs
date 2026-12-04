using System.Net;
using System.Net.Http.Headers;

namespace MapleTracker.Core.Network;

public sealed class NetworkPolicyException(string message) : Exception(message);

public sealed record GatedResponse(HttpStatusCode StatusCode, Uri FinalUri, string Body);

/// <summary>
/// The only component in this program that opens network connections.
/// <list type="bullet">
/// <item>GET requests only: there is no method here that can upload or post anything.</item>
/// <item>Only hosts in <see cref="AllowedHosts"/>, over HTTPS. Redirects are followed by hand and re-checked.</item>
/// <item>No cookies, no Referer, no identifiers beyond the User-Agent the caller passes in.</item>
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
    public async Task<GatedResponse> GetAsync(Uri uri, string userAgent, CancellationToken ct = default, string accept = "text/html")
    {
        var current = uri;
        for (var hop = 0; ; hop++)
        {
            if (!AllowedHosts.IsAllowed(current))
                throw new NetworkPolicyException($"Blocked request to a host that is not on the allowlist: {current}");

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);

            if (IsRedirect(response.StatusCode) && response.Headers.Location is { } location)
            {
                if (hop >= MaxRedirects)
                    throw new NetworkPolicyException($"Too many redirects starting from {uri}");
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new GatedResponse(response.StatusCode, current, body);
        }
    }

    private static bool IsRedirect(HttpStatusCode code) => (int)code is >= 300 and < 400;

    public void Dispose() => _http.Dispose();
}
