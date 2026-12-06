using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using MapleTracker.Core.Network;

namespace MapleTracker.Core.Updates;

/// <summary>What a <see cref="UpdateClient.CheckAsync"/> found.</summary>
public enum UpdateCheck
{
    /// <summary>This is the newest version (or there is no release yet).</summary>
    UpToDate,

    /// <summary>A newer version is out: <see cref="UpdateClient.Latest"/>.</summary>
    Available,

    /// <summary>Not asked: a development build, or waiting after GitHub refused or a check failed.</summary>
    Unavailable,

    /// <summary>Asked, and it went wrong: <see cref="UpdateClient.Problem"/>.</summary>
    Failed,
}

/// <summary>Why an update couldn't be downloaded or put in place, in words for the player.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// New versions of MapleTracker, from this project's GitHub releases.
/// <list type="bullet">
/// <item>Checking: one GET to <c>https://api.github.com/repos/{repo}/releases/latest</c>, through <see cref="GatedHttpClient"/>,
/// with a User-Agent naming this program. No key, nothing about the player. At start and every
/// <see cref="CheckInterval"/>, and when the player clicks "Check now". GitHub allows 60 such requests an hour.</item>
/// <item>Downloading, only when the player says so: the release's zip (about 75 MB), from github.com, which sends it on
/// from objects.githubusercontent.com or release-assets.githubusercontent.com. Its size and SHA-256 must match what
/// GitHub's release says, and it must hold one MapleTracker.exe.</item>
/// <item>Draft and pre-releases are never offered. Nor is a version the player chose to skip.</item>
/// <item>403 or 429 (GitHub's limit): waits <see cref="RetryAfterRefused"/>. Other failures: <see cref="RetryAfterFailure"/>.</item>
/// </list>
/// </summary>
public sealed class UpdateClient
{
    public const string ExeName = "MapleTracker.exe";

    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);
    public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RetryAfterRefused = TimeSpan.FromHours(1);
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(30);

    /// <summary>A release zip larger than this is not downloaded (today's is about 75 MB).</summary>
    public const long MaxDownloadBytes = 400L * 1024 * 1024;

    private static readonly Uri LatestUri = new($"https://api.github.com/repos/{AppInfo.Repository}/releases/latest");

    private readonly UpdateSettings _settings;
    private readonly GatedHttpClient _http;
    private readonly AppVersion? _current;
    private readonly string _downloadDirectory;
    private readonly TimeProvider _time;
    private readonly RequestPacer _pacer;
    private readonly Action? _saveSettings;
    private DateTimeOffset? _retryAt;
    private int _downloading;

    /// <param name="currentVersion">This program's version (<see cref="AppInfo.Version"/>); "0.0.0" (a development build) never checks.</param>
    /// <param name="downloadDirectory">Where the zip is kept while it downloads (<see cref="DefaultDownloadDirectory"/>).</param>
    public UpdateClient(UpdateSettings settings, GatedHttpClient http, string currentVersion, string downloadDirectory,
        TimeProvider? time = null, Action? saveSettings = null, TimeSpan? gap = null)
    {
        _settings = settings;
        _http = http;
        _current = AppVersion.Parse(currentVersion) is { } v && v > AppVersion.Zero ? v : null;
        _downloadDirectory = downloadDirectory;
        _time = time ?? TimeProvider.System;
        _pacer = new RequestPacer(gap ?? MinimumGap, _time);
        _saveSettings = saveSettings;
    }

    public static string DefaultDownloadDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name, "updates");

    public string UserAgent => $"{AppInfo.Name}/{AppInfo.Version} (+{AppInfo.ProjectUrl})";

    /// <summary>Something changed: what was found, the last problem. May come from any thread.</summary>
    public event Action? Changed;

    /// <summary>False for a development build: it has no version to compare, so it never checks.</summary>
    public bool CanCheck => _current is not null;

    public bool CheckAutomatically => _settings.CheckAutomatically;

    /// <summary>The newest release, once a check found one newer than this program (skipped or not); null otherwise.</summary>
    public ReleaseInfo? Latest { get; private set; }

    /// <summary>When GitHub was last asked.</summary>
    public DateTimeOffset? CheckedAt { get; private set; }

    /// <summary>What went wrong the last time, in words for the player; null when the last check went fine.</summary>
    public string? Problem { get; private set; }

    /// <summary>The player chose to skip this version.</summary>
    public bool IsSkipped(ReleaseInfo release) =>
        AppVersion.Parse(_settings.SkippedVersion) is { } skipped && release.Version <= skipped;

    /// <summary>When the next automatic check is due.</summary>
    public DateTimeOffset NextCheckAt
    {
        get
        {
            var due = CheckedAt is { } at ? at + CheckInterval : DateTimeOffset.MinValue;
            return _retryAt is { } retry && retry > due ? retry : due;
        }
    }

    public void SetCheckAutomatically(bool on)
    {
        if (_settings.CheckAutomatically == on) return;
        _settings.CheckAutomatically = on;
        _saveSettings?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>Don't offer this version again; a newer one will be.</summary>
    public void Skip(ReleaseInfo release)
    {
        _settings.SkippedVersion = release.Version.ToString();
        _saveSettings?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>
    /// Asks GitHub for the newest release when a check is due, or now (<paramref name="force"/>: "Check now"). Automatic
    /// checks only run while <see cref="CheckAutomatically"/> is on. A wait after a refusal or failure holds even when forced.
    /// </summary>
    public async Task<UpdateCheck> CheckAsync(bool force = false, CancellationToken ct = default)
    {
        if (!CanCheck || Waiting()) return UpdateCheck.Unavailable;
        if (!force && (!_settings.CheckAutomatically || _time.GetUtcNow() < NextCheckAt)) return UpdateCheck.Unavailable;

        return await _pacer.RunAsync(async () =>
        {
            if (Waiting()) return UpdateCheck.Unavailable;
            GatedResponse response;
            try
            {
                response = await _http.GetAsync(LatestUri, UserAgent, ct, "application/vnd.github+json").ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                return Fail("Couldn't reach GitHub.", RetryAfterFailure);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return Fail("GitHub didn't answer in time.", RetryAfterFailure);
            }

            CheckedAt = _time.GetUtcNow();
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    // A release that isn't a version MapleTracker can update to (a pre-release, no zip) offers nothing.
                    var release = ReleaseInfo.Parse(response.Body);
                    Latest = release is not null && release.Version > _current!.Value ? release : null;
                    return Done(Latest is null ? UpdateCheck.UpToDate : UpdateCheck.Available);

                case HttpStatusCode.NotFound: // no release yet
                    Latest = null;
                    return Done(UpdateCheck.UpToDate);

                case HttpStatusCode.Forbidden:
                case HttpStatusCode.TooManyRequests:
                    return Fail("GitHub says too many requests: trying again in an hour.", RetryAfterRefused);

                default:
                    return Fail($"GitHub answered {(int)response.StatusCode}.", RetryAfterFailure);
            }
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads <paramref name="release"/>'s zip, checks it, and writes the MapleTracker.exe in it to
    /// <paramref name="destination"/>. The zip is removed afterwards.
    /// </summary>
    /// <param name="progress">From 0 to 1.</param>
    /// <exception cref="UpdateException">With what went wrong, in words for the player.</exception>
    public async Task DownloadAsync(ReleaseInfo release, string destination, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (release.AssetSize > MaxDownloadBytes)
            throw new UpdateException($"The download is larger than expected ({release.AssetSize / 1024 / 1024} MB).");
        if (Interlocked.Exchange(ref _downloading, 1) == 1)
            throw new UpdateException("An update is already downloading.");
        var zip = Path.Combine(_downloadDirectory, $"release-v{release.Version}.zip");
        try
        {
            Directory.CreateDirectory(_downloadDirectory);
            var bytes = new Progress<long>(b => progress?.Report(Math.Min(1.0, (double)b / release.AssetSize)));
            HttpStatusCode status;
            long size;
            try
            {
                (status, size) = await _http.DownloadAsync(release.AssetUrl, UserAgent, zip, MaxDownloadBytes, bytes, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or NetworkPolicyException
                                           || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                throw new UpdateException("The download didn't finish. Try again later.", ex);
            }

            if (status != HttpStatusCode.OK)
                throw new UpdateException($"GitHub answered {(int)status} to the download.");
            if (size != release.AssetSize)
                throw new UpdateException("The download isn't the size GitHub says it should be.");
            if (release.Sha256 is { } expected && !string.Equals(await Sha256Async(zip, ct).ConfigureAwait(false), expected, StringComparison.Ordinal))
                throw new UpdateException("The download doesn't match GitHub's checksum.");

            Extract(zip, destination);
        }
        finally
        {
            TryDelete(zip);
            Volatile.Write(ref _downloading, 0);
        }
    }

    /// <summary>Writes the one MapleTracker.exe in the zip to <paramref name="destination"/>.</summary>
    private static void Extract(string zip, string destination)
    {
        var part = destination + ".part";
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            var exes = archive.Entries.Where(e => string.Equals(e.Name, ExeName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exes.Count != 1)
                throw new UpdateException($"The download doesn't hold one {ExeName}.");
            var entry = exes[0];
            if (entry.Length is <= 0 or > MaxDownloadBytes * 2)
                throw new UpdateException($"The {ExeName} in the download isn't a program.");

            entry.ExtractToFile(part, overwrite: true);
            using (var check = File.OpenRead(part))
            {
                Span<byte> header = stackalloc byte[2];
                if (check.Read(header) != 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                    throw new UpdateException($"The {ExeName} in the download isn't a program.");
            }
            File.Move(part, destination, overwrite: true);
        }
        catch (InvalidDataException ex)
        {
            throw new UpdateException("The download isn't a readable zip.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new UpdateException($"MapleTracker can't write to {Path.GetDirectoryName(destination)}.", ex);
        }
        catch (IOException ex)
        {
            throw new UpdateException($"Couldn't unpack the update: {ex.Message}", ex);
        }
        finally
        {
            TryDelete(part);
        }
    }

    private static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private bool Waiting() => _retryAt is { } retry && _time.GetUtcNow() < retry;

    private UpdateCheck Done(UpdateCheck result)
    {
        _retryAt = null;
        Problem = null;
        Changed?.Invoke();
        return result;
    }

    private UpdateCheck Fail(string problem, TimeSpan retryAfter)
    {
        Problem = problem;
        _retryAt = _time.GetUtcNow() + retryAfter;
        Changed?.Invoke();
        return UpdateCheck.Failed;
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
}
