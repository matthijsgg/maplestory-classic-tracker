using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Tracking;

/// <summary>A line of the pickup log as read now.</summary>
/// <param name="Row">Its row on the log's line grid, counted downwards in the window (the newest line is lowest).</param>
public sealed record PickupLogLine(int Row, string Text);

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

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private Dictionary<int, Line> _lines = new();
    private int _read;

    /// <summary>The log as read now (any order). Returns the messages counted now.</summary>
    public IReadOnlyList<PickupEvent> Feed(IReadOnlyList<PickupLogLine> current)
    {
        _read++;
        var now = _time.GetUtcNow();
        var events = new List<PickupEvent>();
        var readings = current.GroupBy(c => c.Row).Select(g => g.First())
            .Select(c => new Reading(c.Row, c.Text, parser.Parse(c.Text))).ToList();

        var shift = Shift(readings);
        var lines = _lines.ToDictionary(kv => kv.Key - shift, kv => kv.Value);
        foreach (var r in readings)
        {
            if (lines.TryGetValue(r.Row, out var line) && line.Matches(r))
            {
                line.Add(r, _read, now);
                continue;
            }
            if (line is not null) Commit(line, events); // another message took its place
            lines[r.Row] = new Line(r, _read, now);
        }

        foreach (var (row, line) in lines.ToList())
        {
            if (_read - line.LastRead >= GoneAfterMissedReads && now - line.LastSeen >= GoneAfter)
            {
                Commit(line, events);
                lines.Remove(row);
            }
            else if (line.Ready) Commit(line, events);
        }
        _lines = lines;
        return events;
    }

    public void Reset() => _lines = new();

    /// <summary>
    /// How many rows the log moved up since the last read: the move under which most lines read now are
    /// where the same lines were before. New lines can only have appeared below the ones that moved.
    /// Of equally good moves, the smallest.
    /// </summary>
    private int Shift(List<Reading> readings)
    {
        if (_lines.Count == 0 || readings.Count == 0) return 0;
        var best = 0;
        var bestScore = int.MinValue;
        for (var s = 0; s <= MaxShift; s++)
        {
            var score = 0;
            var lowestMatch = int.MinValue;
            var unmatched = new List<int>();
            foreach (var r in readings)
            {
                if (!_lines.TryGetValue(r.Row + s, out var line)) unmatched.Add(r.Row);
                else if (line.Matches(r))
                {
                    score += 2;
                    lowestMatch = Math.Max(lowestMatch, r.Row);
                }
                else score--;
            }
            score -= unmatched.Count(row => row < lowestMatch);
            if (score > bestScore)
            {
                best = s;
                bestScore = score;
            }
        }
        return best;
    }

    private static void Commit(Line line, List<PickupEvent> events)
    {
        if (line.Committed || line.Best() is not { } ev) return;
        line.Committed = true;
        events.Add(ev);
    }

    private sealed record Reading(int Row, string Text, PickupEvent? Event)
    {
        /// <summary>Parsed, with every character recognised.</summary>
        public bool Clean => Event is not null && !Text.Contains('?');

        public bool SameLine(Reading other)
        {
            if (Event is { } a && other.Event is { } b)
                return a.Kind == b.Kind && a.Amount == b.Amount &&
                       (a.Kind != PickupKind.Item || FuzzyText.SameName(a.ItemName!, b.ItemName!, allowCutStart: true) ||
                        FuzzyText.SimilarLine(a.ItemName!, b.ItemName!));
            return FuzzyText.SimilarLine(Text, other.Text);
        }
    }

    private sealed class Line
    {
        private const int MaxReadings = 16;
        private readonly List<Reading> _readings = [];

        public Line(Reading first, int read, DateTimeOffset now) => Add(first, read, now);

        public int LastRead { get; private set; }
        public DateTimeOffset LastSeen { get; private set; }
        public bool Committed { get; set; }

        public void Add(Reading r, int read, DateTimeOffset now)
        {
            if (_readings.Count < MaxReadings) _readings.Add(r);
            LastRead = read;
            LastSeen = now;
        }

        public bool Matches(Reading r) => _readings.Any(x => x.SameLine(r));

        /// <summary>Ready to count: a clean reading, or two readings that agree.</summary>
        public bool Ready => !Committed && (_readings.Any(r => r.Clean) || Agreeing().Count() >= 2);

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
