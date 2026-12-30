using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Tracking;

/// <summary>A line of the pickup log as read now.</summary>
/// <param name="Row">Its row on the log's line grid, counted downwards in the window (the newest line is lowest).</param>
/// <param name="Yellow">
/// Drawn in yellow: the party bonus ("Bonus EXP for PARTY (+2)"), or "You received EXP" for a kill by a party member
/// (yours are white).
/// </param>
/// <param name="Unsure">
/// Read, but not surely (a digit that barely beat another): like a reading with unknown characters, it counts only when
/// another reading agrees, or as the best reading of a line that faded first.
/// </param>
/// <param name="WeakName">
/// For an item line: the name is a drawn name that fit the line best, but not clearly enough to be sure of it. Without
/// this, a name read with every letter recognised is sure (<see cref="PickupEvent.SureName"/>).
/// </param>
/// <param name="NameGuess">
/// For an item line: the known name that, drawn, fit it best, even when not well enough to take (<see cref="PickupEvent.Guess"/>).
/// Over a bright background one line's letters read differently each time ("ester", "BI? J?ster", "Blu? Jester") while the
/// best fitting name stays the same: it tells the readings are of one line.
/// </param>
/// <param name="Strength">
/// How strongly the line stands out from its drop shadow, which tells its age: a new line starts at about 145 and loses
/// about 19 a second until it is gone, some 5 seconds later. Null when not measured.
/// </param>
public sealed record PickupLogLine(int Row, string Text, bool Yellow = false, bool Unsure = false, bool WeakName = false,
    string? NameGuess = null, int? Strength = null);

/// <summary>
/// Counts each message of the pickup log once.
/// <para>
/// The log is read several times a second while it changes, and each read of a line can come out a little
/// different: characters read as '?', a letter lost behind scenery, a line not read at all now and then. So
/// lines are followed by their place rather than matched as text: a new message appears at the bottom and
/// pushes the others up one row per message; old messages fade out where they are.
/// </para>
/// <para>
/// A line counts once, when a reading of it has no unknown characters or when two readings agree; it is
/// counted from the reading most of its readings agree on, with the most complete item name. A line that
/// fades before that counts from its best reading.
/// </para>
/// </summary>
public sealed class PickupLogTracker(PickupLogParser parser, TimeProvider? time = null)
{
    /// <summary>At most this many new messages between two reads.</summary>
    private const int MaxShift = 8;

    /// <summary>A line missing from this many reads in a row, for at least <see cref="GoneAfter"/>, has faded out.</summary>
    private const int GoneAfterMissedReads = 3;

    private static readonly TimeSpan GoneAfter = TimeSpan.FromSeconds(1);

    /// <summary>A log read with no line where an earlier one was moved on entirely when this many lines read cleanly.</summary>
    private const int MovedOnCleanLines = 3;

    /// <summary>How long a counted line that faded is remembered, in case it was only unread (<see cref="Feed"/>).</summary>
    private static readonly TimeSpan FadedMemory = TimeSpan.FromSeconds(8);

    /// <summary>
    /// How much <see cref="PickupLogLine.Strength"/> a line loses a second as it fades (from about 145 when new), until
    /// <see cref="Fade"/> has measured it on this screen.
    /// </summary>
    public const int DefaultFadePerSecond = 19;

    /// <summary>
    /// A reading this much stronger than the line in its place is should be by now is a new message, however alike their
    /// text: lines only fade. Readings of one line scatter by about 15 either way. At <see cref="DefaultFadePerSecond"/>;
    /// it scales with the measured fade.
    /// </summary>
    public const int DefaultNewerBy = 35;

    /// <summary>
    /// A reading this much weaker than a line should be by now isn't that line: lines fade about 19 a second, and readings
    /// of one line scatter by about 15 either way (more over busy scenery). At <see cref="DefaultFadePerSecond"/>; it
    /// scales with the measured fade.
    /// </summary>
    public const int DefaultOlderBy = 45;

