namespace MapleTracker.Vision.Imaging;

/// <summary>
/// A cheap fingerprint of the text in an image: for each 4×4 cell, how many "text edge" pixels it holds.
/// A text edge is a light, unsaturated pixel next to a clearly darker one: the outlined or shadowed letters and
/// digits of the game's UI. Smooth bright areas (sky, snow) and coloured things (minimap dots, HP/MP bars)
/// don't count, so scenery moving behind the pickup log changes it much less than a new message does.
/// </summary>
public sealed class TextSignature
{
    public const int Cell = 4;

    private readonly int[] _cells;

    private TextSignature(int width, int height, int[] cells)
    {
        Width = width;
        Height = height;
        _cells = cells;
        Total = cells.Sum();
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>All text-edge pixels in the image.</summary>
    public int Total { get; }

    /// <param name="yellowText">
    /// Also count yellow text (the party lines of the pickup log: "Bonus EXP for PARTY", a party member's kill), ink with
    /// red = green and little blue, as bright as white text once scaled like <see cref="Glyphs.InkMask.ShadowedText"/> does.
    /// Without it a party's yellow lines never woke the pickup log's reader (2026-12-06: only white lines did).
    /// </param>
    public static TextSignature Of(Frame f, int minLuminance = 150, int maxSaturation = 90, int edgeContrast = 70,
        bool yellowText = false)
    {
        int w = f.Width, h = f.Height;
        var lum = new int[w * h];
        var candidate = new bool[w * h];
        var px = f.Bgra;
        for (int i = 0, p = 0; i < lum.Length; i++, p += 4)
        {
            int b = px[p], g = px[p + 1], r = px[p + 2];
            var l = (r * 77 + g * 150 + b * 29) >> 8;
            lum[i] = l;
            candidate[i] = l >= minLuminance && Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= maxSaturation;
            if (!candidate[i] && yellowText)
            {
                var low = Math.Min(r, g);
                var bright = low * 147 / 100; // yellow ink is drawn at about 0.68 of white's brightness
                if (bright >= minLuminance && Math.Abs(r - g) <= Math.Max(10, Math.Max(r, g) / 8) && b * 20 <= low * 9)
                {
                    lum[i] = Math.Min(255, bright);
                    candidate[i] = true;
                }
            }
        }

        var cols = (w + Cell - 1) / Cell;
        var cells = new int[cols * ((h + Cell - 1) / Cell)];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var i = y * w + x;
            if (!candidate[i]) continue;
            var dark = lum[i] - edgeContrast;
            if ((x >= 1 && lum[i - 1] <= dark) || (x >= 2 && lum[i - 2] <= dark) ||
                (x + 1 < w && lum[i + 1] <= dark) || (x + 2 < w && lum[i + 2] <= dark) ||
                (y >= 1 && lum[i - w] <= dark) || (y >= 2 && lum[i - 2 * w] <= dark) ||
                (y + 1 < h && lum[i + w] <= dark) || (y + 2 < h && lum[i + 2 * w] <= dark))
                cells[y / Cell * cols + x / Cell]++;
        }
        return new TextSignature(w, h, cells);
    }

    /// <summary>Text-edge pixels that appeared and disappeared, cell by cell. Null if the sizes differ.</summary>
    public (int Gained, int Lost)? Compare(TextSignature previous)
    {
        if (previous.Width != Width || previous.Height != Height) return null;
        int gained = 0, lost = 0;
        for (var i = 0; i < _cells.Length; i++)
        {
            var d = _cells[i] - previous._cells[i];
            if (d > 0) gained += d;
            else lost -= d;
        }
        return (gained, lost);
    }
}

/// <summary>Reads of one screen area since the last diagnostics entry.</summary>
public sealed record RegionStats(string Region, int Checks, int Reads, double AverageReadMs, int MinIntervalMs);

