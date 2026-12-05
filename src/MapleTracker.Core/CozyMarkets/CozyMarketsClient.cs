using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using MapleTracker.Core.Network;

namespace MapleTracker.Core.CozyMarkets;

/// <summary>What a <see cref="CozyMarketsClient.RefreshAsync"/> did.</summary>
public enum CozyRefresh
{
    /// <summary>The copy on this PC is still the newest: nothing was sent.</summary>
    NotNeeded,

    /// <summary>A new file was downloaded.</summary>
    Fetched,

    /// <summary>Asked, and cozy.markets said nothing changed (304).</summary>
    Unchanged,

    /// <summary>Not allowed to ask: no key, switched off, key refused, or waiting after a 429 or a failure.</summary>
    Unavailable,

    /// <summary>Asked, and it went wrong (network, 5xx, an answer that isn't a price file). Tried again later.</summary>
    Failed,
}

/// <summary>
/// Free Market prices from Cozy Markets' Data API (https://cozy.markets/developers), with the player's own key.
/// <list type="bullet">
/// <item>Only GET <c>https://cozy.markets/trade-api/dev/v1/usual-prices?world=…</c>, through <see cref="GatedHttpClient"/>,
/// with the key in <c>Authorization: Bearer</c>. The key goes nowhere else and is never written to a log.</item>
/// <item>The whole world's prices come in one file, made fresh every 6 hours. It is kept on this PC
/// (%LOCALAPPDATA%\maplestory-classic-tracker\cache\cozy-markets) and asked for again only after its
/// <c>next_update_at</c>, with its ETag (a 304 costs nothing): about four requests a day. Their limit is 60 a minute.</item>
/// <item>One request at a time, at least <see cref="MinimumGap"/> apart.</item>
/// <item>401 (key not valid) or 403 (app no longer approved): stops until another key is entered.
/// 429: waits <see cref="RetryAfterTooMany"/>. Other failures: tries again after <see cref="RetryAfterFailure"/>.</item>
/// </list>
/// Credit ("Prices from Cozy Markets", linking to <see cref="AttributionUrl"/>) is shown with the prices.
/// </summary>
public sealed partial class CozyMarketsClient
{
    public const string Attribution = "Prices from Cozy Markets";
    public static readonly Uri AttributionUrl = new("https://cozy.markets");
    public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(5);

    /// <summary>How long after <c>next_update_at</c> to ask: the new file takes a few minutes to appear.</summary>
    public static readonly TimeSpan AfterUpdate = TimeSpan.FromMinutes(10);

    /// <summary>After a 304 (the new file isn't there yet), ask again this much later.</summary>
    public static readonly TimeSpan RecheckWhenUnchanged = TimeSpan.FromMinutes(30);

    /// <summary>When a file doesn't say when the next one is due: they're made every 6 hours.</summary>
    public static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(6);

    public static readonly TimeSpan RetryAfterTooMany = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(30);

    private static readonly Uri BaseUri = new("https://cozy.markets/trade-api/dev/v1/");

    private readonly CozyMarketsSettings _settings;
    private readonly Func<string?> _apiKey;
    private readonly GatedHttpClient _http;
    private readonly string _cacheDirectory;
    private readonly RequestPacer _pacer;
    private readonly TimeProvider _time;
    private readonly Action? _saveSettings;

    private int? _refusedStatus;
    private DateTimeOffset? _retryAt;
    private Cached? _current;

    /// <param name="apiKey">The player's key, decrypted; null or empty when none is entered.</param>
    /// <param name="cacheDirectory">Where the price files are kept (<see cref="DefaultCacheDirectory"/>).</param>
    public CozyMarketsClient(CozyMarketsSettings settings, Func<string?> apiKey, GatedHttpClient http, string cacheDirectory,
        TimeProvider? time = null, Action? saveSettings = null, TimeSpan? gap = null)
    {
        _settings = settings;
        _apiKey = apiKey;
        _http = http;
        _cacheDirectory = cacheDirectory;
        _time = time ?? TimeProvider.System;
        _pacer = new RequestPacer(gap ?? MinimumGap, _time);
        _saveSettings = saveSettings;
        _settings.World = CozyWorlds.Normalize(_settings.World);
        _current = Read(World);
    }