    /// <summary>A new line fades in over its first frames: until then, its strength says little about its age.</summary>
    private static readonly TimeSpan FadeIn = TimeSpan.FromSeconds(0.3);

    /// <summary>How this screen's lines fade, measured from the lines followed so far (kept over <see cref="Reset"/>).</summary>
    public LineFade Fade { get; } = new();

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private Dictionary<int, Line> _lines = new();

    /// <summary>Counted lines taken for faded, by the row they would be on now, and when they went.</summary>
    private Dictionary<int, (Line Line, DateTimeOffset Gone)> _faded = new();
    private int _read;

    /// <summary>The log as read now (any order). Returns the messages counted now, top (oldest) first.</summary>
    /// <remarks>
    /// A party bonus line is returned right after the EXP line above it (that line is counted first if it wasn't
    /// yet), so the kill it belongs to is always counted before it.
    /// </remarks>
    public IReadOnlyList<PickupEvent> Feed(IReadOnlyList<PickupLogLine> current)
    {
        _read++;
        var now = _time.GetUtcNow();
        var events = new List<(int Row, PickupEvent Event)>();
        _expWithoutBonus.Clear();
        var readings = current.GroupBy(c => c.Row).Select(g => g.First())
            .Select(c => new Reading(c.Row, c.Text, Sure(parser.Parse(c.Text), c), c.Yellow, c.Unsure, c.Strength, now)).ToList();

        var shift = Shift(readings);
        var bottom = readings.Count > 0 ? readings.Max(r => r.Row) : int.MinValue;
        // The whole log moved on at once (as many new messages as it shows, between two reads): nothing read now is
        // anywhere an earlier line could have moved to, and several lines read cleanly. Those clean lines are new messages,
        // not misreads of the lines in their places (a line read with unknown characters may still be an old one, moved
        // up further than the others' places tell).
        var movedOn = _lines.Count > 0 && readings.Count(r => r.Clean) >= MovedOnCleanLines &&
                      !readings.Any(r => Enumerable.Range(0, MaxShift + 1).Any(s =>
                          _lines.TryGetValue(r.Row + s, out var l) && (l.Matches(r) || l.Previous?.Matches(r) == true)));
        var lines = _lines.ToDictionary(kv => kv.Key - shift, kv => kv.Value);
        var faded = _faded.Where(kv => now - kv.Value.Gone <= FadedMemory).ToDictionary(kv => kv.Key - shift, kv => kv.Value);
        // Lines read again now where they were expected: they tell where the log is.
        var readAgain = readings.Where(r => lines.TryGetValue(r.Row, out var l) && l.Matches(r)).Select(r => r.Row).ToHashSet();
        foreach (var r in readings)
        {
            if (!lines.TryGetValue(r.Row, out var line))
            {
                // A counted line taken for faded, read again: it was only unread (scenery behind it), not gone (2026-12-23:
                // one Opal Ore counted twice, unread for four seconds over clouds while it moved up four rows).
                if (Unread(r, faded, lines, readAgain) is { } back)
                {
                    back.Line.Line.Add(r, _read, now);
                    lines[r.Row] = back.Line.Line;
                    faded.Remove(back.Row);
                    continue;
                }
                lines[r.Row] = new Line(r, _read, now, Fade) { CameIn = r.Row == bottom };
                continue;
            }
            if (line.Matches(r))
            {
                line.Add(r, _read, now);
                continue;
            }
            // Something else read where a line was. New messages appear at the bottom and push the others up (the
            // shift above), so this is mostly a misread of that line: it stands in for the line, counted only when
            // readings agree on it, and the line comes back when read as itself again.
            if (line.Previous is { } previous && previous.Matches(r))
            {
                previous.Add(r, _read, now);
                lines[r.Row] = previous;
                continue;
            }
            // The same message with another number, where one of the two wasn't sure of it: a digit read two ways.
            if (!line.Committed && line.SameButUnsureNumber(r))
            {
                line.Add(r, _read, now);
                continue;
            }
            if (line.Previous is null && !line.Committed) Commit(r.Row, line, events); // seen briefly, not counted yet
            // Far stronger than the line there is by now: a new message, not a misread of that line (two alike in a row).
            var newer = line.Newer(r) && line.Previous?.Newer(r) != false;
            lines[r.Row] = new Line(r, _read, now, Fade)
                { Previous = movedOn && r.Clean || newer ? null : line.Previous ?? line, CameIn = r.Row == bottom };
        }

        foreach (var (row, line) in lines.ToList())
        {
            if (_read - line.LastRead >= GoneAfterMissedReads && now - line.LastSeen >= GoneAfter)
            {
                Commit(row, line, events);
                lines.Remove(row);
                if (line.Committed) faded[row] = (line, now);
            }
            else if (line.Ready) Commit(row, line, events);
        }

        // A bonus line belongs to the EXP line right above it: count that one first, even when not sure of it yet.
        foreach (var (row, ev) in events.ToList())
            if (ev.Kind == PickupKind.ExpBonus && lines.TryGetValue(row - 1, out var above) && !above.Committed &&
                above.Best() is { Kind: PickupKind.Exp })
                Commit(row - 1, above, events);

        // An EXP line with another message right under it had no bonus line.
        foreach (var (row, line) in lines)
        {
            if (line is not { Committed: true, BelowChecked: false, Counted.Kind: PickupKind.Exp }) continue;
            if (!lines.TryGetValue(row + 1, out var below) || below.Best() is not { } next) continue;
            line.BelowChecked = true;
            if (next.Kind != PickupKind.ExpBonus) _expWithoutBonus.Add(line.Counted.Amount);
        }

        _lines = lines;
        _faded = faded;
        return events.OrderBy(e => e.Row).Select(e => e.Event).ToList();
    }

