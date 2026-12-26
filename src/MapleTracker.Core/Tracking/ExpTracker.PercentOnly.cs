namespace MapleTracker.Core.Tracking;

/// <summary>
/// When a level needs about 1M EXP or more, the bar shows only a percentage ("EXP.[58.47%]"). EXP is then that percentage of
/// what the level needs by <see cref="ExpTable"/>, so it needs the level; without one only the percentage is followed.
/// <list type="bullet">
/// <item>Gains are taken from the first percentage of the level (or from the last exact number), never step by step: a step
/// of 0.01% is 100 EXP or more, and rounding would pile up.</item>
/// <item>Between steps the EXP messages refine the figure, by one step at most: the percentage always wins.</item>
/// <item>No number checks a percentage. So a drop, or a jump of more than <see cref="MaxStep"/>, only counts once another
/// percentage close to it was read, or the level boxes show the next level: the same picture misreads the same way however
/// often it is read.</item>
/// </list>
/// </summary>
public sealed partial class ExpTracker
{
    /// <summary>A rise of more than this, in % of a level, waits for a second reading that fits it.</summary>
    public const decimal MaxStep = 1m;

    /// <summary>A drop of more than this, in % of a level, is a level-up; a death costs less.</summary>
    private const decimal BigDrop = 20m;

    /// <summary>The percentage's last digit.</summary>
    private const double Step = 0.01;

    /// <summary>How long a big drop may contradict the level boxes before it is followed (and counts nothing).</summary>
    private static readonly TimeSpan ContradictionTime = TimeSpan.FromSeconds(30);

    /// <summary>A stretch at one level without a loss.</summary>
    /// <param name="Need">What the level needs; null when the level isn't known.</param>
    /// <param name="Base">The EXP into the level it started at.</param>
    private readonly record struct Segment(int? Level, long? Need, double Base);

    private Segment _segment;
    private decimal? _percent; // null: the bar shows the exact number
    private decimal? _percentBefore; // before the last step: falling back to there corrects a misread, it is no death
    private decimal _percentTop; // the most reached in the segment, so nothing counts twice
    private decimal? _pendingPercent;
    private (decimal First, decimal Last, DateTimeOffset Since)? _held; // a drop or a jump that nothing confirmed yet
    private bool _percentProven; // another percentage fitted the first one read
    private bool _frozen; // the level isn't known for certain now
    private long _segmentCounted;
    private long _messagesSinceStep;
    private int? _exactLevel; // the level when the last exact number was read
    private bool _derived;

    // Play time at which nothing could be counted, for want of a level: rates leave it out.
    private TimeSpan _frozenAt, _countingSince, _percentSince, _uncounted;
    private readonly Queue<(TimeSpan At, double Percent)> _recentPercents = new();

    /// <summary>The bar shows only a percentage.</summary>
    public bool PercentOnly => _percent is not null;

    /// <summary>Percentage points gained while the bar showed nothing else, over all levels.</summary>
    public double PercentGained { get; private set; }

    /// <summary>
    /// Drops that the level boxes said were no level-up. Whoever tracks the level should have it checked
    /// (<see cref="CharacterLevel.Doubt"/>).
    /// </summary>
    public int Contradictions { get; private set; }

    /// <summary>The level the exact numbers fed are at: what a bar that then shows only a percentage goes on from.</summary>
    public int? ExactLevel
    {
        set
        {
            if (!PercentOnly) _exactLevel = value;
        }
    }

    /// <summary>The EXP field wasn't read: percentages alone must be read twice in a row to start following them.</summary>
    public void Unread()
    {
        if (!PercentOnly) _pendingPercent = null;
    }

    /// <summary>Feed a reading of a bar that shows only a percentage. Returns false if it was rejected or held back.</summary>
    /// <param name="level">The character's level; null when not known for certain.</param>
    /// <param name="screenLevel">What the level boxes show right now; null when not read.</param>
    public bool FeedPercent(decimal percent, int? level, int? screenLevel = null)
    {
        CountPlayTime();
        if (percent < 0 || percent > 100) return false;
        // At a level that needs less, the bar has a number: it wasn't seen, or the level is wrong.
        if (!PercentOnly && SettledRequirement < ExpTable.MinPercentOnly) return false;
        if (level is { } l && !(ExpTable.ToNext(l) >= ExpTable.MinPercentOnly)) level = null;

        // Read twice the same; or, while it rises with every reading, not less the second time.
        var before = _pendingPercent;
        _pendingPercent = percent;
        if (before is not { } v || percent < v || percent - v > MaxStep) return false;

        if (!PercentOnly) StartPercentOnly(v, level);
        return Follow(v, level, screenLevel);
    }

    /// <summary>
    /// The level boxes show the next level. Returns whether that fits the bar: a drop or jump waits for just this, and is
    /// counted as the level-up now.
    /// </summary>
    public bool LevelRead(int level)
    {
        if (!PercentOnly || _segment.Level is null) return true;
        if (_held is not { } held || _segment.Level != level - 1) return false;
        FinishLevel(held.Last, level);
        return true;
    }

