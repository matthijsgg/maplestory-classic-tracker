using System.Net;
using System.Text.Json;
using MapleTracker.Core.Network;

namespace MapleTracker.Core.Sharing.Totals;

/// <summary>What a <see cref="SharedTotals.RefreshAsync"/> did.</summary>
public enum SharedRefresh
{
    /// <summary>No host (not live, or a Release build without one): nothing is asked, nothing is read from disk.</summary>
    Unavailable,

    /// <summary>Every file was checked less than a day ago (or failed less than <see cref="SharedTotals.RetryAfterFailure"/> ago).</summary>
    NotNeeded,

    /// <summary>Asked; at least one new file came, the rest were unchanged.</summary>
    Fetched,

    /// <summary>Asked; nothing changed (304).</summary>
    Unchanged,

    /// <summary>Asked, and it went wrong for at least one file (no connection, an error, a file that isn't one). Tried again later.</summary>
    Failed,
}

/// <summary>
/// Everyone's totals, for the app: <c>drop-rates.json</c> and <c>training.json</c> (docs/shared-data/CONTRACT.md §4.2, §4.8,
/// APP-CLIENT.md "Downloading the totals").
/// <list type="bullet">
/// <item>Only through <see cref="PoolClient.GetDataAsync"/>: the pool's one host, GET, these two files. No client (no host:
/// not live, and every Release build until there is one) means nothing at all happens, the copy on disk isn't read either.</item>
/// <item>Each file at most once a day, with the ETag of the copy here, so usually a bodiless 304. A failure is tried again
/// after <see cref="RetryAfterFailure"/>.</item>
/// <item>Kept in <c>%LOCALAPPDATA%\maplestory-classic-tracker\cache\shared</c> with the host it came from; a copy from another
/// host (a local Worker) is never used with this one.</item>
/// <item>Needs no opt-in (owner's decision, 2026-12-30): it sends nothing but the User-Agent. Sharing (uploading) stays opt-in.</item>
/// </list>
/// Safe to use from any thread.
/// </summary>
public sealed class SharedTotals
{
    public const string DropRatesFile = "drop-rates.json";
    public const string TrainingFile = "training.json";

