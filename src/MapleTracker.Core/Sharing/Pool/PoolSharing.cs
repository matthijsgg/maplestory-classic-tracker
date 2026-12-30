using System.Net;
using System.Security.Cryptography;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Network;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Sharing.Pool;

/// <summary>What switching sharing on now would send: the newest saved session's bodies, exactly as they would go.</summary>
/// <param name="Through">That session's start: sessions up to it are then done. Null when there is no session yet.</param>
public sealed record PoolPreview(DateTimeOffset? Through, IReadOnlyList<PoolUpload> Uploads)
{
    /// <summary>Records of that session not in <see cref="Uploads"/> because their map couldn't be named for sure.</summary>
    public int StretchesLeftOut { get; init; }

    /// <inheritdoc cref="StretchesLeftOut"/>
    public int MapsLeftOut { get; init; }

    /// <summary>The game data isn't loaded yet, so maps can't be named: nothing to show until it is.</summary>
    public bool WaitingForGameData { get; init; }
}

/// <summary>What the Sharing page says about it.</summary>
public enum PoolStatus
{
    /// <summary>No server yet (<see cref="PoolEndpoint.Host"/> is null): nothing can be sent.</summary>
    Unavailable,
    Off,
    On,
}

/// <summary>
/// Sharing counts with other players, from the app's side (docs/shared-data/APP-CLIENT.md): opt-in, the preview, the
/// queue and the upload.
/// <list type="bullet">
/// <item>Without a client (not live) or switched off, nothing is built, queued or sent, on every path.</item>
/// <item>Switching on queues exactly the bodies previewed; from then on each saved session is built once
/// (<see cref="Enqueue"/>) and sent in the background (<see cref="SendAsync"/>).</item>
/// <item>Switching off stops at once: what was waiting is deleted, a send under way is cancelled.</item>
/// </list>
/// </summary>
public sealed class PoolSharing
{
    private readonly PoolSettings _settings;
    private readonly IPoolSecret _secret;
    private readonly PoolClient? _client;
    private readonly TimeProvider _time;
    private readonly Action _saveSettings;
    private readonly Func<string?, string?> _jobOf;
    private readonly Func<GameMapNames?> _mapNames;
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly object _lock = new();
    private CancellationTokenSource _stop = new();

    /// <param name="client">Null while sharing isn't live (<see cref="PoolClient.Create"/>): then nothing ever happens.</param>
    /// <param name="queueDirectory">Where bodies wait: <c>pool-queue</c> in the data folder.</param>
    /// <param name="jobOf">
    /// A session's character id (<see cref="SessionRecord.Character"/>) → that character's job key, as the character book knows it
    /// when the body is built (<c>book.Get(id)?.Job</c>); null when not known. A job confirmed after the session is used if its
    /// body isn't built yet; a body already built is never rebuilt.
    /// </param>
    /// <param name="mapNames">
    /// The loaded game data build's map names (<see cref="GameDataStore.MapNameIndex"/>); null until it is loaded. Maps are sent by
    /// that build's names (CONTRACT section 0), so until then nothing is built: sessions wait, and the preview says so. Records of
    /// another build are left out (their maps can't be named).
    /// </param>
    public PoolSharing(PoolSettings settings, IPoolSecret secret, PoolClient? client, string queueDirectory, Func<GameMapNames?> mapNames,
        TimeProvider? time = null, Action? saveSettings = null, Func<string?, string?>? jobOf = null)
    {
        _jobOf = jobOf ?? (_ => null);
        _mapNames = mapNames;
        _settings = settings;
        _secret = secret;
        _client = client;
        _time = time ?? TimeProvider.System;
        _saveSettings = saveSettings ?? (() => { });
        Queue = new PoolQueue(queueDirectory, _time);
    }

    public static string DefaultQueueDirectory => Path.Combine(AppInfo.SettingsDirectory, "pool-queue");

    public PoolQueue Queue { get; }

    /// <summary>Something changed (sent, switched, deleted): show it again. Can come from any thread.</summary>
    public event Action? Changed;

    public PoolStatus Status => _client is null ? PoolStatus.Unavailable : _settings.Enabled ? PoolStatus.On : PoolStatus.Off;

    public bool IsOn => Status == PoolStatus.On;

    /// <summary>The host it sends to, when live.</summary>
    public string? Host => _client?.Host;

