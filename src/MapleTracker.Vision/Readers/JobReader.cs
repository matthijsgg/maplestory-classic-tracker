using MapleTracker.Core.Characters;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// The job's line in the status bar ("Fighter", above the character's name, right of the level boxes), as a picture. The same job gives
/// the same pixels every time, so a line read once is known again by its <see cref="Fingerprint"/> without reading it.
/// </summary>
/// <param name="Area">Where it is, in the copy it was found in: the ink and a pixel round it.</param>
public sealed record JobLine(PixelRect Area, float[] Luminance)
{
    private StatusName Picture => new(Area, Luminance);

    /// <summary>The picture as text (<see cref="StatusName.Fingerprint"/>'s format), to compare with <see cref="Same"/>.</summary>
    public string Fingerprint => Picture.Fingerprint;

    /// <summary>Whether two fingerprints are the same line: the same size and the same picture (<see cref="StatusName.Same"/>).</summary>
    public static bool Same(string a, string b) => StatusName.Same(a, b);

    public override string ToString() => $"job line {Area.Width}x{Area.Height}";
}

/// <summary>What the job's line was read as.</summary>
/// <param name="Key">The job (<see cref="JobNames"/>); null when none was read.</param>
/// <param name="Text">What the OCR read on the line ("" when it wasn't read). Only the job's line: never the name's.</param>
/// <param name="Why">Why there is no job; null with one.</param>
public sealed record JobReading(string? Key, string Text, string? Why)
{
    public override string ToString() => Key ?? $"no job ({Why})";
}

/// <summary>
/// Reads the job (class) from the status bar: the top one of the two lines right of the level boxes (<see cref="StatusLines"/>), by
/// Windows OCR, matched to the names in <see cref="JobNames"/>. Text that isn't one of them gives no job, never the nearest. The line
/// under it is the character's name, which is never read here.
/// </summary>
public static class JobReader
{
    /// <summary>Empty columns that end the job: wider than a space ("White Knight", "Wizard (Fire,Poison)").</summary>
    private const int MaxGap = 10;

    /// <summary>The job's line in <paramref name="frame"/> (the status bar as <paramref name="layout"/> says); null and why when it isn't there.</summary>
    public static JobLine? Find(Frame frame, StatusBarLayout layout, Action<string>? why = null)
    {
        if (StatusLines.Find(frame, layout, why) is not { } lines) return null;
        var (top, bottom) = lines.Job;
        if (StatusLines.Ink(frame, lines.Text, top, bottom, MaxGap) is not { } ink || ink.Last - ink.First < 8)
        {
            why?.Invoke("no ink on the job's line");
            return null;
        }
        var rect = PixelRect.FromEdges(ink.First - 1, top - 1, ink.Last + 2, bottom + 1).ClampTo(frame.Width, frame.Height);
        return new JobLine(rect, StatusLines.Luminance(frame, rect));
    }

    /// <summary>The enlargements tried, in turn, until one reads as a job: a short word the OCR misses at one size it may read at another.</summary>
    private static readonly int[] Scales = [3, 4];

    /// <summary>Reads <paramref name="line"/> (found in <paramref name="frame"/>) by OCR, enlarged as the other OCR readers do.</summary>
    public static async Task<JobReading> ReadAsync(TextFinder ocr, Frame frame, JobLine line)
    {
        var area = line.Area;
        var around = PixelRect.FromEdges(area.X - 2, area.Y - 2, area.Right + 2, area.Bottom + 2).ClampTo(frame.Width, frame.Height);
        var text = "";
        foreach (var scale in Scales)
        {
            var lines = await ocr.ReadAsync(frame, around, scale: scale, pad: 2 * scale, preprocess: DarkOnLight);
            var read = string.Join(" ", lines.Select(l => l.Text)).Trim();
            if (read.Length > 0) text = read;
            if (JobNames.Match(read) is { } job) return new JobReading(job.Key, read, null);
        }
        return new JobReading(null, text, text.Length == 0 ? "nothing read" : "not a job's name");
    }

    /// <summary>
    /// Dark text on light for OCR, keeping its grey edges: the brightness turned over and stretched from the line's background (its
    /// median) to its brightest ink. A hard black-and-white cut loses the thin strokes of the blurred 1920×1080 picture.
    /// </summary>
    internal static Frame DarkOnLight(Frame src)
    {
        var n = src.Width * src.Height;
        var lum = new int[n];
        for (var i = 0; i < n; i++) lum[i] = (src.Bgra[i * 4 + 2] * 77 + src.Bgra[i * 4 + 1] * 150 + src.Bgra[i * 4] * 29) >> 8;
        var sorted = (int[])lum.Clone();
        Array.Sort(sorted);
        int low = sorted[n / 2], high = Math.Max(low + 1, sorted[^1]);
        var data = new byte[src.Bgra.Length];
        for (var i = 0; i < n; i++)
        {
            data[i * 4] = data[i * 4 + 1] = data[i * 4 + 2] = (byte)Math.Clamp(255 - (lum[i] - low) * 255 / (high - low), 0, 255);
            data[i * 4 + 3] = 255;
        }
        return new Frame(src.Width, src.Height, data);
    }