    /// <summary>A file is asked for again this long after it was last checked.</summary>
    public static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);

    /// <summary>After a failure, asked again this much later.</summary>
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);

    public static string DefaultCacheDirectory => Path.Combine(AppInfo.CacheDirectory, "shared");

    private readonly PoolClient? _client;
    private readonly string _cacheDirectory;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly object _lock = new();
    private Cached? _drops, _training;
    private readonly Dictionary<string, DateTimeOffset> _failedAt = new(StringComparer.Ordinal);

    /// <param name="client">The pool's client; null when there is no host: then this does nothing.</param>
    public SharedTotals(PoolClient? client, string cacheDirectory, TimeProvider? time = null)
    {
        _client = client;
        _cacheDirectory = cacheDirectory;
        _time = time ?? TimeProvider.System;
        if (client is null) return;
        _drops = Read(DropRatesFile);
        _training = Read(TrainingFile);
    }

    /// <summary>A file changed (downloaded, or read from disk at start). May come from any thread.</summary>
    public event Action? Changed;

    public bool Available => _client is not null;

    /// <summary>Everyone's drop rates; null before the first download (or without a host).</summary>
    public SharedDropRates? DropRates
    {
        get { lock (_lock) return _drops?.Drops; }
    }

    /// <summary>Everyone's training table; null before the first download (or without a host).</summary>
    public SharedTraining? Training
    {
        get { lock (_lock) return _training?.Training; }
    }

    /// <summary>When the host was last asked about each file (a download or a 304).</summary>
    public DateTimeOffset? CheckedAt
    {
        get
        {
            lock (_lock) return _drops?.CheckedAt is { } a && _training?.CheckedAt is { } b ? (a < b ? a : b) : _drops?.CheckedAt ?? _training?.CheckedAt;
        }
    }

    /// <summary>What went wrong the last time, for the Sharing tab; null when the last check went fine.</summary>
    public string? Problem { get; private set; }

    /// <summary>Asks for each file that is due (see the class summary). Never throws for a network problem.</summary>
    public async Task<SharedRefresh> RefreshAsync(CancellationToken ct = default)
    {
        if (_client is not { } client) return SharedRefresh.Unavailable;
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var results = new List<SharedRefresh>();
            foreach (var file in new[] { DropRatesFile, TrainingFile })
            {
                var now = _time.GetUtcNow();
                Cached? cached;
                lock (_lock) cached = file == DropRatesFile ? _drops : _training;
                if (cached is not null && now - cached.CheckedAt < CheckEvery) continue;
                if (_failedAt.TryGetValue(file, out var failed) && now - failed < RetryAfterFailure) continue;

                PoolFile answer;
                try
                {
                    answer = await client.GetDataAsync(file, cached?.ETag, ct).ConfigureAwait(false);
                }
                catch (NetworkPolicyException e)
                {
                    results.Add(Fail(file, e.Message));
                    continue;
                }
                now = _time.GetUtcNow();
                if (answer.Status == HttpStatusCode.NotModified && cached is not null)
                {
                    Store(file, cached with { CheckedAt = now });
                    results.Add(SharedRefresh.Unchanged);
                }
                else if (answer.Status == HttpStatusCode.OK && Make(file, client.Host, answer.ETag, now, answer.Body) is { } fresh)
                {
                    Store(file, fresh);
                    results.Add(SharedRefresh.Fetched);
                    Changed?.Invoke();
                }
                else
                {
                    results.Add(Fail(file, answer.Status switch
                    {
                        PoolClient.NotReached => $"Couldn't reach {client.Host}.",
                        HttpStatusCode.OK => $"{file} isn't a totals file.",
                        _ => $"{client.Host} answered {(int)answer.Status} for {file}.",
                    }));
                }
            }
            if (results.Count == 0) return SharedRefresh.NotNeeded;
            if (results.Contains(SharedRefresh.Failed)) return SharedRefresh.Failed;
            Problem = null;
            return results.Contains(SharedRefresh.Fetched) ? SharedRefresh.Fetched : SharedRefresh.Unchanged;
        }
        finally
        {
            _one.Release();
        }
    }

    private SharedRefresh Fail(string file, string problem)
    {
        _failedAt[file] = _time.GetUtcNow();
        Problem = problem;
        return SharedRefresh.Failed;
    }

    private void Store(string file, Cached entry)
    {
        _failedAt.Remove(file);
        lock (_lock)
        {
            if (file == DropRatesFile) _drops = entry;
            else _training = entry;
        }
        Write(file, entry);
    }

    // ── The copy on this PC ────────────────────────────────────────────────────────────────────────────────

    private sealed record Cached(string Host, string? ETag, DateTimeOffset CheckedAt, string Body, SharedDropRates? Drops, SharedTraining? Training);

    private sealed record CacheFile(string Host, string? ETag, DateTimeOffset CheckedAt, string Body);

    /// <summary>The parsed file, or null when the body isn't one.</summary>
    private static Cached? Make(string file, string host, string? etag, DateTimeOffset checkedAt, string body)
    {
        if (file == DropRatesFile)
            return SharedDropRates.Parse(body) is { } d ? new Cached(host, etag, checkedAt, body, d, null) : null;
        return SharedTraining.Parse(body) is { } t ? new Cached(host, etag, checkedAt, body, null, t) : null;
    }

    private string PathFor(string file) => Path.Combine(_cacheDirectory, file);

    private Cached? Read(string file)
    {
        try
        {
            var path = PathFor(file);
            if (!File.Exists(path)) return null;
            var stored = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(path));
            // A copy from another host (a local Worker while developing) is never used with this one.
            if (stored is null || stored.Host != _client!.Host) return null;
            return Make(file, stored.Host, stored.ETag, stored.CheckedAt, stored.Body);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void Write(string file, Cached c)
    {
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            var path = PathFor(file);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new CacheFile(c.Host, c.ETag, c.CheckedAt, c.Body)));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