    /// <summary>Why the last send or delete didn't go through; null when it did.</summary>
    public string? Problem { get; private set; }

    public DateTimeOffset? LastSent { get; private set; }

    /// <summary>
    /// What switching on now would send: the newest session in <paramref name="history"/>, unless it was already done or is
    /// too old for the server. Empty while not live. Makes the install's random id the first time (nothing is sent).
    /// </summary>
    public PoolPreview Preview(IReadOnlyList<SessionRecord> history)
    {
        if (_client is null || history.Count == 0) return new PoolPreview(null, []);
        var latest = history.MaxBy(s => s.Started)!;
        if (_settings.SentThrough is { } through && latest.Started <= through) return new PoolPreview(latest.Started, []);
        if (_mapNames() is not { } names) return new PoolPreview(latest.Started, []) { WaitingForGameData = true };
        var built = Build(latest, names);
        return new PoolPreview(latest.Started, built.Uploads) { StretchesLeftOut = built.StretchesLeftOut, MapsLeftOut = built.MapsLeftOut };
    }

    /// <summary>
    /// The one-time question is due: live, off, never asked, and the newest session has something to send. Returns that
    /// preview, or null.
    /// </summary>
    public PoolPreview? QuestionDue(IReadOnlyList<SessionRecord> history)
    {
        if (_client is null || _settings.Enabled || _settings.Asked) return null;
        var preview = Preview(history);
        return preview.Uploads.Count > 0 ? preview : null;
    }

    /// <summary>The question was shown and answered (either way): it won't be asked again.</summary>
    public void MarkAsked()
    {
        _settings.Asked = true;
        _saveSettings();
    }

