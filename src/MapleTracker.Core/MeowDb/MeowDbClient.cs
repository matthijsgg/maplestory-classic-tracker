using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MapleTracker.Core.Network;

namespace MapleTracker.Core.MeowDb;

public enum MeowDbLookupResult
{
    /// <summary>Freshly downloaded from meowdb.com.</summary>
    Fetched,

    /// <summary>Served from the local cache; no request made.</summary>
    FromCache,

    /// <summary>meowdb access is not available (see Status); an older cached copy was returned.</summary>
    StaleFromCache,

    /// <summary>meowdb access is not available (see Status) and nothing is cached.</summary>
    Unavailable,

    NotFound,
    Failed,
}

public sealed record MeowDbLookup(MeowDbLookupResult Result, MeowDbPage? Page, MeowDbStatus Status, int? HttpStatus = null);

/// <summary>
/// Looks up single MapleStory Classic pages on meowdb.com (NiaDB), following NiaDB's reuse rules
/// (https://meowdb.com/reuse):
/// <list type="bullet">
/// <item>Nothing happens until the user confirms NiaDB's approval and switches it on.</item>
/// <item>One request at a time, at least 10 seconds apart.</item>
/// <item>A User-Agent with the tool name, project URL and contact.</item>
/// <item>No cache-busting: same address for the same page, and cached pages are reused.</item>
/// <item>Stops entirely on 429 or 403 until the user clears the block.</item>
/// </list>
/// Credit (<see cref="Attribution"/>) must be shown wherever this data is displayed.
/// </summary>
public sealed partial class MeowDbClient
{
    public const string Attribution = "Data from NiaDB (meowdb.com)";
    public static readonly Uri AttributionUrl = new("https://meowdb.com/msclassic");
    public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(10);

    private static readonly Uri BaseUri = new("https://meowdb.com/msclassic/");

    private readonly MeowDbSettings _settings;
    private readonly GatedHttpClient _http;
    private readonly PageCache _cache;
    private readonly RequestPacer _pacer;
    private readonly TimeProvider _time;
    private readonly Action<MeowDbSettings>? _saveSettings;

    public MeowDbClient(
        MeowDbSettings settings,
        GatedHttpClient http,
        PageCache cache,
        TimeProvider? time = null,
        Action<MeowDbSettings>? saveSettings = null)
    {
        _settings = settings;
        _http = http;
        _cache = cache;
        _time = time ?? TimeProvider.System;
        _pacer = new RequestPacer(MinimumGap, _time);
        _saveSettings = saveSettings;
    }

    public event Action<MeowDbStatus>? StatusChanged;

    public MeowDbStatus Status => MeowDbStatusRules.Evaluate(_settings);

    // ---- The toggle -------------------------------------------------------------------------

    /// <summary>
    /// Switch meowdb lookups on or off. Switching on is refused (returns false) until permission
    /// has been confirmed and the contact details are filled in.
    /// </summary>
    public bool TrySetEnabled(bool enabled)
    {
        if (enabled && Status is MeowDbStatus.NotApproved or MeowDbStatus.MissingContactDetails)
            return false;
        _settings.Enabled = enabled;
        Changed();
        return true;
    }

    /// <summary>Record that NiaDB approved the request. Does not switch lookups on by itself.</summary>
    public void ConfirmPermission(string contact, string projectUrl, string? note)
    {
        _settings.PermissionGranted = true;
        _settings.Contact = contact.Trim();
        _settings.ProjectUrl = projectUrl.Trim();
        _settings.PermissionNote = note;
        Changed();
    }

    public void RevokePermission()
    {
        _settings.PermissionGranted = false;
        _settings.Enabled = false;
        Changed();
    }

    /// <summary>Clear a 429/403 block after the user has checked with NiaDB.</summary>
    public void ClearBlock()
    {
        _settings.BlockedAt = null;
        _settings.BlockedStatusCode = null;
        Changed();
    }

    /// <summary>Re-check cached pages (e.g. prices) the next time each one is needed. Sends nothing now.</summary>
    public void RefreshCachedPages() => _cache.ExpireAll();

    // ---- Lookups ----------------------------------------------------------------------------

    public Task<MeowDbLookup> GetMonsterAsync(string id, CancellationToken ct = default) =>
        GetAsync(MeowDbPageKind.Monster, id, ct);

