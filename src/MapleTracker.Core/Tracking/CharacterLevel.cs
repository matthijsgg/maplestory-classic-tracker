using MapleTracker.Core.Settings;

namespace MapleTracker.Core.Tracking;

/// <summary>
/// The character's level. No reader reads the level number, so the player types it once and every level-up the
/// status bar shows adds one. It is saved in settings (<see cref="CharacterSettings"/>), so it carries over sessions
/// and restarts.
/// <para>A level-up the tracker didn't see (it wasn't running) would leave the level too low, so the EXP needed
/// for the level, learned from the status bar, is checked against what was learned before:</para>
/// <list type="bullet">
/// <item>No level-up seen since it was learned: it must be the same. If it isn't, the level changed while the
/// tracker was off.</item>
/// <item>Right after a level-up: it must be higher than the level before's, and at most
/// <see cref="MaxGrowthPerLevel"/> times as high.</item>
/// </list>
/// When a check fails the level is kept but marked <see cref="CharacterSettings.NeedsCheck"/> ("check your level")
/// until the player sets it again. A missed level-up isn't always caught: where the EXP table grows slowly, one
/// level more or less still fits.
/// </summary>
public sealed class CharacterLevel(CharacterSettings settings)
{
    /// <summary>The most the EXP needed grows from one level to the next (level 5 → 6: 135 → 372).</summary>
    public const double MaxGrowthPerLevel = 3.0;

    /// <summary>How far two learnings of the same level's requirement may differ (each is within 1%).</summary>
    private const double SameTolerance = 0.025;

    public CharacterSettings Settings => settings;

    public int? Level => settings.Level;

    public bool NeedsCheck => settings.NeedsCheck;

    /// <summary>Raised after anything that should be saved changed.</summary>
    public event Action? Changed;

    /// <summary>The player typed their level (null: unknown). Clears the check.</summary>
    public void Set(int? level)
    {
        if (level is { } l && (l < 1 || l > 250)) throw new ArgumentOutOfRangeException(nameof(level));
        settings.Level = level;
        settings.Requirement = null;
        settings.PreviousRequirement = null;
        settings.NeedsCheck = false;
        Changed?.Invoke();
    }

    /// <summary>The status bar showed a level-up.</summary>
    public void LevelUp()
    {
        if (settings.Level is not { } level) return;
        settings.Level = level + 1;
        settings.PreviousRequirement = settings.Requirement;
        settings.Requirement = null;
        Changed?.Invoke();
    }

    /// <summary>The EXP needed for the current level, as learned from the status bar (to within 1%).</summary>
    public void Learned(long requirement)
    {
        if (settings.Level is null || requirement <= 0) return;
        if (settings.Requirement is { } known)
        {
            if (Math.Abs(requirement - known) <= known * SameTolerance) return; // nothing new
            settings.NeedsCheck = true; // same level by our count, yet another requirement
        }
        else if (settings.PreviousRequirement is { } previous &&
                 (requirement <= previous || requirement > previous * MaxGrowthPerLevel))
        {
            settings.NeedsCheck = true;
        }
        settings.Requirement = requirement;
        Changed?.Invoke();
    }
}