    private readonly List<long> _expWithoutBonus = new();

    /// <summary>
    /// The counted line taken for faded that <paramref name="r"/>, read where no line is, is a reading of; null when none.
    /// Measured by how faded it is: a reading that is itself old (a new message comes in strong) and no stronger than the
    /// line should be by now, where the line is now or further up (lines only move up; while nothing could be read the log
    /// may have moved without the tracker seeing it). Unmeasured: only where the line is now, and only above a newer line
    /// read again in its place (new messages appear at the bottom, never above newer ones).
    /// </summary>
    private (int Row, (Line Line, DateTimeOffset Gone) Line)? Unread(Reading r, Dictionary<int, (Line Line, DateTimeOffset Gone)> faded,
        Dictionary<int, Line> lines, HashSet<int> readAgain)
    {
        var fade = Fade;
        if (r.Strength is { } strength && strength <= fade.OldStrength)
        {
            foreach (var row in Enumerable.Range(r.Row, MaxShift + 1))
                if (faded.TryGetValue(row, out var gone) && gone.Line.Expected(r.At) is not null && gone.Line.Matches(r))
                    return (row, gone);
        }
        if (faded.TryGetValue(r.Row, out var here) && here.Line.Matches(r) && (r.Strength is null || here.Line.Expected(r.At) is null) &&
            lines.Any(kv => kv.Key > r.Row && readAgain.Contains(kv.Key) && kv.Value.FirstRead > here.Line.FirstRead))
            return (r.Row, here);
        return null;
    }

    /// <summary>An item's name is sure when every letter of it was recognised and the reader didn't call it weak.</summary>
    private static PickupEvent? Sure(PickupEvent? e, PickupLogLine line)
    {
        if (e is not { Kind: PickupKind.Item, ItemName: { } name }) return e;
        if (line.NameGuess is { } guess) e = e with { Guess = guess };
        return !line.WeakName && !line.Unsure && !name.Contains('?') && !name.Contains("..") ? e with { SureName = true } : e;
    }

