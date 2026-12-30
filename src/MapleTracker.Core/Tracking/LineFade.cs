namespace MapleTracker.Core.Tracking;

/// <summary>
/// How the pickup log's lines fade on this screen, measured from the lines followed (<see cref="PickupLogTracker"/>).
/// <para>
/// A line's <see cref="PickupLogLine.Strength"/> falls steadily from when it comes in until it is gone, some 5 seconds
/// later, but how strong it starts and how fast it falls depend on how the game draws: at 1366×768 a new line starts at
/// about 145 and loses about 19 a second (2026-12-23); in the stretched 1920×1080 mode of 2026-12-29 it started at about
/// 253 and lost 43 a second. Judged by the first, a line of the second looked older than any line could be after a
/// second and a half: it was taken for another message, and whole stacks of lines were counted twice.
/// </para>
/// <para>
/// So both are measured: the rate as the median of the last lines' falls, and how strong a new line is as the median of
/// the strongest early readings of the last lines that came in at the bottom of the log. They don't follow from each
/// other: a recording of 2026-12-15 faded about 40 a second from only about 155. The margins that tell a new message
/// from an old one are lengths of time, so in strength they scale with the rate.
/// </para>
/// </summary>
public sealed class LineFade
{
    /// <summary>A line's fall is measured over at least this long, so a reading's scatter weighs little.</summary>
    public static readonly TimeSpan MinSpan = TimeSpan.FromSeconds(0.5);

    /// <summary>Nor over longer than this: a reading this far apart may be of another line that came into its place.</summary>
    private static readonly TimeSpan MaxSpan = TimeSpan.FromSeconds(3);

    /// <summary>How strong a new line is at <see cref="PickupLogTracker.DefaultFadePerSecond"/>.</summary>
    public const int DefaultNewStrength = 145;

    /// <summary>About where a line gets too faint to read, on every screen measured.</summary>
    public const int GoneStrength = 50;

    /// <summary>A new line's strength is taken from its readings over this long after it came in (it fades in at first).</summary>
    public static readonly TimeSpan EarlyFor = TimeSpan.FromSeconds(0.6);

    /// <summary>Readings this strong may be cut off at white over black: their fall says too little.</summary>
    private const int Saturated = 245;

    /// <summary>The falls the rate is the median of, and how many it needs before it stands for this screen.</summary>
    private const int Kept = 48, Needed = 8;

    private const double MinRate = 8, MaxRate = 90;

    /// <summary>The new lines' strengths <see cref="NewStrength"/> is the median of, and how many it needs.</summary>
    private const int KeptNew = 24, NeededNew = 5;

    private readonly Queue<double> _falls = new();
    private readonly Queue<int> _news = new();

    /// <summary>How much strength a line loses a second.</summary>
    public double PerSecond { get; private set; } = PickupLogTracker.DefaultFadePerSecond;

    /// <summary>How many falls were measured (at most <see cref="Kept"/> are kept).</summary>
    public int Measurements { get; private set; }

    /// <summary>The rate against <see cref="PickupLogTracker.DefaultFadePerSecond"/>: the margins scale with it.</summary>
    private double Scale => PerSecond / PickupLogTracker.DefaultFadePerSecond;

    /// <summary>See <see cref="PickupLogTracker.DefaultNewerBy"/>.</summary>
    public int NewerBy => (int)Math.Round(PickupLogTracker.DefaultNewerBy * Scale);

    /// <summary>See <see cref="PickupLogTracker.DefaultOlderBy"/>.</summary>
    public int OlderBy => (int)Math.Round(PickupLogTracker.DefaultOlderBy * Scale);

    /// <summary>How strong a new line is.</summary>
    public int NewStrength { get; private set; } = DefaultNewStrength;

    /// <summary>A reading at most this strong is a line at least about a second old: not a message that just came in.</summary>
    public int OldStrength => (int)(NewStrength - PerSecond) - 1;

    /// <summary>
    /// A line read at <paramref name="from"/> read at <paramref name="to"/> <paramref name="span"/> later. Readings that may be
    /// cut off at white, or too faint to measure well, are left out.
    /// </summary>
    public void Measured(int from, int to, TimeSpan span)
    {
        if (span < MinSpan || span > MaxSpan || from > Saturated || to < GoneStrength / 2) return;
        _falls.Enqueue((from - to) / span.TotalSeconds);
        if (_falls.Count > Kept) _falls.Dequeue();
        Measurements++;
        if (_falls.Count < Needed) return;
        var sorted = _falls.Order().ToList();
        PerSecond = Math.Clamp(sorted[sorted.Count / 2], MinRate, MaxRate);
    }

    /// <summary>A line that came in at the bottom of the log was read at most this strong over its first <see cref="EarlyFor"/>.</summary>
    public void NewLine(int strongest)
    {
        if (strongest < GoneStrength) return;
        _news.Enqueue(strongest);
        if (_news.Count > KeptNew) _news.Dequeue();
        if (_news.Count < NeededNew) return;
        var sorted = _news.Order().ToList();
        NewStrength = sorted[sorted.Count / 2];
    }

    public override string ToString() => $"{PerSecond:0.#}/s from {NewStrength} ({Measurements} measured)";
}
