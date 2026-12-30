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
/// <param name="Name">
/// The fingerprint of the name under the job in the <b>same frame</b> (<see cref="StatusName.Fingerprint"/>): whose job it is. Null when
/// read without one (<see cref="JobReader.ReadAsync(TextFinder, Frame, StatusBarLayout)"/>); <see cref="JobWatch"/> never reports a
/// reading without it.
/// </param>
public sealed record JobReading(string? Key, string Text, string? Why, string? Name = null)
{
    public override string ToString() => Key ?? $"no job ({Why})"; // never the name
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
/// Keeps the job of each character known, reading it as rarely as it changes: only at a job advancement (levels 10, 30, 70, any time
/// after reaching them).
/// <list type="bullet">
/// <item>Every reading is bound to the name in the <b>same frame</b> (<see cref="JobReading.Name"/>): players switch characters while the
/// app runs, and the new one may have another job. A frame whose name can't be found gives no reading.</item>
/// <item>A job is confident once OCR reads it the same twice for the same name and the same picture of the line. That is done at the
/// start and when another name is in the status bar (or a known name with another job line), a few seconds apart.</item>
/// <item>After that there is no regular OCR: every <see cref="CheckEvery"/> the line's picture is compared with the confident one for
/// that name (pixels only); OCR again only when it differs (an advancement), and as a safety at most every <see cref="SafetyEvery"/>.</item>
/// </list>
/// </summary>
public sealed class JobWatch(TextFinder ocr)
{
    /// <summary>While a name's job isn't confident yet: the time between OCR reads.</summary>
    public static readonly TimeSpan TryEvery = TimeSpan.FromSeconds(3);

    /// <summary>A line that keeps reading as no job ("Gardener", covered): after <see cref="QuickTries"/> tries, this long between reads.</summary>
    public static readonly TimeSpan SlowTryEvery = TimeSpan.FromMinutes(5);

    private const int QuickTries = 4;

    /// <summary>Once confident: how often the line's picture is compared (no OCR).</summary>
    public static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(30);

    /// <summary>Once confident and unchanged: an OCR read at most this often, in case the picture comparison missed something.</summary>
    public static readonly TimeSpan SafetyEvery = TimeSpan.FromMinutes(30);

    private const int MaxNames = 16;

    /// <summary>Per name (fingerprint): the confident job and its line's picture, and a first read waiting for a second.</summary>
    private sealed class Known(string name)
    {
        public string Name { get; } = name;
        public string? Key;
        public string? Picture;
        public (string Key, string Picture)? Pending;
        public DateTimeOffset LastOcr = DateTimeOffset.MinValue, NextTry = DateTimeOffset.MinValue;
        public int Failures;
        public bool Confident => Key is not null && Pending is null;
    }

    private readonly List<Known> _names = [];
    private Known? _current; // the name of the last frame looked at
    private string? _hint; // the name the character watch last gave
    private DateTimeOffset _lastLook = DateTimeOffset.MinValue;

    /// <summary>The job's line was read by OCR (also when it gave no job). Always with <see cref="JobReading.Name"/>. Raised on the engine's thread.</summary>
    public event Action<JobReading>? Read;

    /// <summary>OCR reads so far (diagnostics, tests).</summary>
    public int OcrReads { get; private set; }

    /// <summary>Looks at a frame (pixels only, no OCR) so far.</summary>
    public int Looks { get; private set; }

    /// <summary>What it is doing, for the diagnostics log (never the name).</summary>
    public string State { get; private set; } = "no job read";

    /// <summary>The confident job of the character with this name fingerprint in this run; null when not (yet) confident.</summary>
    public string? JobOf(string name) => _names.FirstOrDefault(k => StatusName.Same(k.Name, name)) is { Confident: true } k ? k.Key : null;

    /// <param name="status">A copy of the status bar, as <paramref name="layout"/> describes it.</param>
    /// <param name="nameNow">
    /// The name the character watch sees now (<see cref="CharacterWatch.Fingerprint"/>), only as a hint that the character changed, so the
    /// next frame is looked at at once. Whose job is read always comes from the frame itself.
    /// </param>
    public async Task LookAsync(Frame status, StatusBarLayout layout, string? nameNow, DateTimeOffset now)
    {
        var switched = nameNow is not null && (_hint is null || !StatusName.Same(_hint, nameNow));
        if (switched) _hint = nameNow;
        var wait = _current is { Confident: true } ? CheckEvery : TryEvery;
        if (!switched && now - _lastLook < wait) return;
        _lastLook = now;
        Looks++;

        var why = "";
        if (CharacterNameReader.Read(status, layout, w => why = w) is not { } name)
        {
            State = $"no name in this frame ({why}): no job read";
            return;
        }
        var known = Find(name.Fingerprint);
        _current = known;
        if (JobReader.Find(status, layout, w => why = w) is not { } line)
        {
            State = $"no job line ({why})";
            return;
        }
        var picture = line.Fingerprint;
        bool read;
        if (known.Pending is not null) read = now >= known.NextTry; // confirming a read: the second one soon
        else if (known.Key is not null && known.Picture is not null && JobLine.Same(known.Picture, picture))
        {
            read = now - known.LastOcr >= SafetyEvery;
            if (!read) State = $"{known.Key}, the line unchanged";
        }
        else if (known.Key is not null) read = true; // the line changed: an advancement (or another character's line)
        else read = now >= known.NextTry;
        if (!read)
        {
            if (known.Key is null) State = "a job line not read yet, waiting";
            return;
        }

        known.LastOcr = now;
        OcrReads++;
        var reading = await JobReader.ReadAsync(ocr, status, line) with { Name = known.Name };
        if (reading.Key is { } key)
        {
            known.Failures = 0;
            if (known.Pending is { } p && p.Key == key && JobLine.Same(p.Picture, picture))
                (known.Key, known.Picture, known.Pending) = (key, picture, null); // twice the same: confident
            else if (known.Pending is null && known.Key == key && known.Picture is not null && JobLine.Same(known.Picture, picture))
                known.LastOcr = now; // the safety read agrees
            else
                known.Pending = (key, picture);
            known.NextTry = now + TryEvery;
            State = known.Confident ? $"{key}, confident" : $"{key}, read once";
        }
        else
        {
            known.Failures++;
            known.Pending = null;
            known.NextTry = now + (known.Failures < QuickTries ? TryEvery : SlowTryEvery);
            State = reading.ToString();
        }
        Read?.Invoke(reading);
    }

    private Known Find(string name)
    {
        if (_names.FirstOrDefault(k => StatusName.Same(k.Name, name)) is { } known) return known;
        known = new Known(name);
        _names.Add(known);
        if (_names.Count > MaxNames) _names.RemoveAt(0);
        return known;
    }
}