/// <summary>
/// Decides when one screen area is worth reading. The area is copied often (cheap) and compared with the
/// previous copy; the expensive read (OCR or glyph reading) only runs when the text in it changed, or when
/// <c>maxInterval</c> has passed without a read, so nothing is ever read less often than before.
/// </summary>
public sealed class ChangeGate
{
    private readonly object _lock = new();
    private readonly TimeSpan _baseMinInterval, _maxInterval, _backoffInterval;
    private readonly int _threshold;
    private readonly bool _gainsOnly, _readAgainAfterChange, _yellowText;
    private TextSignature? _last;
    private DateTimeOffset _lastRead = DateTimeOffset.MinValue;
    private bool _pending, _confirm;
    private int _uselessInARow;
    private int _checks, _reads;
    private TimeSpan _readTime;

    /// <param name="name">For the diagnostics log.</param>
    /// <param name="minInterval">Never read more often than this.</param>
    /// <param name="maxInterval">Always read at least this often.</param>
    /// <param name="threshold">Text-edge pixels that must change before it counts as a change.</param>
    /// <param name="gainsOnly">Only new text counts (the pickup log: fading messages only lose pixels).</param>
    /// <param name="readAgainAfterChange">Read once more after a change, so a value can be confirmed once it is stable.</param>
    /// <param name="backoffInterval">When set: after 8 reads in a row that found nothing new, read no more often than this.</param>
    /// <param name="yellowText">Yellow text counts as text too (the pickup log in a party).</param>
    public ChangeGate(string name, TimeSpan minInterval, TimeSpan maxInterval, int threshold, bool gainsOnly = false,
        bool readAgainAfterChange = false, TimeSpan? backoffInterval = null, bool yellowText = false)
    {
        _yellowText = yellowText;
        Name = name;
        _baseMinInterval = MinInterval = minInterval;
        _maxInterval = maxInterval;
        _threshold = threshold;
        _gainsOnly = gainsOnly;
        _readAgainAfterChange = readAgainAfterChange;
        _backoffInterval = backoffInterval ?? minInterval;
    }

    public string Name { get; }
    public TimeSpan MinInterval { get; private set; }

    /// <summary>Compare this copy of the area with the previous one; true when it should be read now.</summary>
    public bool ShouldRead(Frame area, DateTimeOffset now)
    {
        var signature = TextSignature.Of(area, yellowText: _yellowText);
        lock (_lock)
        {
            _checks++;
            var diff = _last is null ? null : signature.Compare(_last);
            var changed = diff is not { } d || (_gainsOnly ? d.Gained : d.Gained + d.Lost) >= _threshold;
            _last = signature;
            if (changed) _pending = true;

            var sinceRead = now - _lastRead;
            var read = sinceRead >= _maxInterval || ((_pending || _confirm) && sinceRead >= MinInterval);
            if (!read) return false;

            _confirm = _pending && _readAgainAfterChange;
            _pending = false;
            _lastRead = now;
            _reads++;
            return true;
        }
    }

    /// <summary>How long the read took (diagnostics), and whether it found anything new (for the back-off).</summary>
    public void ReadDone(TimeSpan took, bool foundSomething = true)
    {
        lock (_lock)
        {
            _readTime += took;
            _uselessInARow = foundSomething ? 0 : _uselessInARow + 1;
            MinInterval = _uselessInARow >= 8 ? _backoffInterval : _baseMinInterval;
        }
    }

    /// <summary>Forget the previous copy (the area moved or the window was resized).</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _last = null;
            _pending = true;
        }
    }

    /// <summary>Counts since the previous call, for the diagnostics log.</summary>
    public RegionStats TakeStats()
    {
        lock (_lock)
        {
            var stats = new RegionStats(Name, _checks, _reads,
                _reads > 0 ? Math.Round(_readTime.TotalMilliseconds / _reads, 1) : 0, (int)MinInterval.TotalMilliseconds);
            _checks = _reads = 0;
            _readTime = TimeSpan.Zero;
            return stats;
        }
    }
}
