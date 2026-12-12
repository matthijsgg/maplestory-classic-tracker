using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Diagnostics;

/// <summary>
/// How well the glyph reader reads characters whose truth is known: right, unknown ('?') or wrong. Wrong is the
/// one that matters most: an unknown character drops a line or is filled in by the name matcher, a wrong digit
/// counts a wrong amount.
/// </summary>
/// <param name="Confusions">Wrong reads, by (true character, read character), most frequent first.</param>
public sealed record GlyphScore(int Right, int Unknown, int Wrong, IReadOnlyList<(char Truth, char Read, int Count)> Confusions)
{
    public int Total => Right + Unknown + Wrong;

    public override string ToString() =>
        $"{Right} of {Total} right ({(Total == 0 ? 1 : (double)Right / Total):P1}), {Unknown} unknown, {Wrong} wrong" +
        (Confusions.Count == 0 ? "" : "; " + string.Join(", ", Confusions.Take(8).Select(c => $"{c.Truth}→{c.Read} ×{c.Count}")));

    public static readonly GlyphScore None = new(0, 0, 0, []);

    public static GlyphScore operator +(GlyphScore a, GlyphScore b) =>
        new(a.Right + b.Right, a.Unknown + b.Unknown, a.Wrong + b.Wrong,
            a.Confusions.Concat(b.Confusions).GroupBy(c => (c.Truth, c.Read))
                .Select(g => (g.Key.Truth, g.Key.Read, g.Sum(c => c.Count))).OrderByDescending(c => c.Item3).ToList());

    /// <summary>A capital I and a small l are the same bar in this font; <see cref="GlyphLine.BarsToLetters"/> tells them apart.</summary>
    public static bool SameChar(char truth, char read) => truth == read || truth is 'I' or 'l' && read is 'I' or 'l';

    /// <summary>Adds up (truth, read) pairs. '?' in the truth means not known and is skipped.</summary>
    public static GlyphScore Count(IEnumerable<(char Truth, char Read)> pairs)
    {
        int right = 0, unknown = 0;
        var wrong = new Dictionary<(char, char), int>();
        foreach (var (truth, read) in pairs)
        {
            if (truth == '?') continue;
            if (SameChar(truth, read)) right++;
            else if (read == '?') unknown++;
            else wrong[(truth, read)] = wrong.GetValueOrDefault((truth, read)) + 1;
        }
        return new GlyphScore(right, unknown, wrong.Values.Sum(),
            wrong.OrderByDescending(w => w.Value).Select(w => (w.Key.Item1, w.Key.Item2, w.Value)).ToList());
    }

    /// <summary>
    /// Reads each template taken from a live frame with a classifier built from the templates of every other frame
    /// (and the drawn ones), so a glyph is never matched with itself or a copy from the same screenshot. Uses only data
    /// in the repository: the live glyphs in the font file.
    /// </summary>
    /// <param name="classifier">Makes the classifier to test from a set of templates.</param>
    public static GlyphScore CrossCheck(IReadOnlyList<GlyphTemplate> templates,
        Func<IReadOnlyList<GlyphTemplate>, GlyphClassifier> classifier)
    {
        var pairs = new List<(char, char)>();
        foreach (var frame in templates.Where(t => !IsDrawn(t)).GroupBy(FrameOf))
        {
            var others = classifier(templates.Where(t => IsDrawn(t) || FrameOf(t) != frame.Key).ToList());
            pairs.AddRange(frame.Select(t => (t.Char, others.Classify(new GlyphFeatures(t.Grid, t.Aspect, t.RelHeight, t.RelTop)).Char)));
        }
        return Count(pairs);
    }

    /// <summary>Drawn by PickupSynth, not taken from a screenshot.</summary>
    public static bool IsDrawn(GlyphTemplate t) => t.Source.StartsWith("synth", StringComparison.Ordinal);

    /// <summary>The screenshot a template came from ("frame-….png:412" → "frame-….png").</summary>
    public static string FrameOf(GlyphTemplate t) => t.Source.Split(':')[0];

