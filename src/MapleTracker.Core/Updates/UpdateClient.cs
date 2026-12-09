using System.Net;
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

/// <summary>
/// New versions of MapleTracker, from this project's GitHub releases.
/// <list type="bullet">
/// <item>Checking: one GET to <c>https://api.github.com/repos/{repo}/releases/latest</c>, through <see cref="GatedHttpClient"/>,
/// with a User-Agent naming this program. No key, nothing about the player. At start and every
/// <see cref="CheckInterval"/>, and when the player clicks "Check now". GitHub allows 60 such requests an hour.</item>
/// <item>Nothing is downloaded and nothing is installed: a new version is only announced, with a link to its release page,
/// which opens in the player's browser. (A program that downloads and starts a new exe of itself looks like malware to
/// virus scanners.)</item>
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