    /// <summary>
    /// From the last <see cref="Feed"/>: amounts of EXP lines (counted now or before) found to have another message
    /// right under them, so no party bonus line.
    /// </summary>
    public IReadOnlyList<long> ExpWithoutBonus => _expWithoutBonus;

    /// <summary>
    /// The log's rows are numbered otherwise from now on: a line that was on row 30 is on row 30 + <paramref name="rows"/>. Without
    /// this, a window made larger would show every line where none was, and count them all again.
    /// </summary>
    public void Moved(int rows)
    {
        if (rows == 0) return;
        _lines = _lines.ToDictionary(kv => kv.Key + rows, kv => kv.Value);
        _faded = _faded.ToDictionary(kv => kv.Key + rows, kv => kv.Value);
    }

    public void Reset()
    {
        _lines = new();
        _faded = new();
    }

    /// <summary>
    /// How many rows the log moved up since the last read: the move under which most lines read now are
    /// where the same lines were before. New lines can only have appeared below the ones that moved.
    /// Of equally good moves, the smallest. A move no line read now confirms isn't one.
    /// </summary>
    private int Shift(List<Reading> readings)
    {
        if (_lines.Count == 0 || readings.Count == 0) return 0;
        var best = 0;
        var bestScore = int.MinValue;
        for (var s = 0; s <= MaxShift; s++)
        {
            var score = 0;
            var matches = 0;
            var lowestMatch = int.MinValue;
            var unmatched = new List<int>();
            foreach (var r in readings)
            {
                if (!_lines.TryGetValue(r.Row + s, out var line)) unmatched.Add(r.Row);
                // A misread standing in for a line doesn't hide it: one "+48" read for a "+43" made the move after it
                // go unseen, and the "+43" one row up counted again (2026-12-23).
                else if (line.Matches(r) || line.Previous?.Matches(r) == true)
                {
                    matches++;
                    score += 2;
                    lowestMatch = Math.Max(lowestMatch, r.Row);
                }
                else score--;
            }
            score -= unmatched.Count(row => row < lowestMatch);
            // A move needs a line seen where it moved to: else a misread of the bottom line would pass for a new
            // message pushing it up (one Red Feather Hat counted twice, 2026-12).
            if (s > 0 && matches == 0) continue;
            if (score > bestScore)
            {
                best = s;
                bestScore = score;
            }
        }
        return best;
    }

    private static void Commit(int row, Line line, List<(int Row, PickupEvent Event)> events)
    {
        if (line.Committed || line.Best() is not { } ev) return;
        if (line.Previous is { } previous)
        {
            // Standing in for a line: only readings that agree make it a message of its own, and the line's own
            // message, read again, isn't one.
            if (!line.Confirmed) return;
            if (previous.Counted is { } counted && (Reading.SameEvent(counted, ev) || line.AsFadedAs(previous)))
            {
                // The line's own message read again, or read otherwise ("+48" for its "+43") while just as faded as it:
                // a new message would come in strong (2026-12-23: a misread digit counted kills twice).
                line.Committed = true;
                line.Counted = counted;
                return;
            }
        }
        // Your kills are white; a party member's kill gives you the same message in yellow.
        if (ev.Kind == PickupKind.Exp && line.Yellow) ev = ev with { Kind = PickupKind.ExpPartner };
        line.Committed = true;
        line.Counted = ev;
        events.Add((row, ev));
    }

    /// <param name="Strength">See <see cref="PickupLogLine.Strength"/>.</param>
    /// <param name="At">When it was read.</param>
    private sealed record Reading(int Row, string Text, PickupEvent? Event, bool Yellow, bool Unsure, int? Strength, DateTimeOffset At)
    {
        /// <summary>Parsed, with every character recognised.</summary>
        public bool Clean => Event is not null && !Text.Contains('?') && !Unsure;

        public bool SameLine(Reading other)
        {
            if (Event is { } a && other.Event is { } b) return SameEvent(a, b);
            return FuzzyText.SimilarLine(Text, other.Text);
        }

