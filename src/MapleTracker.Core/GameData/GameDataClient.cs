using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using MapleTracker.Core.Network;

namespace MapleTracker.Core.GameData;

/// <summary>
/// Fetches MapleStory Classic World game data from maplestory.io's public API and keeps every answer on this PC.
/// <list type="bullet">
/// <item>Only GET, only <c>https://maplestory.io/api/...</c>, through <see cref="GatedHttpClient"/>.</item>
/// <item>One request at a time, at least <see cref="MinimumGap"/> apart.</item>
/// <item>The User-Agent names this program and its project page; no email address or anything else about the player.</item>
/// <item>A build's data never changes, so every answer is cached for good, per build
/// (%LOCALAPPDATA%\maplestory-classic-tracker\cache\maplestory-io\MCW\{version}\). A cached answer is never asked
/// for again.</item>
/// <item>On 429 or 403 every request stops until MapleTracker starts again; the cache is still used.</item>
/// <item>Switched off (<see cref="GameDataSettings.Enabled"/>): no requests at all; the cache is still used.</item>
/// </list>
/// Credit (<see cref="Attribution"/>) is shown wherever this data appears.
/// </summary>
public sealed class GameDataClient
{
    public const string Attribution = "Game data: maplestory.io";
    public static readonly Uri AttributionUrl = new("https://maplestory.io");
    public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(1);

    private static readonly Uri BaseUri = new("https://maplestory.io/api/");

    private readonly GameDataSettings _settings;
    private readonly GatedHttpClient _http;
    private readonly string _cacheRoot;
    private readonly RequestPacer _pacer;
    private readonly TimeProvider _time;
    private readonly Action? _saveSettings;

    /// <summary>Addresses that answered 404 this run: not asked for again.</summary>
    private readonly ConcurrentDictionary<string, bool> _missing = new();

    private int? _blockedStatus;

    /// <param name="cacheRoot">The cache folder for maplestory.io (holds <c>MCW\{version}\</c>).</param>
    /// <param name="gap">Time between requests; <see cref="MinimumGap"/> unless a test says otherwise.</param>
    public GameDataClient(GameDataSettings settings, GatedHttpClient http, string cacheRoot, TimeProvider? time = null,
        Action? saveSettings = null, TimeSpan? gap = null)
    {
        _settings = settings;
        _http = http;
        _cacheRoot = cacheRoot;
        _time = time ?? TimeProvider.System;
        _pacer = new RequestPacer(gap ?? MinimumGap, _time);
        _saveSettings = saveSettings;
    }

    public static string DefaultCacheRoot => Path.Combine(AppInfo.CacheDirectory, "maplestory-io");

    public string UserAgent => $"{AppInfo.Name}/{AppInfo.Version} (+{AppInfo.ProjectUrl})";

    public GameDataStatus Status => _blockedStatus is not null ? GameDataStatus.Blocked
        : _settings.Enabled ? GameDataStatus.On : GameDataStatus.Off;

    /// <summary>The 429 or 403 that stopped requests this run.</summary>
    public int? BlockedStatusCode => _blockedStatus;

    public event Action? StatusChanged;

    /// <summary>Requests sent this run (for diag.log).</summary>
    public int RequestsSent => _requests;

    private int _requests;

    public void SetEnabled(bool enabled)
    {
        if (_settings.Enabled == enabled) return;
        _settings.Enabled = enabled;
        _saveSettings?.Invoke();
        StatusChanged?.Invoke();
    }

