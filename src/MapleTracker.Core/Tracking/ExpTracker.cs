namespace MapleTracker.Core.Tracking;

public sealed record ExpStats(
    long? CurrentExp,
    decimal? CurrentPercent,
    long? ExpToLevel,
    long GainedSession,
    long LostSession,
    double PerHourRecent,
    double PerHourSession,
    TimeSpan? TimeToLevel,
    int LevelUps,
    int Deaths)
{
    /// <summary>
    /// Some of the EXP was worked out from the bar's percentage and the EXP the level needs (<see cref="ExpTable"/>), not
    /// read: show it with "≈".
    /// </summary>
    public bool Approximate { get; init; }

    /// <summary>The level gained per hour, in percent, over the last minutes; only while the bar shows nothing but a percentage.</summary>
    public double? PercentPerHour { get; init; }

    /// <summary>The bar shows only a percentage and the level isn't known for certain: no EXP until the player gives it.</summary>
    public bool NeedsLevel { get; init; }
}

/// <summary>
/// Tracks EXP from status-bar readings (EXP number + percentage).
/// <list type="bullet">
/// <item>The EXP needed for the current level is learned from the readings themselves (EXP ÷ %), narrowed with
/// every reading, so no external EXP table is needed.</item>
/// <item>Readings that contradict what is known are rejected; a changed value with no way to check it must be
/// read twice in a row.</item>
/// <item>A big drop in percentage is a level-up; a small drop is a death (EXP loss).</item>
/// </list>
/// From about level 57 the bar shows only the percentage: see <see cref="FeedPercent"/>.
/// </summary>
public sealed partial class ExpTracker(TimeProvider? time = null)
{
    public static readonly TimeSpan RecentWindow = TimeSpan.FromMinutes(5);

    /// <summary>Gaps longer than this (game in background, AFK) do not count as play time.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(60);

    /// <summary>Play time needed before an EXP/h rate is shown.</summary>
    public static readonly TimeSpan MinRateTime = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    // Gains stamped with the play time they were made at, so the recent window only covers time played.
    private readonly Queue<(TimeSpan At, long Gain)> _recentGains = new();
    private (long Exp, decimal Pct)? _current;
    private (long Exp, decimal Pct)? _pending;

    /// <summary>The current value contradicted the one before it, so one of the two was a misread.</summary>
    private bool _suspect;
    private double _requirementLow, _requirementHigh = double.PositiveInfinity;
    private DateTimeOffset? _lastReadingAt;
    private TimeSpan _playTime;

    public long GainedSession { get; private set; }
    public long LostSession { get; private set; }
    public int LevelUps { get; private set; }
    public int Deaths { get; private set; }
    public TimeSpan PlayTime => _playTime;

    /// <summary>While paused (idle, see <see cref="ActivityMonitor"/>), readings add no play time.</summary>
    public bool Paused { get; set; }

    /// <summary>Takes idle time off the play time (back to the last activity).</summary>
    public void TakeOffPlayTime(TimeSpan time)
    {
        if (time > TimeSpan.Zero) _playTime = time > _playTime ? TimeSpan.Zero : _playTime - time;
    }

    /// <summary>Best estimate of the EXP needed for the current level, once known.</summary>
    public long? Requirement => PercentOnly ? _segment.Need : double.IsPositiveInfinity(_requirementHigh) || _requirementLow <= 0
        ? null
        : (long)Math.Round((_requirementLow + _requirementHigh) / 2);

    /// <summary>
    /// The requirement once known to within 1%, else null: precise enough to compare with another level's
    /// (see <see cref="CharacterLevel"/>).
    /// </summary>
    public long? SettledRequirement => !PercentOnly && Requirement is { } req && _requirementHigh / _requirementLow <= 1.01 ? req : null;