    /// <summary>
    /// Switches sharing on, queueing exactly <paramref name="previewed"/>'s bodies (what the player saw). Sessions up to its
    /// session are done; every later one is sent once saved. A preview made while the game data was loading has no bodies: its
    /// session is then built once the game data is there (<see cref="Enqueue"/>). False when not live.
    /// </summary>
    public bool Enable(PoolPreview previewed)
    {
        if (_client is null) return false;
        lock (_lock)
        {
            EnsureIdentity();
            _stop = new CancellationTokenSource();
            _settings.Enabled = true;
            _settings.Asked = true;
            foreach (var upload in previewed.Uploads) Queue.Add(upload);
            var through = previewed.Through ?? DateTimeOffset.MinValue;
            if (previewed.WaitingForGameData && through > DateTimeOffset.MinValue) through = through.AddTicks(-1); // its session still to build
            if (_settings.SentThrough is not { } done || done < through) _settings.SentThrough = through;
            Problem = null;
        }
        _saveSettings();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Switches sharing off: stops a send under way and deletes what was waiting. Sessions played meanwhile are never sent.</summary>
    public void Disable()
    {
        lock (_lock)
        {
            _settings.Enabled = false;
            _settings.Asked = true;
            _stop.Cancel();
            Queue.Clear();
        }
        _saveSettings();
        Changed?.Invoke();
    }

    /// <summary>
    /// Builds and queues the sessions saved since the last time (at start-up, after a reset, at exit). Only while on, and once
    /// the game data is loaded (maps are sent by its names): until then they wait. Sessions older than the server takes are
    /// skipped. Returns how many bodies were queued.
    /// </summary>
    public int Enqueue(IReadOnlyList<SessionRecord> sessions)
    {
        if (!IsOn || _mapNames() is not { } names) return 0;
        var queued = 0;
        lock (_lock)
        {
            if (!_settings.Enabled) return 0;
            var latest = sessions.Count == 0 ? (DateTimeOffset?)null : sessions.Max(s => s.Started);
            if (_settings.SentThrough is not { } through)
            {
                // On without a starting point (a hand-edited settings file): nothing before now is sent.
                _settings.SentThrough = latest ?? _time.GetUtcNow();
                _saveSettings();
                return 0;
            }
            var oldest = _time.GetUtcNow().AddDays(-ContributionBuilder.MaxAgeDays);
            foreach (var s in sessions.Where(s => s.Started > through).OrderBy(s => s.Started))
            {
                if (s.Ended >= oldest)
                {
                    var built = Build(s, names);
                    foreach (var upload in built.Uploads)
                    {
                        Queue.Add(upload);
                        queued++;
                    }
                    if (built.StretchesLeftOut + built.MapsLeftOut > 0)
                        Queue.Log(LeftOut(built.StretchesLeftOut, built.MapsLeftOut));
                }
                _settings.SentThrough = s.Started;
            }
        }
        if (_settings.SentThrough is not null) _saveSettings();
        if (queued > 0) Changed?.Invoke();
        return queued;
    }

    /// <summary>
    /// Sends what is waiting and due. Only while on and live; one at a time; cancelled by <paramref name="ct"/> (exit) or by
    /// switching off. Null when nothing was tried.
    /// </summary>
    public async Task<PoolFlush?> SendAsync(CancellationToken ct = default)
    {
        if (!IsOn || _client is null) return null;
        if (!await _sending.WaitAsync(0, ct).ConfigureAwait(false)) return null; // already sending
        try
        {
            CancellationToken stop;
            lock (_lock) stop = _stop.Token;
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, stop);
            if (!IsOn || Queue.Items().Count == 0) return null;
            if (_secret.Read() is not { } secret)
            {
                Problem = "The install's secret can't be read on this PC (another Windows user?). Delete what you shared, or switch off and on.";
                Changed?.Invoke();
                return null;
            }
            try
            {
                var result = await Queue.SendAsync(_client, secret, both.Token).ConfigureAwait(false);
                Problem = result.Problem;
                if (result.Sent > 0) LastSent = _time.GetUtcNow();
                Changed?.Invoke();
                return result;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>
    /// "Delete what I shared": asks the server to delete everything this install sent. On success sharing is off, the queue
    /// empty, and the install gets a new random id next time (the old one can't be used again).
    /// </summary>
    public async Task<bool> DeleteSharedAsync(CancellationToken ct = default)
    {
        if (_client is null) return false;
        string? id;
        lock (_lock) id = _settings.InstallId;
        if (id is null || _secret.Read() is not { } secret)
        {
            // Nothing was ever sent from here, or it can't be proven to be ours (the secret can't be read on this PC).
            Disable();
            if (id is not null) Problem = "The install's secret can't be read on this PC, so the server can't be asked to delete.";
            Changed?.Invoke();
            return id is null;
        }
        Disable();
        var answer = await _client.DeleteInstallAsync(id, secret, ct).ConfigureAwait(false);
        var done = answer.Status is HttpStatusCode.NoContent or HttpStatusCode.OK or HttpStatusCode.NotFound;
        if (done)
        {
            lock (_lock)
            {
                _settings.InstallId = null;
                _settings.SessionKey = null;
                _secret.Write(null);
                Problem = null;
            }
            Queue.Log("deleted on the server; a new install id will be made");
            _saveSettings();
        }
        else
        {
            Problem = answer.Status == PoolClient.NotReached
                ? "Couldn't reach the server to delete. Try again later."
                : $"The server didn't delete it ({(int)answer.Status}). Try again later.";
            Queue.Log($"delete failed: {(int)answer.Status}");
        }
        Changed?.Invoke();
        return done;
    }

    private PoolContribution Build(SessionRecord session, GameMapNames names)
    {
        var identity = EnsureIdentity();
        return ContributionBuilder.Contribute(session, identity, _time.GetUtcNow(), _jobOf(session.Character),
            build => build == names.Build ? names : null);
    }

    /// <summary>"2 stretches and 1 map line left out: map not recognised"; empty when none.</summary>
    public static string LeftOut(int stretches, int maps)
    {
        static string Count(int n, string one) => n == 1 ? $"1 {one}" : $"{n:N0} {one}s";
        var parts = new List<string>();
        if (stretches > 0) parts.Add(Count(stretches, "stretch").Replace("stretchs", "stretches", StringComparison.Ordinal));
        if (maps > 0) parts.Add(Count(maps, "map line"));
        return parts.Count == 0 ? "" : string.Join(" and ", parts) + " left out: map not recognised";
    }

    /// <summary>The random install id, its secret and session key, made the first time they're needed.</summary>
    private PoolIdentity EnsureIdentity()
    {
        lock (_lock)
        {
            var changed = false;
            if (_settings.InstallId is null || _secret.Read() is null)
            {
                _settings.InstallId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
                _secret.Write(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));
                changed = true;
            }
            if (_settings.SessionKey is null)
            {
                _settings.SessionKey = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                changed = true;
            }
            if (changed) _saveSettings();
            return new PoolIdentity(_settings.InstallId!, _settings.SessionKey!);
        }
    }
}
