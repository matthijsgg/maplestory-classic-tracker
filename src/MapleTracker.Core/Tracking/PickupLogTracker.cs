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
public sealed record PickupLogLine(int Row, string Text, bool Yellow = false, bool Unsure = false);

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

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private Dictionary<int, Line> _lines = new();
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
            .Select(c => new Reading(c.Row, c.Text, parser.Parse(c.Text), c.Yellow, c.Unsure)).ToList();

        var shift = Shift(readings);
        // The whole log moved on at once (as many new messages as it shows, between two reads): nothing read now is
        // anywhere an earlier line could have moved to, and several lines read cleanly. Those clean lines are new messages,
        // not misreads of the lines in their places (a line read with unknown characters may still be an old one, moved
        // up further than the others' places tell).
        var movedOn = _lines.Count > 0 && readings.Count(r => r.Clean) >= MovedOnCleanLines &&
                      !readings.Any(r => Enumerable.Range(0, MaxShift + 1).Any(s =>
                          _lines.TryGetValue(r.Row + s, out var l) && (l.Matches(r) || l.Previous?.Matches(r) == true)));
        var lines = _lines.ToDictionary(kv => kv.Key - shift, kv => kv.Value);
        foreach (var r in readings)
        {
            if (!lines.TryGetValue(r.Row, out var line))
            {
                lines[r.Row] = new Line(r, _read, now);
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
            lines[r.Row] = new Line(r, _read, now) { Previous = movedOn && r.Clean ? null : line.Previous ?? line };
        }

        foreach (var (row, line) in lines.ToList())
        {
            if (_read - line.LastRead >= GoneAfterMissedReads && now - line.LastSeen >= GoneAfter)
            {
                Commit(row, line, events);
                lines.Remove(row);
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
        return events.OrderBy(e => e.Row).Select(e => e.Event).ToList();
    }

    private readonly List<long> _expWithoutBonus = new();

    /// <summary>
    /// From the last <see cref="Feed"/>: amounts of EXP lines (counted now or before) found to have another message
    /// right under them, so no party bonus line.
    /// </summary>
    public IReadOnlyList<long> ExpWithoutBonus => _expWithoutBonus;

    public void Reset() => _lines = new();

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
                else if (line.Matches(r))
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
            if (previous.Counted is { } counted && Reading.SameEvent(counted, ev))
            {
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

    private sealed record Reading(int Row, string Text, PickupEvent? Event, bool Yellow = false, bool Unsure = false)
    {
        /// <summary>Parsed, with every character recognised.</summary>
        public bool Clean => Event is not null && !Text.Contains('?') && !Unsure;

        public bool SameLine(Reading other)
        {
            if (Event is { } a && other.Event is { } b) return SameEvent(a, b);
            return FuzzyText.SimilarLine(Text, other.Text);
        }

        public static bool SameEvent(PickupEvent a, PickupEvent b) =>
            a.Kind == b.Kind && a.Amount == b.Amount &&
            (a.Kind != PickupKind.Item || FuzzyText.SameName(a.ItemName!, b.ItemName!, allowCutStart: true) ||
             FuzzyText.SimilarLine(a.ItemName!, b.ItemName!));
    }

    private sealed class Line
    {
        private const int MaxReadings = 16;
        private readonly List<Reading> _readings = [];

        public Line(Reading first, int read, DateTimeOffset now) => Add(first, read, now);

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
            LastRead = read;
            LastSeen = now;
        }

        public bool Matches(Reading r) => _readings.Any(x => x.SameLine(r));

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
            var best = agreeing.GroupBy(e => e.ItemName!, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => FuzzyText.Quality(g.Key)).ThenByDescending(g => g.Count())
                .First().First();
            var tab = agreeing.Select(e => e.Tab).Where(t => t is not null).OrderBy(FuzzyText.Unknown).FirstOrDefault();
            return best with { Tab = tab };
        }
    }
}