    /// <summary>An EXP message: moves the figure on until the percentage does.</summary>
    public void Message(long exp)
    {
        if (!PercentOnly || _held is not null || exp <= 0) return;
        _messagesSinceStep += exp;
        CountSegment();
    }

    private void StartPercentOnly(decimal first, int? level)
    {
        _percentSince = _playTime;
        if (_current is { } exact)
        {
            // From the last exact number on, so the gain up to the first percentage isn't lost.
            var table = _exactLevel is { } l ? ExpTable.ToNext(l) : null;
            var need = SettledRequirement is { } learned && (table is null || Math.Abs(learned - table.Value) > table * 0.01) ? learned : table;
            (_percent, _percentProven) = (exact.Pct, !_suspect);
            StartSegment(new Segment(_exactLevel, need, exact.Exp), exact.Pct);
            _frozen = false;
        }
        else
        {
            (_percent, _percentProven) = (first, false);
            StartSegment(SegmentAt(level, first), first);
            _frozen = level is null;
        }
        _frozenAt = _playTime;
        _current = null;
        _pending = null;
        _suspect = false;
        _held = null;
        _percentBefore = null;
    }

    private static Segment SegmentAt(int? level, decimal percent)
    {
        var need = level is { } l ? ExpTable.ToNext(l) : null;
        return new Segment(level, need, (double)percent / 100 * (need ?? 0));
    }

    private void StartSegment(Segment segment, decimal at)
    {
        _segment = segment;
        _segmentCounted = 0;
        _messagesSinceStep = 0;
        _percentTop = at;
    }

    private bool Follow(decimal v, int? level, int? screenLevel)
    {
        var current = _percent!.Value;
        if (v == current)
        {
            _held = null;
            UseLevel(level);
            CountSegment();
            return true;
        }
        var step = v > current && v - current <= MaxStep;
        if (step || (v < current && v >= _percentBefore))
        {
            // The usual gain; or back to before the last step, which was a misread then.
            _percentBefore = step ? current : null;
            _percentProven |= step;
            _held = null;
            MoveTo(v);
            UseLevel(level);
            CountSegment();
            return true;
        }

        if (_segment.Level is { } at && level == at + 1)
        {
            FinishLevel(v, level);
            return true;
        }
        var now = _time.GetUtcNow();
        if (_held is not { } held || v < held.Last || v - held.Last > MaxStep)
        {
            _held = (v, v, now);
            return false;
        }
        if (v == held.Last) return false; // the same picture again proves nothing

        var bigDrop = current - held.First > BigDrop;
        if (!_percentProven)
        {
            // The very first percentage may have been the misread: nothing counts from it. If it was right, that was a
            // level-up, and unless the level boxes are read the level is wrong now.
            if (bigDrop && (screenLevel is null || screenLevel != _segment.Level)) Contradictions++;
            Restart(v, level);
            return true;
        }
        if (bigDrop)
        {
            if (_segment.Level is { } still && screenLevel == still)
            {
                _held = held with { Last = v };
                if (now - held.Since <= ContradictionTime) return false;
                Contradictions++;
                Restart(v, level);
                return true;
            }
            FinishLevel(v, _segment.Level is { } old ? old + 1 : level);
            return true;
        }
        if (v < current)
        {
            Deaths++;
            if (_segment.Need is { } need && !_frozen) LostSession += (long)Math.Round((double)(current - held.First) / 100 * need);
            _percent = held.First;
            StartSegment(SegmentAt(_segment.Level, held.First), held.First);
        }
        _held = null;
        _percentBefore = null;
        MoveTo(v);
        UseLevel(level);
        CountSegment();
        return true;
    }

    /// <summary>Go on from here, counting nothing for how it got here.</summary>
    private void Restart(decimal v, int? level)
    {
        (_percent, _percentProven, _percentBefore, _held) = (v, true, null, null);
        StartSegment(SegmentAt(_segment.Level, v), v);
        UseLevel(level);
    }

    private void MoveTo(decimal v)
    {
        _percent = v;
        _messagesSinceStep = 0;
        if (v <= _percentTop) return;
        GainPercent((double)(v - _percentTop));
        _percentTop = v;
    }

    /// <summary>A level-up: the rest of the old level, and what the bar shows of the new one, which starts at exactly 0.</summary>
    private void FinishLevel(decimal v, int? newLevel)
    {
        if (_segment.Need is { } need && !_frozen) CountUpTo(need - _segment.Base);
        else if (_segment.Need is null && _frozen)
        {
            // The level wasn't known until now: its time is left out for good, nothing catches up.
            _uncounted += _playTime - _frozenAt;
            _countingSince = _frozenAt = _playTime;
        }
        GainPercent((double)(100 - _percentTop));
        LevelUps++;
        var next = newLevel is { } l ? ExpTable.ToNext(l) : null;
        StartSegment(new Segment(next is null ? null : newLevel, next, 0), 0);
        if (next is null) Freeze();
        (_percentProven, _percentBefore, _held) = (true, null, null);
        MoveTo(v);
        CountSegment();
    }