    // ── The build ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The build to use: the newest release build in maplestory.io's list (<see cref="GameDataVersion.Pick"/>), saved
    /// in the settings with when it was checked. When the list can't be had (off, blocked, offline), the saved one;
    /// null when none was ever saved.
    /// </summary>
    public async Task<(string? Version, bool Changed)> PickVersionAsync(CancellationToken ct = default)
    {
        var saved = GameDataVersion.IsRelease(_settings.Version) ? _settings.Version : null;
        var body = await FetchAsync("wz", ct).ConfigureAwait(false);
        if (body is null) return (saved, false);
        List<WzVersion>? list;
        try
        {
            list = JsonSerializer.Deserialize<List<WzVersion>>(body);
        }
        catch (JsonException)
        {
            return (saved, false);
        }
        var picked = GameDataVersion.Pick(list ?? []);
        if (picked is null) return (saved, false);
        var changed = saved is not null && saved != picked;
        _settings.Version = picked;
        _settings.VersionCheckedAt = _time.GetUtcNow();
        _saveSettings?.Invoke();
        return (picked, changed);
    }

    // ── Data of one build ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The answer for <c>/api/MCW/{version}/{path}</c>: from the cache, else fetched (when allowed) and cached. Null
    /// when it isn't cached and can't be fetched, or doesn't exist.
    /// </summary>
    /// <param name="path">"mob", "item", "map", "mob/2", "map/40", "item/2000000".</param>
    public async Task<string?> GetAsync(string version, string path, CancellationToken ct = default)
    {
        if (!GameDataVersion.IsRelease(version)) throw new ArgumentException($"Not a release build: '{version}'", nameof(version));
        var file = CacheFile(version, path);
        if (Read(file) is { } cached) return cached;
        var body = await FetchAsync($"{GameDataVersion.Region}/{version}/{path}", ct).ConfigureAwait(false);
        if (body is not null) Write(file, body);
        return body;
    }

    /// <summary>The cached answer for this path, without asking the network; null when it isn't cached.</summary>
    public string? Cached(string version, string path) =>
        GameDataVersion.IsRelease(version) ? Read(CacheFile(version, path)) : null;

    /// <summary>Deletes the cache of every other build, once <paramref name="keep"/> has loaded.</summary>
    public void RemoveOtherVersions(string keep)
    {
        var region = Path.Combine(_cacheRoot, GameDataVersion.Region);
        if (!Directory.Exists(region)) return;
        foreach (var dir in Directory.EnumerateDirectories(region))
        {
            if (string.Equals(Path.GetFileName(dir), keep, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private string CacheFile(string version, string path)
    {
        // "mob" → mob.json (the list), "mob/2" → mob\2.json. Paths are built here from ints and fixed names only.
        var parts = path.Split('/');
        if (parts.Length is < 1 or > 2 || parts[0] is not ("mob" or "item" or "map") ||
            parts.Length == 2 && !int.TryParse(parts[1], out _))
            throw new ArgumentException($"Unexpected game data path '{path}'", nameof(path));
        var dir = Path.Combine(_cacheRoot, GameDataVersion.Region, version);
        return parts.Length == 1 ? Path.Combine(dir, parts[0] + ".json") : Path.Combine(dir, parts[0], parts[1] + ".json");
    }

    private static string? Read(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void Write(string file, string body)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            File.WriteAllText(temp, body);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>One paced GET of <c>https://maplestory.io/api/{path}</c>; null when not allowed, blocked, missing or failed.</summary>
    private async Task<string?> FetchAsync(string path, CancellationToken ct)
    {
        if (Status != GameDataStatus.On || _missing.ContainsKey(path)) return null;
        return await _pacer.RunAsync(async () =>
        {
            // Checked again after waiting for our turn: switched off, or blocked by an earlier answer.
            if (Status != GameDataStatus.On) return null;
            GatedResponse response;
            try
            {
                Interlocked.Increment(ref _requests);
                response = await _http.GetAsync(new Uri(BaseUri, path), UserAgent, ct, "application/json").ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                return null;
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return null; // timeout
            }
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    return response.Body;
                case HttpStatusCode.TooManyRequests:
                case HttpStatusCode.Forbidden:
                    _blockedStatus = (int)response.StatusCode;
                    StatusChanged?.Invoke();
                    return null;
                case HttpStatusCode.NotFound:
                    _missing[path] = true;
                    return null;
                default:
                    return null;
            }
        }, ct).ConfigureAwait(false);
    }
}
