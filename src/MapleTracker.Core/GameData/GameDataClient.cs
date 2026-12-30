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
        var (body, _) = await FetchAsync("wz", ct).ConfigureAwait(false);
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
        var (body, _) = await FetchAsync($"{GameDataVersion.Region}/{version}/{path}", ct).ConfigureAwait(false);
        if (body is not null) Write(file, body);
        return body;
    }

    /// <summary>
    /// A node of the build's raw data: <c>/api/wz/MCW/{version}/{path}</c>, e.g. "Map/Back/back_grassySoil.img/back/2". maplestory.io
    /// answers one node at a time: its children's names, its type and its value (a number, a word, a point or a picture as base64).
    /// From the cache, else fetched (when allowed) and cached; a node that isn't there is remembered as such on disk too, since a
    /// build never changes.
    /// </summary>
    /// <param name="path">Names of letters, digits and "_", the last part of a file ending in ".img"; at most <see cref="MaxWzDepth"/>.</param>
    /// <returns>The answer; or <c>Missing</c> when the build has no such node; or neither when it can't be had now (off, blocked, offline).</returns>
    public async Task<(string? Body, bool Missing)> GetWzAsync(string version, string path, CancellationToken ct = default)
    {
        if (!GameDataVersion.IsRelease(version)) throw new ArgumentException($"Not a release build: '{version}'", nameof(version));
        var file = WzCacheFile(version, path);
        if (Read(file) is { } cached) return (cached, false);
        if (File.Exists(file + MissingSuffix)) return (null, true);
        var (body, missing) = await FetchAsync($"wz/{GameDataVersion.Region}/{version}/{path}", ct).ConfigureAwait(false);
        if (body is not null) Write(file, body);
        else if (missing) Write(file + MissingSuffix, "");
        return (body, missing);
    }

    public const int MaxWzDepth = 10;

    private const string MissingSuffix = ".missing";

    /// <summary>A raw data path is checked part by part before it goes into a file name or an address: nothing but these.</summary>
    private static readonly System.Text.RegularExpressions.Regex WzPart = new(@"^[A-Za-z0-9_]{1,64}(\.img)?$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static bool IsWzPath(string path) => path.Split('/') is { Length: > 0 and <= MaxWzDepth } parts && parts.All(WzPart.IsMatch);

    /// <summary>"Map/Back/x.img/back/2" → wz\Map\Back\x.img\back\2.json.</summary>
    private string WzCacheFile(string version, string path)
    {
        if (!IsWzPath(path)) throw new ArgumentException($"Unexpected raw data path '{path}'", nameof(path));
        var parts = path.Split('/');
        var dir = Path.Combine([_cacheRoot, GameDataVersion.Region, version, "wz", .. parts[..^1]]);
        return Path.Combine(dir, parts[^1] + ".json");
    }

    /// <summary>The most an icon may be; maplestory.io's are a few KB.</summary>
    public const long MaxIconBytes = 256 * 1024;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// A monster's or an item's icon as PNG bytes: <c>/api/MCW/{version}/{kind}/{id}/icon</c>, from the cache
    /// (<c>…\{version}\{kind}\icon\{id}.png</c>), else fetched (when allowed, paced like the rest) and cached. Null when it
    /// isn't cached and can't be fetched, there is none, or the answer isn't a PNG.
    /// </summary>
    /// <param name="kind">"mob" or "item".</param>
    public async Task<byte[]?> GetIconAsync(string version, string kind, int id, CancellationToken ct = default)
    {
        if (!GameDataVersion.IsRelease(version)) throw new ArgumentException($"Not a release build: '{version}'", nameof(version));
        if (kind is not ("mob" or "item") || id <= 0) throw new ArgumentException($"Unexpected icon '{kind}/{id}'", nameof(kind));
        var file = Path.Combine(_cacheRoot, GameDataVersion.Region, version, kind, "icon", $"{id}.png");
        if (ReadBytes(file) is { } cached) return cached;
        var path = $"{GameDataVersion.Region}/{version}/{kind}/{id}/icon";
        if (Status != GameDataStatus.On || _missing.ContainsKey(path)) return null;
        return await _pacer.RunAsync<byte[]?>(async () =>
        {
            if (Status != GameDataStatus.On) return null;
            var temp = file + ".tmp";
            HttpStatusCode code;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                Interlocked.Increment(ref _requests);
                (code, _) = await _http.DownloadAsync(new Uri(BaseUri, path), UserAgent, temp, MaxIconBytes, ct: ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or NetworkPolicyException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return null; // timeout
            }
            switch (code)
            {
                case HttpStatusCode.OK:
                    var bytes = ReadBytes(temp);
                    if (bytes is null || !bytes.AsSpan().StartsWith(PngSignature))
                    {
                        TryDelete(temp);
                        return null;
                    }
                    try
                    {
                        File.Move(temp, file, overwrite: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        TryDelete(temp);
                    }
                    return bytes;
                case HttpStatusCode.TooManyRequests:
                case HttpStatusCode.Forbidden:
                    _blockedStatus = (int)code;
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

    private static byte[]? ReadBytes(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllBytes(file) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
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

    /// <summary>
    /// One paced GET of <c>https://maplestory.io/api/{path}</c>; no body when not allowed, blocked, missing or failed, and
    /// <c>Missing</c> when the answer was 404.
    /// </summary>
    private async Task<(string? Body, bool Missing)> FetchAsync(string path, CancellationToken ct)
    {
        if (Status != GameDataStatus.On) return (null, false);
        if (_missing.ContainsKey(path)) return (null, true);
        return await _pacer.RunAsync<(string?, bool)>(async () =>
        {
            // Checked again after waiting for our turn: switched off, or blocked by an earlier answer.
            if (Status != GameDataStatus.On) return (null, false);
            GatedResponse response;
            try
            {
                Interlocked.Increment(ref _requests);
                response = await _http.GetAsync(new Uri(BaseUri, path), UserAgent, ct, "application/json").ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                return (null, false);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return (null, false); // timeout
            }
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    return (response.Body, false);
                case HttpStatusCode.TooManyRequests:
                case HttpStatusCode.Forbidden:
                    _blockedStatus = (int)response.StatusCode;
                    StatusChanged?.Invoke();
                    return (null, false);
                case HttpStatusCode.NotFound:
                    _missing[path] = true;
                    return (null, true);
                default:
                    return (null, false);
            }
        }, ct).ConfigureAwait(false);
    }
}