    /// <summary>Feed one reading. Returns false if it was rejected (or held back for confirmation).</summary>
    public bool Feed(long exp, decimal percent)
    {
        CountPlayTime();
        if (percent < 0 || percent > 100 || exp < 0) return false;
        _pendingPercent = null;
        if (PercentOnly) return BackToExact(exp, percent);

        if (_current is null)
        {
            if (!ConfirmedTwice(exp, percent)) return false;
            _current = (exp, percent);
            Narrow(exp, percent);
            return true;
        }

        var (oldExp, oldPct) = _current.Value;
        if (exp == oldExp && percent == oldPct)
        {
            _pending = null;
            return true;
        }

        var consistent = IsConsistent(exp, percent);
        var suspect = false;
        if (_suspect && consistent != true)
        {
            // The current value was followed although it contradicted the one before it. Either could have been
            // the misread, so a step from it proves nothing: follow this reading once it is read twice, but count
            // nothing. (Counting from a misread "0" or "47" is what added a whole level's EXP in one go.)
            if (!ConfirmedTwice(exp, percent)) return false;
            _requirementLow = 0;
            _requirementHigh = double.PositiveInfinity;
        }
        else if (exp > oldExp && percent >= oldPct && consistent != false)
        {
            // Normal gain. Must be seen twice if the requirement isn't known well enough to check it.
            if (consistent is null && !ConfirmedTwice(exp, percent)) return false;
            AddGain(exp - oldExp);
        }
        else if (exp < oldExp && percent < oldPct && IsLevelUp(exp, percent, oldPct, consistent))
        {
            // Level-up: % dropped from high to low. Gain = rest of the old level + EXP into the new one.
            if (!ConfirmedTwice(exp, percent)) return false;
            var rest = Requirement is { } req ? Math.Max(0, req - oldExp) : 0;
            AddGain(rest + exp);
            LevelUps++;
            _requirementLow = 0;
            _requirementHigh = double.PositiveInfinity;
        }
        else if (exp < oldExp && percent < oldPct && consistent != false)
        {
            // EXP went down a little: death penalty (or a misread). Must be seen twice.
            if (!ConfirmedTwice(exp, percent)) return false;
            LostSession += oldExp - exp;
            Deaths++;
        }
        else
        {
            // EXP and % disagree (a digit misread in one of them), or the reading doesn't fit what is known.
            // If it is read the same way twice, follow it from here on, but count nothing: counting a misread
            // (and then the correct value again) as a gain is what made EXP/h jump into the millions.
            if (!ConfirmedTwice(exp, percent)) return false;
            _requirementLow = 0;
            _requirementHigh = double.PositiveInfinity;
            suspect = true;
        }

        _suspect = suspect;
        _current = (exp, percent);
        _pending = null;
        Narrow(exp, percent);
        return true;
    }

    private void CountPlayTime()
    {
        var now = _time.GetUtcNow();
        if (!Paused && _lastReadingAt is { } last && now - last <= MaxGap) _playTime += now - last;
        _lastReadingAt = now;
    }

    public ExpStats Stats()
    {
        if (PercentOnly || _uncounted > TimeSpan.Zero) return PercentStats();
        while (_recentGains.Count > 0 && _playTime - _recentGains.Peek().At > RecentWindow) _recentGains.Dequeue();
        // No rate for the first minute: one kill in the first seconds would extrapolate to a huge number.
        var hasRate = _playTime >= MinRateTime;
        var recentSpan = Math.Min(RecentWindow.TotalHours, _playTime.TotalHours);
        var perHourRecent = hasRate ? _recentGains.Sum(g => g.Gain) / recentSpan : 0;
        var perHourSession = hasRate ? GainedSession / _playTime.TotalHours : 0;

        long? toLevel = Requirement is { } req && _current is { } cur ? Math.Max(0, req - cur.Exp) : null;
        TimeSpan? ttl = toLevel is { } t && perHourRecent > 0 ? TimeSpan.FromHours(t / perHourRecent) : null;

        return new ExpStats(_current?.Exp, _current?.Pct, toLevel, GainedSession, LostSession,
            perHourRecent, perHourSession, ttl, LevelUps, Deaths) { Approximate = _derived };
    }

    /// <summary>
    /// EXP and % both went down. After a death the reading still fits this level's requirement; after a level-up it doesn't.
    /// A drop of more than 20 percentage points is always a level-up (the death penalty is at most 10% in
    /// pre-Big Bang rules), which also covers tiny readings right after a level-up that can't be checked.
    /// </summary>
    private static bool IsLevelUp(long exp, decimal percent, decimal oldPct, bool? consistent) =>
        oldPct - percent > 20m || consistent == false;

    private void AddGain(long gain)
    {
        if (gain <= 0) return;
        GainedSession += gain;
        _recentGains.Enqueue((_playTime, gain));
    }

    private bool ConfirmedTwice(long exp, decimal pct)
    {
        if (_pending is { } p && p.Exp == exp && p.Pct == pct) return true;
        _pending = (exp, pct);
        return false;
    }

    /// <summary>
    /// The game shows % with two decimals, so the true value lies within ±0.01 of it.
    /// Each reading bounds the requirement: exp / (pct + 0.01)% ≤ requirement ≤ exp / (pct − 0.01)%.
    /// </summary>
    private void Narrow(long exp, decimal pct)
    {
        if (exp <= 0) return;
        var p = (double)pct;
        var low = exp / ((p + 0.01) / 100);
        var high = p > 0.01 ? exp / ((p - 0.01) / 100) : double.PositiveInfinity;
        var newLow = Math.Max(_requirementLow, low);
        var newHigh = Math.Min(_requirementHigh, high);
        if (newLow <= newHigh)
        {
            _requirementLow = newLow;
            _requirementHigh = newHigh;
        }
        else
        {
            _requirementLow = low; // contradiction: trust the latest reading
            _requirementHigh = high;
        }
    }

    /// <summary>True/false when the requirement is known well enough to check the reading, else null.</summary>
    private bool? IsConsistent(long exp, decimal pct)
    {
        if (Requirement is not { } req || _requirementHigh / _requirementLow > 1.05) return null;
        var expected = exp * 100.0 / req;
        return Math.Abs(expected - (double)pct) <= 0.02 + (double)pct * (_requirementHigh / _requirementLow - 1);
    }
}