    public static string DefaultCacheDirectory => Path.Combine(AppInfo.CacheDirectory, "cozy-markets");

    /// <summary>Names this program and its project page; nothing about the player (the key says who it is).</summary>
    public string UserAgent => $"{AppInfo.Name}/{AppInfo.Version} (+{AppInfo.ProjectUrl})";

    /// <summary>Something changed: the prices, the world, the status or the last problem. May come from any thread.</summary>
    public event Action? Changed;

    /// <summary>The world whose prices are used: a <see cref="CozyWorlds"/> id.</summary>
    public string World => CozyWorlds.Normalize(_settings.World);

    public bool HasKey => !string.IsNullOrWhiteSpace(_apiKey());

    public CozyMarketsStatus Status =>
        !_settings.Enabled ? CozyMarketsStatus.Off
        : !HasKey ? CozyMarketsStatus.NoKey
        : _refusedStatus == 401 ? CozyMarketsStatus.KeyRefused
        : _refusedStatus is not null ? CozyMarketsStatus.NotApproved
        : CozyMarketsStatus.On;

    /// <summary>The world's price file on this PC (downloaded now or earlier); null when there is none yet.</summary>
    public CozyPriceFile? Prices => _current?.File;

    /// <summary>When cozy.markets was last asked about <see cref="Prices"/> (a download or a 304).</summary>
    public DateTimeOffset? CheckedAt => _current?.CheckedAt;

    /// <summary>What went wrong the last time, in words for the player; null when the last check went fine.</summary>
    public string? Problem { get; private set; }

    /// <summary>When the next request will be sent by <see cref="RefreshAsync"/> without force.</summary>
    public DateTimeOffset NextCheckAt
    {
        get
        {
            var due = _current is { } c ? DueAt(c) : DateTimeOffset.MinValue;
            return _retryAt is { } retry && retry > due ? retry : due;
        }
    }

    /// <summary>Keys look like <c>cozy_</c> followed by letters, digits, '-' or '_'.</summary>
    public static bool LooksLikeKey(string? key) => key is not null && KeyPattern().IsMatch(key.Trim());

