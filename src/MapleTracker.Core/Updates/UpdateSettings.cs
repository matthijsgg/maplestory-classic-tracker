namespace MapleTracker.Core.Updates;

/// <summary>Looking for a new version on GitHub (Updates/UpdateClient.cs).</summary>
public sealed class UpdateSettings
{
    /// <summary>Look for a new version at start and every 12 hours while running. Off: nothing is sent, unless "Check now".</summary>
    public bool CheckAutomatically { get; set; } = true;

    /// <summary>A version the player chose to skip ("0.1.4"): not offered again. A newer one is.</summary>
    public string? SkippedVersion { get; set; }
}