    public Task<MeowDbLookup> GetItemAsync(string id, CancellationToken ct = default) =>
        GetAsync(MeowDbPageKind.Item, id, ct);

    public Task<MeowDbLookup> GetMapAsync(string id, CancellationToken ct = default) =>
        GetAsync(MeowDbPageKind.Map, id, ct);

    public static Uri PageUri(MeowDbPageKind kind, string id)
    {
        ValidateId(kind, id);
        var path = kind switch
        {
            MeowDbPageKind.Monster => "monsters/",
            MeowDbPageKind.Item => "item-db/",
            MeowDbPageKind.Map => "maps/",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        return new Uri(BaseUri, path + id);
    }

    public string UserAgent =>
        $"{AppInfo.Name}/{AppInfo.Version} (+{Sanitize(_settings.ProjectUrl)}; {Sanitize(_settings.Contact)})";

    public async Task<MeowDbLookup> GetAsync(MeowDbPageKind kind, string id, CancellationToken ct = default)
    {
        var uri = PageUri(kind, id);

        var cached = _cache.TryGet(kind, id);
        if (cached is not null && _cache.IsFresh(cached))
            return new MeowDbLookup(MeowDbLookupResult.FromCache, cached, Status);

        if (Status != MeowDbStatus.On)
            return Unavailable(cached);

        return await _pacer.RunAsync(async () =>
        {
            // Re-check after waiting our turn: another lookup may have fetched this page,
            // or meowdb may have blocked us, or the user may have switched it off.
            var again = _cache.TryGet(kind, id);
            if (again is not null && _cache.IsFresh(again))
                return new MeowDbLookup(MeowDbLookupResult.FromCache, again, Status);
            if (Status != MeowDbStatus.On)
                return Unavailable(again);

            GatedResponse response;
            try
            {
                response = await _http.GetAsync(uri, UserAgent, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                return Fallback(again, MeowDbLookupResult.Failed, null);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return Fallback(again, MeowDbLookupResult.Failed, null); // timeout
            }

            var code = (int)response.StatusCode;
            switch (response.StatusCode)
            {
                case HttpStatusCode.TooManyRequests:
                case HttpStatusCode.Forbidden:
                    _settings.BlockedAt = _time.GetUtcNow();
                    _settings.BlockedStatusCode = code;
                    Changed();
                    return Fallback(again, MeowDbLookupResult.Unavailable, code);

                case HttpStatusCode.OK:
                    var page = new MeowDbPage(kind, id, uri, _time.GetUtcNow(), response.Body);
                    _cache.Put(page);
                    return new MeowDbLookup(MeowDbLookupResult.Fetched, page, Status, code);

                case HttpStatusCode.NotFound:
                    return new MeowDbLookup(MeowDbLookupResult.NotFound, null, Status, code);

                default:
                    return Fallback(again, MeowDbLookupResult.Failed, code);
            }
        }, ct).ConfigureAwait(false);
    }

    private MeowDbLookup Unavailable(MeowDbPage? stale) =>
        stale is not null
            ? new MeowDbLookup(MeowDbLookupResult.StaleFromCache, stale, Status)
            : new MeowDbLookup(MeowDbLookupResult.Unavailable, null, Status);

    private MeowDbLookup Fallback(MeowDbPage? stale, MeowDbLookupResult result, int? code) =>
        stale is not null
            ? new MeowDbLookup(MeowDbLookupResult.StaleFromCache, stale, Status, code)
            : new MeowDbLookup(result, null, Status, code);

    private void Changed()
    {
        _saveSettings?.Invoke(_settings);
        StatusChanged?.Invoke(Status);
    }

    private static void ValidateId(MeowDbPageKind kind, string id)
    {
        var ok = kind == MeowDbPageKind.Map ? MapId().IsMatch(id) : NumericId().IsMatch(id);
        if (!ok) throw new ArgumentException($"Invalid meowdb {kind} id: '{id}'", nameof(id));
    }

    private static string Sanitize(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value.Trim())
            if (c >= 0x20 && c < 0x7F && c is not '(' and not ')')
                sb.Append(c);
        return sb.ToString();
    }

    [GeneratedRegex(@"^\d{1,9}$")]
    private static partial Regex NumericId();

    [GeneratedRegex(@"^\d{9}$")]
    private static partial Regex MapId();
}