    /// <summary>
    /// The level as known now. Not known for certain: nothing is counted until it is; the same level again then catches up.
    /// Another one: EXP counts from here on.
    /// </summary>
    private void UseLevel(int? level)
    {
        if (level is null)
        {
            Freeze();
            return;
        }
        if (level != _segment.Level)
        {
            Freeze();
            _uncounted += _playTime > _frozenAt ? _playTime - _frozenAt : TimeSpan.Zero;
            _countingSince = _playTime;
            StartSegment(SegmentAt(level, _percent!.Value), _percent.Value);
        }
        _frozen = false;
    }

    private void Freeze()
    {
        if (_frozen) return;
        _frozen = true;
        _frozenAt = _playTime;
    }

    private double PercentExp(long need) => (double)_percent!.Value / 100 * need + Math.Min(_messagesSinceStep, need * Step / 100);

    private void CountSegment()
    {
        if (_segment.Need is { } need && !_frozen) CountUpTo(Math.Min(PercentExp(need), need) - _segment.Base);
    }

    /// <summary>The segment gave this much so far; what was counted already is never taken back.</summary>
    private void CountUpTo(double total)
    {
        var gain = (long)Math.Round(total) - _segmentCounted;
        if (gain <= 0) return;
        _segmentCounted += gain;
        _derived = true;
        AddGain(gain);
    }

    private void GainPercent(double percent)
    {
        if (percent <= 0) return;
        PercentGained += percent;
        _recentPercents.Enqueue((_playTime, percent));
    }

    /// <summary>
    /// The bar shows the number again. When it fits the percentage the gain up to it counts, else (another character)
    /// nothing does.
    /// </summary>
    private bool BackToExact(long exp, decimal percent)
    {
        if (!ConfirmedTwice(exp, percent)) return false;
        var fits = percent >= _percent - 0.01m && percent - _percent <= MaxStep;
        if (fits && !_frozen && _segment.Need is { } need && Math.Abs(exp * 100.0 / need - (double)percent) <= 0.02)
            CountUpTo(exp - _segment.Base);
        if (_frozen)
        {
            _uncounted += _playTime > _frozenAt ? _playTime - _frozenAt : TimeSpan.Zero;
            _countingSince = _playTime;
        }
        (_percent, _held, _frozen) = (null, null, false);
        _current = (exp, percent);
        _pending = null;
        _suspect = false;
        (_requirementLow, _requirementHigh) = (0, double.PositiveInfinity);
        Narrow(exp, percent);
        return true;
    }

    /// <summary>As <see cref="Stats"/>, with rates over only the play time in which EXP could be counted.</summary>
    private ExpStats PercentStats()
    {
        while (_recentGains.Count > 0 && _playTime - _recentGains.Peek().At > RecentWindow) _recentGains.Dequeue();
        while (_recentPercents.Count > 0 && _playTime - _recentPercents.Peek().At > RecentWindow) _recentPercents.Dequeue();
        static double Rate(double gained, TimeSpan played) => played >= MinRateTime ? gained / played.TotalHours : 0;
        static TimeSpan Shorter(TimeSpan a, TimeSpan b) => a < b ? a : b;

        var uncounted = _uncounted + (_frozen && _playTime > _frozenAt ? _playTime - _frozenAt : TimeSpan.Zero);
        var recent = _frozen ? 0 : Rate(_recentGains.Sum(g => g.Gain), Shorter(RecentWindow, _playTime - _countingSince));
        var session = Rate(GainedSession, _playTime - uncounted);

        long? exp = _current?.Exp, toLevel = Requirement is { } r && _current is { } c ? Math.Max(0, r - c.Exp) : null;
        double? percentRate = null;
        if (_percent is { } percent)
        {
            percentRate = Rate(_recentPercents.Sum(g => g.Percent), Shorter(RecentWindow, _playTime - _percentSince));
            if (_segment.Need is { } need && !_frozen)
            {
                exp = (long)Math.Round(Math.Min(PercentExp(need), need));
                toLevel = need - exp;
            }
        }
        var hours = toLevel is { } left && recent > 0 ? left / recent
            : _percent is { } p && percentRate > 0 ? (double)(100 - p) / percentRate : null;
        return new ExpStats(exp, _percent ?? _current?.Pct, toLevel, GainedSession, LostSession, recent, session,
            hours is { } h ? LevelEtas.Hours(h) : null, LevelUps, Deaths)
        {
            Approximate = _derived || PercentOnly, PercentPerHour = percentRate,
        };
    }
}