    public void SetEnabled(bool enabled)
    {
        if (_settings.Enabled == enabled) return;
        _settings.Enabled = enabled;
        _saveSettings?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>Switches to another world's prices: what is on this PC for it right away, a download when one is due.</summary>
    public void SetWorld(string world)
    {
        var normalized = CozyWorlds.Normalize(world);
        if (normalized == World) return;
        _settings.World = normalized;
        _current = Read(normalized);
        _retryAt = null;
        Problem = null;
        _saveSettings?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>The key was entered, replaced or removed: forget a refusal of the old one and ask again.</summary>
    public void KeyChanged()
    {
        _refusedStatus = null;
        _retryAt = null;
        Problem = null;
        Changed?.Invoke();
    }

    /// <summary>
    /// Downloads the world's prices when a new file is due (or <paramref name="force"/>, the "Check now" button), with
    /// the ETag of the copy here. A 429 or an earlier failure still waits its turn, even when forced.
    /// </summary>
    public async Task<CozyRefresh> RefreshAsync(bool force = false, CancellationToken ct = default)
    {
        if (Status != CozyMarketsStatus.On || Waiting()) return CozyRefresh.Unavailable;
        if (!force && _time.GetUtcNow() < NextCheckAt) return CozyRefresh.NotNeeded;

        return await _pacer.RunAsync(async () =>
        {
            // Checked again after waiting for our turn: switched off, refused, or fetched by the call before this one.
            if (Status != CozyMarketsStatus.On || Waiting()) return CozyRefresh.Unavailable;
            if (_time.GetUtcNow() < NextCheckAt && !force) return CozyRefresh.NotNeeded;
            var world = World;
            var cached = _current is { } c && c.World == world ? c : Read(world);
            var key = _apiKey()?.Trim();
            if (!LooksLikeKey(key))
            {
                _refusedStatus = 401; // not a key cozy.markets hands out: don't send it
                Changed?.Invoke();
                return CozyRefresh.Unavailable;
            }

            GatedResponse response;
            try
            {
                response = await _http.GetAsync(new Uri(BaseUri, $"usual-prices?world={world}"), UserAgent, ct,
                    "application/json", bearerToken: key, ifNoneMatch: cached?.ETag).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                return Fail("Couldn't reach cozy.markets.", RetryAfterFailure);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return Fail("cozy.markets didn't answer in time.", RetryAfterFailure);
            }

            var now = _time.GetUtcNow();
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    var file = CozyPriceFile.Parse(response.Body);
                    if (file is null || file.World != world)
                        return Fail("cozy.markets sent something that isn't a price file.", RetryAfterFailure);
                    return Store(new Cached(world, response.ETag, now, response.Body, file), CozyRefresh.Fetched);

                case HttpStatusCode.NotModified when cached is not null:
                    return Store(cached with { CheckedAt = now }, CozyRefresh.Unchanged);

                case HttpStatusCode.Unauthorized:
                case HttpStatusCode.Forbidden:
                    _refusedStatus = (int)response.StatusCode;
                    Problem = null;
                    Changed?.Invoke();
                    return CozyRefresh.Unavailable;

                case HttpStatusCode.TooManyRequests:
                    return Fail("cozy.markets says too many requests: waiting 5 minutes.", RetryAfterTooMany);

                case HttpStatusCode.ServiceUnavailable:
                    return Fail("cozy.markets' prices aren't ready yet (503).", RetryAfterFailure);

                default:
                    return Fail($"cozy.markets answered {(int)response.StatusCode}.", RetryAfterFailure);
            }

            CozyRefresh Store(Cached entry, CozyRefresh result)
            {
                Write(entry);
                _retryAt = null;
                Problem = null;
                if (World == entry.World) _current = entry; // the world may have been switched meanwhile
                Changed?.Invoke();
                return result;
            }
        }, ct).ConfigureAwait(false);
    }

    private bool Waiting() => _retryAt is { } retry && _time.GetUtcNow() < retry;

    private CozyRefresh Fail(string problem, TimeSpan retryAfter)
    {
        Problem = problem;
        _retryAt = _time.GetUtcNow() + retryAfter;
        Changed?.Invoke();
        return CozyRefresh.Failed;
    }

    /// <summary>A file is asked for again after its next update is due (and a little more); a 304 waits a while.</summary>
    private static DateTimeOffset DueAt(Cached c)
    {
        var next = c.File.NextUpdateAt ?? c.File.UpdatedAt + UpdateInterval;
        var due = next + AfterUpdate;
        var recheck = c.CheckedAt + RecheckWhenUnchanged;
        return due > recheck ? due : recheck;
    }

    // ── The copy on this PC ────────────────────────────────────────────────────────────────────────────────

    /// <summary>One world's file as downloaded, with its ETag and when it was last checked.</summary>
    private sealed record Cached(string World, string? ETag, DateTimeOffset CheckedAt, string Body, CozyPriceFile File);

    private sealed record CacheFile(string World, string? ETag, DateTimeOffset CheckedAt, string Body);

    // World ids are normalized to a fixed list (CozyWorlds) before they reach a path.
    private string PathFor(string world) => Path.Combine(_cacheDirectory, $"usual-prices-{CozyWorlds.Normalize(world)}.json");

    private Cached? Read(string world)
    {
        try
        {
            var path = PathFor(world);
            if (!File.Exists(path)) return null;
            var stored = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(path));
            if (stored is null || stored.World != world || CozyPriceFile.Parse(stored.Body) is not { } file || file.World != world)
                return null;
            return new Cached(world, stored.ETag, stored.CheckedAt, stored.Body, file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void Write(Cached c)
    {
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            var path = PathFor(c.World);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new CacheFile(c.World, c.ETag, c.CheckedAt, c.Body)));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"^cozy_[A-Za-z0-9_\-]{8,200}$")]
    private static partial Regex KeyPattern();
}
