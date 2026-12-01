namespace MapleTracker.Core.MeowDb;

/// <summary>
/// Persisted meowdb (NiaDB) settings. Everything defaults to "off".
/// The toggle (<see cref="Enabled"/>) has no effect until <see cref="PermissionGranted"/> is set,
/// which the user does only after NiaDB has approved the permission request.
/// </summary>
public sealed class MeowDbSettings
{
    /// <summary>The user's on/off toggle.</summary>
    public bool Enabled { get; set; }

    /// <summary>Set by the user once NiaDB has replied with approval.</summary>
    public bool PermissionGranted { get; set; }

    /// <summary>Free-text note, e.g. the date of NiaDB's approval email.</summary>
    public string? PermissionNote { get; set; }

    /// <summary>Contact address NiaDB requires in the User-Agent. Only ever sent to meowdb.com.</summary>
    public string Contact { get; set; } = "";

    /// <summary>Public project URL (e.g. the GitHub repo) NiaDB requires in the User-Agent.</summary>
    public string ProjectUrl { get; set; } = "";

    /// <summary>Set automatically when meowdb answers 429 or 403. All requests stop until the user clears it.</summary>
    public DateTimeOffset? BlockedAt { get; set; }

    public int? BlockedStatusCode { get; set; }
}

public enum MeowDbStatus
{
    /// <summary>NiaDB has not approved access yet (the default). Nothing is ever fetched.</summary>
    NotApproved,

    /// <summary>Approved, but the contact or project URL needed for the User-Agent is missing.</summary>
    MissingContactDetails,

    /// <summary>meowdb answered 429/403; stopped until the user clears it.</summary>
    Blocked,

    /// <summary>Approved, but switched off by the user.</summary>
    Off,

    /// <summary>Approved and switched on: pages may be fetched, one every 10 seconds at most.</summary>
    On,
}

public static class MeowDbStatusRules
{
    public static MeowDbStatus Evaluate(MeowDbSettings s)
    {
        if (!s.PermissionGranted) return MeowDbStatus.NotApproved;
        if (string.IsNullOrWhiteSpace(s.Contact) || string.IsNullOrWhiteSpace(s.ProjectUrl))
            return MeowDbStatus.MissingContactDetails;
        if (s.BlockedAt is not null) return MeowDbStatus.Blocked;
        return s.Enabled ? MeowDbStatus.On : MeowDbStatus.Off;
    }
}
