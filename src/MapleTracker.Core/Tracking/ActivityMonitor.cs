using MapleTracker.Core.Settings;

namespace MapleTracker.Core.Tracking;

/// <summary>
/// Decides whether the player is active or idle, for auto-pause. Activity is an EXP change, a pickup message
/// (which includes kills) or a map change; HP and MP don't count, since they change from regen while AFK.
/// <list type="bullet">
/// <item>After <see cref="AutoPauseSettings.IdleMinutes"/> without activity the session is idle, counted from
/// the last activity (<see cref="IdleSince"/>), so the wait itself is taken off too.</item>
/// <item>The next activity ends it at once.</item>
/// <item>With auto-pause off nothing goes idle, and switching it off while idle ends the idle stretch; time
/// already taken off stays off.</item>
/// </list>
/// The settings are read live, so a change applies at the next <see cref="Check"/>.
/// </summary>
public sealed class ActivityMonitor
{
    private readonly AutoPauseSettings _settings;
    private readonly TimeProvider _time;
    private TimeSpan _idleBefore;

    public ActivityMonitor(AutoPauseSettings settings, TimeProvider? time = null)
    {
        _settings = settings;
        _time = time ?? TimeProvider.System;
        LastActivity = _time.GetUtcNow();
        WasOff = !settings.Enabled;
    }

    public DateTimeOffset LastActivity { get; private set; }

    public bool IsIdle { get; private set; }

    /// <summary>When the current idle stretch began (the last activity), while idle.</summary>
    public DateTimeOffset? IdleSince => IsIdle ? LastActivity : null;

    /// <summary>Auto-pause was off at some point: the session's rates may include AFK time.</summary>
    public bool WasOff { get; private set; }

    /// <summary>All idle time taken off so far, the current stretch included.</summary>
    public TimeSpan IdleTime => _idleBefore + (IsIdle ? _time.GetUtcNow() - LastActivity : TimeSpan.Zero);

    /// <summary>Something happened in the game. Returns true when this ends an idle stretch.</summary>
    public bool Activity()
    {
        var now = _time.GetUtcNow();
        var resumed = EndIdle(now);
        LastActivity = now;
        return resumed;
    }

    /// <summary>
    /// Call regularly (about once a second). Returns <see cref="IdleChange.Started"/> when the session just went
    /// idle and <see cref="IdleChange.Ended"/> when auto-pause was switched off while idle.
    /// </summary>
    public IdleChange Check()
    {
        var now = _time.GetUtcNow();
        if (!_settings.Enabled)
        {
            WasOff = true;
            return EndIdle(now) ? IdleChange.Ended : IdleChange.None;
        }
        if (IsIdle || now - LastActivity < _settings.IdleAfter) return IdleChange.None;
        IsIdle = true;
        return IdleChange.Started;
    }

    private bool EndIdle(DateTimeOffset now)
    {
        if (!IsIdle) return false;
        _idleBefore += now - LastActivity;
        IsIdle = false;
        return true;
    }
}

public enum IdleChange
{
    None,
    Started,
    Ended,
}