    /// <summary>Finds the line and reads it.</summary>
    public static async Task<JobReading> ReadAsync(TextFinder ocr, Frame frame, StatusBarLayout layout)
    {
        var why = "";
        return Find(frame, layout, w => why = w) is { } line ? await ReadAsync(ocr, frame, line) : new JobReading(null, "", why);
    }
}

/// <summary>
/// Keeps reading the job, rarely. The line's picture is looked at every few seconds (no OCR: the name reader finds the same lines then);
/// a picture already read twice as one job is that job. A new picture is read by OCR at the start, when another character is in the
/// status bar, after a level-up (a job advancement follows one) and otherwise at most every <see cref="OcrEvery"/>.
/// </summary>
public sealed class JobWatch(TextFinder ocr)
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan OcrEvery = TimeSpan.FromMinutes(2);

    /// <summary>OCR reads after a start, a new character or a level-up, before waiting for <see cref="OcrEvery"/> again.</summary>
    private const int ReadsWhenDue = 4;

    private const int MaxKnown = 16;

    private readonly List<(string Fingerprint, string Key)> _known = [];
    private (string Fingerprint, string Key)? _once; // read as this job once; a second read the same makes it known
    private DateTimeOffset _lastLook = DateTimeOffset.MinValue, _lastOcr = DateTimeOffset.MinValue;
    private string? _character;
    private int? _level;
    private int _due = ReadsWhenDue;

    /// <summary>
    /// The job was read for the character with this (name) fingerprint: by OCR, or known by its picture (then <see cref="JobReading.Text"/>
    /// is ""). Raised on the engine's thread, also when it reads no job.
    /// </summary>
    public event Action<string, JobReading>? Read;

    /// <summary>OCR reads so far (diagnostics, tests).</summary>
    public int OcrReads { get; private set; }

    /// <summary>What it is doing, for the diagnostics log.</summary>
    public string State { get; private set; } = "no job read";

    /// <param name="status">A copy of the status bar, as <paramref name="layout"/> describes it.</param>
    /// <param name="character">The fingerprint of the character's name now (<see cref="CharacterWatch.Fingerprint"/>); null: none yet.</param>
    /// <param name="level">The level as read now; a higher one than before is a level-up.</param>
    public async Task LookAsync(Frame status, StatusBarLayout layout, string? character, int? level, DateTimeOffset now)
    {
        if (character is null) return;
        if (_character is null || !StatusName.Same(_character, character)) (_character, _due) = (character, ReadsWhenDue);
        if (level is { } l)
        {
            if (_level is { } before && l > before) _due = ReadsWhenDue;
            _level = l;
        }
        if (now - _lastLook < LookEvery) return;
        _lastLook = now;

        var why = "";
        if (JobReader.Find(status, layout, w => why = w) is not { } line)
        {
            State = $"no job line ({why})";
            return;
        }
        var fingerprint = line.Fingerprint;
        if (_known.FirstOrDefault(k => JobLine.Same(k.Fingerprint, fingerprint)) is { Key: { } known })
        {
            _due = 0;
            State = $"{known}, known by its picture";
            Read?.Invoke(_character, new JobReading(known, "", null));
            return;
        }
        if (_due <= 0 && now - _lastOcr < OcrEvery)
        {
            State = "a job line not read yet, waiting";
            return;
        }
        var wasDue = _due > 0;
        if (wasDue) _due--;
        _lastOcr = now;
        OcrReads++;
        var reading = await JobReader.ReadAsync(ocr, status, line);
        State = reading.ToString();
        if (reading.Key is { } key)
        {
            if (_once is { } once && once.Key == key && JobLine.Same(once.Fingerprint, fingerprint))
            {
                _known.Add((fingerprint, key));
                if (_known.Count > MaxKnown) _known.RemoveAt(0);
                (_once, _due) = (null, 0);
            }
            else
            {
                _once = (fingerprint, key);
                if (!wasDue) _due = 1; // read it once more soon, to know it by its picture from then on
            }
        }
        Read?.Invoke(_character, reading);
    }
}