        /// <remarks>Two item readings whose names fit the same known name best are of one line, read apart by their letters.</remarks>
        public static bool SameEvent(PickupEvent a, PickupEvent b) =>
            a.Kind == b.Kind && a.Amount == b.Amount &&
            (a.Kind != PickupKind.Item || FuzzyText.SameName(a.ItemName!, b.ItemName!, allowCutStart: true) ||
             FuzzyText.SimilarLine(a.ItemName!, b.ItemName!) ||
             // The start hidden behind scenery: "oth", "r Tooth" read where Wild Boar Tooth was (2026-12-23).
             FuzzyText.EndOf(a.ItemName!, b.ItemName!) || FuzzyText.EndOf(b.ItemName!, a.ItemName!) ||
             a.Guess is { } guess && string.Equals(guess, b.Guess, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class Line
    {
        private const int MaxReadings = 16;
        private readonly List<Reading> _readings = [];

        private readonly LineFade _fade;

        public Line(Reading first, int read, DateTimeOffset now, LineFade fade)
        {
            _fade = fade;
            FirstRead = read;
            FirstSeen = now;
            Add(first, read, now);
        }

        /// <summary>The read it was first seen in.</summary>
        public int FirstRead { get; }

        public int LastRead { get; private set; }
        public DateTimeOffset LastSeen { get; private set; }
        public bool Committed { get; set; }

        /// <summary>The message counted for this line, once committed.</summary>
        public PickupEvent? Counted { get; set; }

        /// <summary>
        /// The line this one was read in the place of (<see cref="Feed"/>): while set, this is likely a misread of it.
        /// </summary>
        public Line? Previous { get; init; }

        /// <summary>Two readings agree on its message.</summary>
        public bool Confirmed => Agreeing().Count() >= 2;

        /// <summary>For a counted EXP line: whether the line under it has been looked at for a bonus.</summary>
        public bool BelowChecked { get; set; }

        public void Add(Reading r, int read, DateTimeOffset now)
        {
            if (_readings.Count < MaxReadings) _readings.Add(r);
            if (r.Strength is { } s)
            {
                _strengths.Add((now, s));
                if (_strengths.Count > 3) _strengths.RemoveAt(0);
                if (CameIn && !_earlyDone)
                {
                    if (now - FirstSeen <= LineFade.EarlyFor) _earlyStrongest = Math.Max(_earlyStrongest ?? 0, s);
                    else
                    {
                        _earlyDone = true;
                        if (_earlyStrongest is { } strongest) _fade.NewLine(strongest);
                    }
                }
                // Past its fade-in, how fast this line fades tells how this screen's lines fade.
                if (now - FirstSeen >= FadeIn)
                {
                    if (_fadeFrom is not { } from) _fadeFrom = (now, s);
                    else if (now - from.At >= LineFade.MinSpan)
                    {
                        _fade.Measured(from.Strength, s, now - from.At);
                        _fadeFrom = (now, s);
                    }
                }
            }
            LastRead = read;
            LastSeen = now;
        }

        private readonly List<(DateTimeOffset At, int Strength)> _strengths = [];

        /// <summary>The reading the line's fade is measured from next.</summary>
        private (DateTimeOffset At, int Strength)? _fadeFrom;

        /// <summary>First read at the bottom of the log, where new messages come in: its early readings tell how strong a new line is.</summary>
        public bool CameIn { get; init; }

        /// <summary>The strongest of its readings over its first <see cref="LineFade.EarlyFor"/>, until reported to the fade.</summary>
        private int? _earlyStrongest;
        private bool _earlyDone;

        /// <summary>
        /// How strong the line should be at <paramref name="at"/>: the strongest of its last few measured readings, faded
        /// since; null unmeasured. The strongest, as a line fades in over its first frames (107, then 143) and a reading
        /// over busy scenery can come out weak: the line is never weaker than it showed itself to be.
        /// </summary>
        public int? Expected(DateTimeOffset at) =>
            _strengths.Count == 0 ? null : (int)_strengths.Max(x => x.Strength - _fade.PerSecond * (at - x.At).TotalSeconds);

        /// <summary>
        /// Measured, this line is no stronger than <paramref name="other"/> should be by now (give or take
        /// <see cref="LineFade.NewerBy"/>), and old itself (<see cref="LineFade.OldStrength"/>): read where that line was, it is that line.
        /// </summary>
        public bool AsFadedAs(Line other) =>
            _strengths.Count > 0 && _strengths[^1] is var last && last.Strength <= _fade.OldStrength &&
            other.Expected(last.At) is { } e && last.Strength < e + _fade.NewerBy;

        /// <summary>
        /// <paramref name="r"/> is far stronger than this line is by now: a new message, whatever its text. Not for a line
        /// first seen a moment ago and measured once: it may have been fading in then (107, and 143 a frame later).
        /// </summary>
        public bool Newer(Reading r) =>
            (_strengths.Count >= 2 || r.At - FirstSeen >= FadeIn) && r.Strength is { } s && Expected(r.At) is { } e && s >= e + _fade.NewerBy;

        /// <summary>When it was first seen.</summary>
        public DateTimeOffset FirstSeen { get; }

        /// <summary><paramref name="r"/> is far weaker than this line can be by now: another, older line.</summary>
        public bool Older(Reading r) => r.Strength is { } s && Expected(r.At) is { } e && s <= e - _fade.OlderBy;

        public bool Matches(Reading r) => !Newer(r) && !Older(r) && _readings.Any(x => x.SameLine(r));

        /// <summary>
        /// <paramref name="r"/> reads this line's message with another number, and either it or every reading of this line so far
        /// was unsure of the number (<see cref="PickupLogLine.Unsure"/>).
        /// </summary>
        public bool SameButUnsureNumber(Reading r) =>
            r.Event is { } b && (r.Unsure || _readings.All(x => x.Unsure || x.Event is null)) &&
            _readings.Any(x => x.Event is { } a && Reading.SameEvent(a, b with { Amount = a.Amount }));

        /// <summary>Read in yellow more often than in white.</summary>
        public bool Yellow => _readings.Count(r => r.Yellow) * 2 > _readings.Count;

        /// <summary>Ready to count: a clean reading, or two readings that agree (only those, read in another line's place).</summary>
        public bool Ready => !Committed && (Previous is null && _readings.Any(r => r.Clean) || Confirmed);

        /// <summary>The parsed readings of the message most readings agree on (clean ones count double).</summary>
        private IEnumerable<PickupEvent> Agreeing() =>
            _readings.Where(r => r.Event is not null)
                .GroupBy(r => (r.Event!.Kind, r.Event.Amount))
                .OrderByDescending(g => g.Sum(r => r.Clean ? 2 : 1))
                .FirstOrDefault()?.Select(r => r.Event!) ?? [];

        /// <summary>The message as best read: for an item, the name with the most recognised letters.</summary>
        public PickupEvent? Best()
        {
            var agreeing = Agreeing().ToList();
            if (agreeing.Count == 0) return null;
            if (agreeing[0].Kind != PickupKind.Item) return agreeing[0];
            // A name read for sure wins; then the one with the most recognised letters.
            var group = agreeing.GroupBy(e => e.ItemName!, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Any(e => e.SureName)).ThenByDescending(g => FuzzyText.Quality(g.Key)).ThenByDescending(g => g.Count())
                .First();
            var tab = agreeing.Select(e => e.Tab).Where(t => t is not null).OrderBy(FuzzyText.Unknown).FirstOrDefault();
            // The guess most readings made, for an unidentified drop's "probably".
            var guess = agreeing.Select(e => e.Guess).Where(g => g is not null).GroupBy(g => g, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            return group.First() with { Tab = tab, SureName = group.Any(e => e.SureName), Guess = guess };
        }
    }
}
