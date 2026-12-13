using System.Net;
using MapleTracker.Core.Network;

namespace MapleTracker.Core.Updates;

/// <summary>Updating didn't work: <see cref="Exception.Message"/> says why, in words for the player.</summary>
public sealed class UpdateDownloadException(string message, Exception? inner = null) : Exception(message, inner);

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

/// <summary>
/// New versions of MapleTracker, from this project's GitHub releases.
/// <list type="bullet">
/// <item>Checking: one GET to <c>https://api.github.com/repos/{repo}/releases/latest</c>, through <see cref="GatedHttpClient"/>,
/// with a User-Agent naming this program. No key, nothing about the player. At start and every
/// <see cref="CheckInterval"/>, and when the player clicks "Check now". GitHub allows 60 such requests an hour.</item>
/// <item>Updating, only when the player chooses to: an installed MapleTracker (made by the installer, Velopack) reads the
/// release's <see cref="FeedFile"/> and downloads the package it needs from this project's release files on github.com
/// (<see cref="ReadFeedAsync"/>, <see cref="DownloadAsync"/>), through <see cref="GatedHttpClient"/> as well. Velopack checks
/// each package's size and SHA-256 against the feed before it uses it, and installs it when MapleTracker exits
/// (<see cref="GitHubReleaseSource"/>). A copy that wasn't installed (a development build, an old single exe) only
/// announces a new version, with a link to its release page.</item>
/// <item>Draft and pre-releases are never offered. Nor is a version the player chose to skip.</item>
/// <item>403 or 429 (GitHub's limit): waits <see cref="RetryAfterRefused"/>. Other failures: <see cref="RetryAfterFailure"/>.</item>
/// </list>
/// </summary>
public sealed class UpdateClient
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);
    public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RetryAfterRefused = TimeSpan.FromHours(1);
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(30);

    /// <summary>The installer's list of packages for Windows, attached to every release the installer workflow makes.</summary>
    public const string FeedFile = "releases.win.json";

    /// <summary>The largest package downloaded: the full package is about 80 MB.</summary>
    public const long MaxPackageBytes = 400L * 1024 * 1024;

    private const long MaxFeedBytes = 1024 * 1024;

    private static readonly Uri LatestUri = new($"https://api.github.com/repos/{AppInfo.Repository}/releases/latest");

    private readonly UpdateSettings _settings;
    private readonly GatedHttpClient _http;
    private readonly AppVersion? _current;
    private readonly TimeProvider _time;
    private readonly RequestPacer _pacer;
    private readonly Action? _saveSettings;
    private DateTimeOffset? _retryAt;

    /// <param name="currentVersion">This program's version (<see cref="AppInfo.Version"/>); "0.0.0" (a development build) never checks.</param>
    public UpdateClient(UpdateSettings settings, GatedHttpClient http, string currentVersion, TimeProvider? time = null, Action? saveSettings = null, TimeSpan? gap = null)
    {
        _settings = settings;
        _http = http;
        _current = AppVersion.Parse(currentVersion) is { } v && v > AppVersion.Zero ? v : null;
        _time = time ?? TimeProvider.System;
        _pacer = new RequestPacer(gap ?? MinimumGap, _time);
        _saveSettings = saveSettings;
    }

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
                    // A release that isn't one to announce (a draft, a pre-release) offers nothing.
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

    /// <summary>The release's <see cref="FeedFile"/>: which packages it has, with their sizes and checksums.</summary>
    /// <exception cref="UpdateDownloadException">The release has none, or it couldn't be read.</exception>
    public async Task<string> ReadFeedAsync(ReleaseInfo release, CancellationToken ct = default)
    {
        if (!release.Files.TryGetValue(FeedFile, out var url))
            throw new UpdateDownloadException($"v{release.Version} can't be installed from here: download it from its release page.");
        GatedResponse response;
        try
        {
            response = await _http.GetAsync(url, UserAgent, ct, "application/octet-stream").ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or NetworkPolicyException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new UpdateDownloadException("Couldn't reach GitHub.", ex);
        }
        if (response.StatusCode != HttpStatusCode.OK)
            throw new UpdateDownloadException($"GitHub answered {(int)response.StatusCode}.");
        if (response.Body.Length > MaxFeedBytes)
            throw new UpdateDownloadException("The release's package list is too large.");
        return response.Body;
    }

    /// <summary>
    /// Downloads one of the release's files to <paramref name="destination"/>: only a file the release has, only its expected
    /// size. Velopack checks its SHA-256 afterwards.
    /// </summary>
    /// <param name="progress">Bytes written so far.</param>
    /// <exception cref="UpdateDownloadException">It isn't one of the release's files, or the download failed.</exception>
    public async Task DownloadAsync(ReleaseInfo release, string fileName, string destination, long expectedBytes,
        IProgress<long>? progress = null, CancellationToken ct = default)
    {
        if (!release.Files.TryGetValue(fileName, out var url))
            throw new UpdateDownloadException($"v{release.Version} has no file {fileName}.");
        if (expectedBytes <= 0 || expectedBytes > MaxPackageBytes)
            throw new UpdateDownloadException($"{fileName} isn't a size MapleTracker downloads.");
        HttpStatusCode status;
        long bytes;
        try
        {
            (status, bytes) = await _http.DownloadAsync(url, UserAgent, destination, expectedBytes, progress, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or NetworkPolicyException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new UpdateDownloadException(ex is IOException ? "Couldn't save the download." : "The download stopped.", ex);
        }
        if (status != HttpStatusCode.OK) throw new UpdateDownloadException($"GitHub answered {(int)status}.");
        if (bytes != expectedBytes) throw new UpdateDownloadException("The download was incomplete.");
    }

    /// <summary>An update that is downloaded and installs when MapleTracker exits (null: none).</summary>
    public AppVersion? InstallsOnExit { get; private set; }

    public void MarkInstallsOnExit(AppVersion version)
    {
        InstallsOnExit = version;
        Changed?.Invoke();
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
}
