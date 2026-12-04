namespace MapleTracker.Core.Network;

/// <summary>
/// Runs one request at a time, with at least <c>gap</c> between the end of one request
/// and the start of the next (meowdb: 10 seconds; maplestory.io: 1 second).
/// </summary>
internal sealed class RequestPacer(TimeSpan gap, TimeProvider time)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset? _lastFinished;

    public async Task<T> RunAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_lastFinished is { } last)
            {
                var wait = last + gap - time.GetUtcNow();
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, time, ct).ConfigureAwait(false);
            }

            try
            {
                return await action().ConfigureAwait(false);
            }
            finally
            {
                _lastFinished = time.GetUtcNow();
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