    /// <summary>
    /// Reads the pickup log of a frame whose lines are known (top to bottom; '?' for letters scenery hides) and
    /// scores every character. Each expected line is paired with the read line that fits it best, and the two are
    /// aligned character by character, so a merged or split glyph costs only the characters around it.
    /// </summary>
    /// <param name="frame">The game's picture at its drawn size (1366×768).</param>
    public static GlyphScore ReadLines(Frame frame, PixelRect area, IReadOnlyList<string> expected, GlyphClassifier classifier)
    {
        var read = ShadowTextLines.Find(frame, area, ShadowTextLines.DefaultGridPhase(frame.Height))
            .Select(l => l.Read(classifier)).ToList();
        var pairs = new List<(char, char)>();
        var used = new HashSet<int>();
        foreach (var line in expected)
        {
            var best = -1;
            var bestCost = int.MaxValue;
            for (var i = 0; i < read.Count; i++)
            {
                if (used.Contains(i)) continue;
                var cost = Align(line, read[i]).Count(p => !SameChar(p.Truth, p.Read) && p.Truth != '?');
                if (cost < bestCost) (best, bestCost) = (i, cost);
            }
            // Not found at all (or found as something else entirely): every character is unknown.
            if (best < 0 || bestCost > line.Length / 2)
            {
                pairs.AddRange(line.Where(c => c != ' ').Select(c => (c, '?')));
                continue;
            }
            used.Add(best);
            pairs.AddRange(Align(line, read[best]).Where(p => p.Truth != ' '));
        }
        return Count(pairs);
    }

    /// <summary>
    /// Pairs each expected character with what was read in its place (edit-distance alignment; a character
    /// missing from the read is '?', an extra one read is ignored). Spaces are skipped on both sides. A '?' in the
    /// truth matches anything or nothing: the manifest writes an m that scenery broke in two as "??".
    /// </summary>
    public static List<(char Truth, char Read)> Align(string truth, string read)
    {
        var t = truth.Replace(" ", "");
        var r = read.Replace(" ", "");
        var d = new int[t.Length + 1, r.Length + 1];
        int Missing(int i) => t[i - 1] == '?' ? 0 : 1;
        int Swap(int i, int j) => SameChar(t[i - 1], r[j - 1]) || t[i - 1] == '?' ? 0 : 1;
        for (var i = 1; i <= t.Length; i++) d[i, 0] = d[i - 1, 0] + Missing(i);
        for (var j = 0; j <= r.Length; j++) d[0, j] = j;
        for (var i = 1; i <= t.Length; i++)
        for (var j = 1; j <= r.Length; j++)
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + Missing(i), d[i, j - 1] + 1), d[i - 1, j - 1] + Swap(i, j));

        var pairs = new List<(char, char)>();
        for (int i = t.Length, j = r.Length; i > 0;)
        {
            if (j > 0 && d[i, j] == d[i - 1, j - 1] + Swap(i, j))
            {
                pairs.Add((t[i - 1], r[j - 1]));
                i--;
                j--;
            }
            else if (j > 0 && d[i, j] == d[i, j - 1] + 1) j--;
            else
            {
                pairs.Add((t[i - 1], '?'));
                i--;
            }
        }
        pairs.Reverse();
        return pairs;
    }

    /// <summary>
    /// The picture the tracker gets in the game's 1920×1080 mode: <paramref name="frame"/> (drawn at 1366×768)
    /// stretched by the game and shrunk back by the tracker, as <see cref="StretchModel"/> models it.
    /// </summary>
    public static Frame Stretched(Frame frame, int windowWidth = 1920, int windowHeight = 1080)
    {
        var model = new StretchModel((double)windowWidth / frame.Width, (double)windowHeight / frame.Height);
        var blurred = model.Blur(frame.Bounds, (x, y) =>
        {
            var p = frame.Pixel(Math.Clamp(x, 0, frame.Width - 1), Math.Clamp(y, 0, frame.Height - 1));
            return (p.B, p.G, p.R);
        });
        var bgra = new byte[frame.Width * frame.Height * 4];
        for (var i = 0; i < frame.Width * frame.Height; i++)
        {
            for (var c = 0; c < 3; c++) bgra[i * 4 + c] = (byte)Math.Clamp(Math.Round(blurred[i * 3 + c]), 0, 255);
            bgra[i * 4 + 3] = 255;
        }
        return new Frame(frame.Width, frame.Height, bgra);
    }
}
