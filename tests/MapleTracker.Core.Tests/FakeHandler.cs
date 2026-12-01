using System.Net;

namespace MapleTracker.Core.Tests;

/// <summary>Stands in for the network: records every request, answers with a canned response.</summary>
internal sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage>? respond = null) : HttpMessageHandler
{
    private readonly object _lock = new();
    private readonly List<HttpRequestMessage> _requests = [];

    public IReadOnlyList<HttpRequestMessage> Requests
    {
        get { lock (_lock) return [.. _requests]; }
    }

    public int Count
    {
        get { lock (_lock) return _requests.Count; }
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        lock (_lock) _requests.Add(request);
        var response = respond?.Invoke(request)
                       ?? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>ok</html>") };
        return Task.FromResult(response);
    }
}
