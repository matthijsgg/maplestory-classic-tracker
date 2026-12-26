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
/// <para>When the status bar's level boxes can be read (<see cref="Read"/>), the screen decides: the level follows
/// it, and while it is being read level-ups aren't counted on top (the boxes show the new level themselves) and the
/// checks above don't apply.</para>
/// <para>From <see cref="StrictFrom"/> on, the EXP itself is worked out from the level (the bar shows only a percentage),
/// and the boxes' digits 4 and 6–9 were never checked against a screenshot. So there a level read that is neither the
/// one known nor the next is not followed: the player is asked (<see cref="NeedsCheck"/>), and until then
/// <see cref="Trusted"/> is null.</para>
/// </summary>
public sealed class CharacterLevel(CharacterSettings settings, TimeProvider? time = null)
{
    /// <summary>How long after the last reading of the level boxes the level counts as read from the screen.</summary>
    public static readonly TimeSpan ReadRecently = TimeSpan.FromMinutes(2);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private DateTimeOffset _lastRead = DateTimeOffset.MinValue;

    /// <summary>The most the EXP needed grows from one level to the next (level 5 → 6: 135 → 372).</summary>
    public const double MaxGrowthPerLevel = 3.0;

    /// <summary>How far two learnings of the same level's requirement may differ (each is within 1%).</summary>
    private const double SameTolerance = 0.025;

    /// <summary>From here on a level read from the screen that doesn't follow from the one known is asked about.</summary>
    public const int StrictFrom = 55;

    /// <summary>The level boxes read as this, which doesn't fit the level known; null when they agree or aren't read.</summary>
    public int? ScreenDisagrees { get; private set; }

    /// <summary>The EXP bar didn't fit the level (<see cref="Doubt"/>): the same level read again doesn't settle it.</summary>
    private bool _barDoubts;

    public CharacterSettings Settings => settings;

    /// <summary>The level, when nothing speaks against it: to work EXP out from.</summary>
    public int? Trusted => settings.NeedsCheck ? null : settings.Level;

    public int? Level => settings.Level;

    public bool NeedsCheck => settings.NeedsCheck;

    /// <summary>The level was last read from the game's status bar, rather than typed or counted.</summary>
    public bool FromScreen => settings.ReadFromScreen;

    private bool ReadingNow => _time.GetUtcNow() - _lastRead <= ReadRecently;

    /// <summary>Raised after anything that should be saved changed.</summary>
    public event Action? Changed;

    /// <summary>The player typed their level (null: unknown). Clears the check.</summary>
    public void Set(int? level)
    {
        if (level is { } l && (l < 1 || l > 250)) throw new ArgumentOutOfRangeException(nameof(level));
        settings.ScreenMisread = level is null ? null
            : ScreenDisagrees is { } shown ? shown != level ? shown : null
            : level == settings.Level ? settings.ScreenMisread : null;
        ScreenDisagrees = null;
        _barDoubts = false;
        settings.Level = level;
        settings.Requirement = null;
        settings.PreviousRequirement = null;
        settings.NeedsCheck = false;
        settings.ReadFromScreen = false;
        Changed?.Invoke();
    }

    /// <summary>
    /// The status bar's level boxes showed this level (read the same twice). One more than known is a level-up; any
    /// other change means the known level was wrong, and the screen is right.
    /// </summary>
    public void Read(int level)
    {
        if (level < 1 || level > 250) return;
        if (level == settings.ScreenMisread && level != settings.Level) return; // the player said so
        if (settings.Level is { } known && level != known && level != known + 1 && Math.Max(level, known) >= StrictFrom)
        {
            if (ScreenDisagrees == level && settings.NeedsCheck) return;
            ScreenDisagrees = level;
            settings.NeedsCheck = true;
            settings.ReadFromScreen = false;
            Changed?.Invoke();
            return;
        }
        ScreenDisagrees = null;
        _lastRead = _time.GetUtcNow();
        if (settings.Level == level && _barDoubts) return;
        if (settings.Level == level)
        {
            if (!settings.NeedsCheck && settings.ReadFromScreen) return;
            settings.NeedsCheck = false;
            settings.ReadFromScreen = true;
            Changed?.Invoke();
            return;
        }
        if (settings.Level == level - 1)
        {
            settings.PreviousRequirement = settings.Requirement;
        }
        else
        {
            settings.PreviousRequirement = null;
        }
        _barDoubts = false;
        settings.ScreenMisread = null;
        settings.Requirement = null;
        settings.Level = level;
        settings.NeedsCheck = false;
        settings.ReadFromScreen = true;
        Changed?.Invoke();
    }

    /// <summary>
    /// The EXP bar and the level don't fit each other: ask the player. Only their answer or the next level read settles it.
    /// </summary>
    /// <param name="screen">What the level boxes read as, when that is what doesn't fit.</param>
    public void Doubt(int? screen = null)
    {
        if (settings.Level is null) return;
        if (screen is not null) ScreenDisagrees = screen;
        if (_barDoubts && settings.NeedsCheck) return;
        _barDoubts = true;
        settings.NeedsCheck = true;
        Changed?.Invoke();
    }

    /// <summary>The status bar showed a level-up.</summary>
    /// <param name="certain">Count it also while the boxes are read: the EXP worked out from the level needs it now.</param>
    public void LevelUp(bool certain = false)
    {
        // The level boxes show the new level: Read moves it, so it isn't counted twice.
        if (ReadingNow && !certain) return;
        if (settings.Level is not { } level) return;
        settings.Level = level + 1;
        settings.PreviousRequirement = settings.Requirement;
        settings.Requirement = null;
        settings.ScreenMisread = null;
        if (ScreenDisagrees == level + 1)
        {
            // The boxes were ahead of the bar: now they agree.
            ScreenDisagrees = null;
            _barDoubts = false;
            settings.NeedsCheck = false;
        }
        Changed?.Invoke();
    }

    /// <summary>The EXP needed for the current level, as learned from the status bar (to within 1%).</summary>
    public void Learned(long requirement)
    {
        if (settings.Level is null || requirement <= 0) return;
        // The boxes and the level known disagreed; the EXP needed is the boxes' level's: another character, or levels gained
        // while the tracker was off.
        if (ScreenDisagrees is { } shown && ExpTable.ToNext(shown) is { } needs && Math.Abs(requirement - needs) <= needs * 0.01)
        {
            Set(shown);
            settings.ScreenMisread = null;
        }
        if (settings.Requirement is { } known)
        {
            if (Math.Abs(requirement - known) <= known * SameTolerance) return; // nothing new
            // Same level by our count, yet another requirement. Read from the screen, the level is right and the
            // requirement kept was what's off (a level-up read before the old one was replaced).
            if (!ReadingNow) settings.NeedsCheck = true;
        }
        else if (!ReadingNow && settings.PreviousRequirement is { } previous &&
                 (requirement <= previous || requirement > previous * MaxGrowthPerLevel))
        {
            settings.NeedsCheck = true;
        }
        settings.Requirement = requirement;
        Changed?.Invoke();
    }
}
