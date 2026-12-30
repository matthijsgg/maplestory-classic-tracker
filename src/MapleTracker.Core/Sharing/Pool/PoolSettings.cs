namespace MapleTracker.Core.Sharing.Pool;

/// <summary>
/// Sharing counts with other players (docs/SHARED-DATA-PLAN.md): off until the player switches it on, asked at most once.
/// Nothing here says who the player is: the install id is random, made the first time it is needed, and not derived from
/// the PC or a character.
/// </summary>
public sealed class PoolSettings
{
    /// <summary>"Share my counts". Off by default; nothing is built, queued or sent while off.</summary>
    public bool Enabled { get; set; }

    /// <summary>The one-time question was shown (whatever the answer): it isn't shown again.</summary>
    public bool Asked { get; set; }

    /// <summary>32 lowercase hex characters, random. Null until first needed; made again after "Delete what I shared".</summary>
    public string? InstallId { get; set; }

    /// <summary>
    /// The install's secret (64 hex), encrypted by the app for this Windows user (DPAPI) like the Cozy Markets key.
    /// Core never reads this field: it goes through <see cref="IPoolSecret"/>.
    /// </summary>
    public string? ProtectedSecret { get; set; }

    /// <summary>
    /// A random key (64 hex) that turns a session's start into its id when it has no stretches to take one from, so
    /// that id never changes. Never sent.
    /// </summary>
    public string? SessionKey { get; set; }

    /// <summary>
    /// Sessions that started at or before this were already queued (or were played before sharing was switched on):
    /// they are never built again. Null until sharing is first switched on.
    /// </summary>
    public DateTimeOffset? SentThrough { get; set; }
}

/// <summary>Where the install's secret is kept: the app keeps it DPAPI-encrypted in settings.json.</summary>
public interface IPoolSecret
{
    /// <summary>The secret, or null when there is none (or it can't be decrypted: another Windows user, another PC).</summary>
    string? Read();

    /// <summary>Stores a new secret; null removes it.</summary>
    void Write(string? secret);
}
