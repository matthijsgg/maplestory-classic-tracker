using MapleTracker.Core.Party;
using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Readers;

/// <summary>Whether two names in the party panel are the same picture.</summary>
public enum PartyNameMatch
{
    /// <summary>Can't tell: never use it as either.</summary>
    Unsure,
    Same,
    Different,
}

/// <summary>What one row of the party panel says about who it is.</summary>
/// <param name="Row">The row as <see cref="PartyPanelReader"/> found it (coordinates of the same copy).</param>
/// <param name="Fingerprint">
/// The name's shape, opaque: store it and compare it with <see cref="PartyNameReader.Compare"/>. Null when the name couldn't be told
/// from what is behind it. It draws the name, so it is as private as the name: never in logs, exports or diagnostics.
/// </param>
/// <param name="Name">The name as text, only when it can be nothing else; null otherwise (with an I or l in it, always).</param>
/// <param name="Why">Why there is no fingerprint (for diagnostics: says nothing about the name).</param>
/// <param name="Area">Where the name was looked for, or found when there is a fingerprint.</param>
public sealed record PartyNameReading(PartyPanelRow Row, string? Fingerprint, string? Name, string? Why, PixelRect Area)
{
    /// <summary>The member is on your map and channel (red bar).</summary>
    public bool Lit => Row.Lit;

    /// <summary>Without the name or its picture, so that logging a reading gives nothing away.</summary>
    public override string ToString() => $"{(Lit ? "lit" : "grey")}, {(Fingerprint is null ? Why : "name seen")}";
}

/// <summary>
/// Recognises the members in the party panel by the picture of their name (docs/PARTY-STATS-PLAN.md, P3), without reading it.
/// <para>
/// The panel is see-through, so the map shows behind the names. A name is taken only when its letters come out whole and clean: one
/// colour, strokes one pixel thick, nothing of nearly that colour touching them, starting where names start. Then the letters are all
/// there is to remember, and they are the same whatever is behind them and whatever colour they have (it changes when a member is
/// away). Everything else gives no fingerprint: the map moves behind the panel, so a later look will do.
/// </para>
/// <para>
/// In a stretched window the copy is either solved back to the game's own pixels (<see cref="GameView.Solved"/>) and read like any
/// other, or averaged down; then the blur is undone first (<see cref="Unblur"/>).
/// </para>
/// </summary>
public sealed class PartyNameReader
{
    /// <summary>Where the names are, how they are drawn, and how strict to be. Change these when a screenshot shows otherwise.</summary>
    public sealed record Look
    {
        // From two other projects (2026-12) that agree with each other and with the bar column of our 2026-12-02 frames (x 95):
        // Maple.GD (party_hp_window.gd, a rebuild of the game's window) and Maple Classic Exp Overlay (party_shapes.json, measured on
        // recordings). The panel is 150 wide, or the widest name + 100; names start 22 from its left, the bar's 67 × 11 frame 75 from its right.

        /// <summary>Columns from a name's start to the bar's frame when no name is wider than 50 (150 − 75 − 22).</summary>
        public int NameToBar { get; init; } = 53;

        /// <summary>Columns between the widest name and the bar's frame, in a panel made wider for it.</summary>
        public int NameEndToBar { get; init; } = 3;

        /// <summary>The widest name looked for: 13 times W. (The other project saw up to 93.)</summary>
        public int MaxNameWidth { get; init; } = 143;

        /// <summary>The rows that belong to a name: from this many above the bar's frame ...</summary>
        public int RowsAbove { get; init; } = 2;

        /// <summary>... to this many below its top. (Text starts at the frame's top row: capitals 2 or 3 down, tails to 13.)</summary>
        public int RowsBelow { get; init; } = 14;

        // Guesses, not seen in any picture of ours:

        /// <summary>
        /// Empty columns between the member's bullet or star and the name's start. Inside a name at most 2 follow each other, except after
        /// a 1, so with 3 the middle of a name can't pass for its start.
        /// </summary>
        public int GapBefore { get; init; } = 3;

        /// <summary>A pixel is a letter's when every channel is this close to the letters' colour (a grey, from black to white).</summary>
        public int InkTolerance { get; init; } = 16;

        /// <summary>Up to this far it could be either: next to a letter, that gives no fingerprint.</summary>
        public int DoubtTolerance { get; init; } = 48;

        /// <summary>The same two in an averaged copy of a stretched window, where the blur is only undone roughly.</summary>
        public int AveragedInkTolerance { get; init; } = 40;
        public int AveragedDoubtTolerance { get; init; } = 72;

        public static readonly Look Default = new();
    }

    private const int FrameHeight = 11;
    private const int MinInk = 20, MinWidth = 12;    // a name has 4 letters or more
    private const int MaxLetterHeight = 11;          // j, from its dot to its tail
    private const int MaxGap = 5;                    // empty columns between letters (4 between two 1s)

    private readonly Look _look;
    private readonly Dictionary<(double X, double Y), Unblur[]> _unblur = new();

    public PartyNameReader(Look? look = null) => _look = look ?? Look.Default;

    /// <summary>The members of <paramref name="panel"/>, in its order.</summary>
    /// <param name="copy">The copy the panel was read in (<see cref="PartyPanelReader.SearchArea"/>), as <paramref name="view"/> captured it.</param>
    /// <param name="copyX">Where the copy's top left is in the game's picture, in drawn pixels.</param>
    /// <param name="view">How the window was captured; null for a picture that wasn't stretched. Only an averaged copy is blurred:
    /// every other way, a 2×2 one included, gives the same pixels and so the same letters.</param>
    public IReadOnlyList<PartyNameReading> Read(Frame copy, int copyX, int copyY, PartyPanelReading panel, GameView? view = null)
    {
        var kind = view is null ? Kind.Drawn : view.IsAveraged ? Kind.Averaged : view.Solved ? Kind.Solved : Kind.Drawn;
        var unblur = kind != Kind.Averaged ? null : UnblurFor((double)view!.Client.Width / view.Width, (double)view.Client.Height / view.Height);
        var rows = panel.Rows.Select(r => Prepare(copy, copyX, copyY, r, unblur)).ToList();
        var starts = Starts(rows);
        var result = rows.Select(r => ReadRow(r, starts, kind)).ToList();

        // Two members never have the same name. If two rows look the same (I and l are the same bar), neither says who it is.
        var twice = result.Where(r => r.Fingerprint is not null).GroupBy(r => r.Fingerprint).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet();
        return result.Select(r => r.Fingerprint is { } f && twice.Contains(f)
            ? r with { Fingerprint = null, Name = null, Why = "two rows look the same" } : r).ToList();
    }

    private Unblur[] UnblurFor(double scaleX, double scaleY)
    {
        if (!_unblur.TryGetValue((scaleX, scaleY), out var both))
            _unblur[(scaleX, scaleY)] = both =
                [new Unblur(scaleX, scaleY, Unblur.Filter.Bilinear), new Unblur(scaleX, scaleY, Unblur.Filter.Bicubic)];
        return both;
    }

    private PartyNameReading ReadRow(RowPicture row, IReadOnlyList<int> starts, Kind kind)
    {
        PartyNameReading Unread(string why) => new(row.Row, null, null, why, row.Area);
        if (row.Why is not null) return Unread(row.Why);
        // Every place names can start in this panel must give the same letters.
        var found = starts.Select(s => TextFrom(row, s)).OfType<Letters>().ToList();
        if (found.Count == 0) return Unread("letters not clear of the background");
        if (found.Any(f => !f.SameAs(found[0]))) return Unread("more than one way to see it");
        var t = found[0];
        return new PartyNameReading(row.Row, Encode(t, kind), Spell(t), null, new PixelRect(row.X + t.X, row.Y + t.Y, t.Width, t.Height));
    }

    /// <summary>
    /// Whether two fingerprints are the same name. Same: every pixel of the letters is. Different: at least 4 pixels differ however
    /// they are laid over each other. In between (an i and an l differ by 1 pixel, an h and an n by 2, a C and an O by 3), and for a
    /// fingerprint of another version: unsure. How the window was captured makes no difference: the letters come out the same.
    /// Names that differ only in a capital I for a small l are the same picture, so they count as the same.
    /// </summary>
    public static PartyNameMatch Compare(string a, string b)
    {
        if (Decode(a) is not var (first, _) || Decode(b) is not var (second, _)) return PartyNameMatch.Unsure;
        if (first.SameAs(second)) return PartyNameMatch.Same;
        for (var dy = -2; dy <= 2; dy++)
        for (var dx = -2; dx <= 2; dx++)
            if (first.Differences(second, dx, dy) < SurelyDifferent) return PartyNameMatch.Unsure;
        return PartyNameMatch.Different;
    }

    /// <summary><see cref="Compare"/> as <see cref="Core.Party.PartyRoster"/> asks for it. By name: the two enums' orders differ.</summary>
    public static FingerprintMatch Match(string stored, string read) => Compare(stored, read) switch
    {
        PartyNameMatch.Same => FingerprintMatch.Same,
        PartyNameMatch.Different => FingerprintMatch.Different,
        _ => FingerprintMatch.Unsure,
    };

    private const int SurelyDifferent = 4;

    // ---- the fingerprint: "pn1:", how the pixels were obtained, the size of the letters' box and its pixels

    private const string Version = "pn1";

    private enum Kind
    {
        Drawn = 'd',    // a window that isn't stretched
        Solved = 's',   // a stretched one, solved back to the same pixels
        Averaged = 'a', // a stretched one, averaged down and sharpened here
    }

    private static string Encode(Letters t, Kind kind)
    {
        var bits = new byte[(t.Ink.Length + 7) / 8];
        for (var i = 0; i < t.Ink.Length; i++)
            if (t.Ink[i]) bits[i / 8] |= (byte)(1 << i % 8);
        return $"{Version}:{(char)kind}:{t.Width}x{t.Height}:{Convert.ToBase64String(bits)}";
    }

    private static (Letters Text, Kind Kind)? Decode(string? s)
    {
        var parts = s?.Split(':') ?? [];
        if (parts.Length != 4 || parts[0] != Version || parts[1] is not ("d" or "s" or "a")) return null;
        var size = parts[2].Split('x');
        if (size.Length != 2 || !int.TryParse(size[0], out var w) || !int.TryParse(size[1], out var h) ||
            w is < 1 or > 255 || h is < 1 or > 64) return null;
        var bits = new byte[(w * h + 7) / 8];
        if (!Convert.TryFromBase64String(parts[3], bits, out var length) || length != bits.Length) return null;
        var ink = new bool[w * h];
        for (var i = 0; i < ink.Length; i++) ink[i] = (bits[i / 8] >> i % 8 & 1) != 0;
        return (new Letters(0, 0, w, h, ink), (Kind)parts[1][0]);
    }

    /// <summary>A fingerprint's letters, '#' per pixel, top row first (for the calibrate tool: it shows the name). Empty when it isn't one.</summary>
    public static IReadOnlyList<string> Draw(string fingerprint) => Decode(fingerprint) is not var (t, _) ? []
        : Enumerable.Range(0, t.Height).Select(y => string.Concat(Enumerable.Range(0, t.Width).Select(x => t[x, y] ? '#' : '.'))).ToList();

    /// <summary>A name's letters, cut to their ink.</summary>
    /// <param name="X">Left of the ink in the row's picture (not in the fingerprint: it depends on the widest name in the party).</param>
    private sealed record Letters(int X, int Y, int Width, int Height, bool[] Ink)
    {
        public bool this[int x, int y] => x >= 0 && y >= 0 && x < Width && y < Height && Ink[y * Width + x];

        public bool SameAs(Letters o) => Width == o.Width && Height == o.Height && Ink.AsSpan().SequenceEqual(o.Ink);

        /// <summary>Pixels that are ink in only one of the two, with the other moved by (dx, dy).</summary>
        public int Differences(Letters o, int dx, int dy)
        {
            var n = 0;
            for (var y = Math.Min(0, dy); y < Math.Max(Height, o.Height + dy); y++)
            for (var x = Math.Min(0, dx); x < Math.Max(Width, o.Width + dx); x++)
                if (this[x, y] != o[x - dx, y - dy]) n++;
            return n;
        }
    }

    // ---- one row

    /// <summary>The part of a row that holds the name, as the game drew it; its last column is the last one before the bar's frame.</summary>
    /// <param name="X">Its left in the copy.</param>
    private sealed record RowPicture(PartyPanelRow Row, string? Why, int X, int Y, Frame Picture)
    {
        public PixelRect Area => new(X, Y, Picture.Width, Picture.Height);

        /// <summary>
        /// For each possible colour of the letters: the pixels that have it, and the first column from which on no such pixel has one
        /// beside it that nearly has it (and so could belong to the letter as well).
        /// </summary>
        public List<(bool[] Ink, int ClearFrom)> Colours { get; } = [];

        /// <summary>The letters found from a column on (<see cref="TextFrom"/>), so that each is looked for once.</summary>
        public Dictionary<int, Letters?> Texts { get; } = new();
    }

    private RowPicture Prepare(Frame copy, int copyX, int copyY, PartyPanelRow row, Unblur[]? unblur)
    {
        // The bar was found by its top line, which starts one column in from the frame's corner. Blurred, it can be one off.
        int frameX = row.Bar.X - 1, frameY = row.Bar.Y, slack = unblur is null ? 1 : 2, margin = unblur is null ? 0 : Unblur.Margin;
        var reach = _look.MaxNameWidth + _look.NameEndToBar + _look.GapBefore;
        var around = PixelRect.FromEdges(frameX - slack - reach - margin, frameY - slack - _look.RowsAbove - margin,
                frameX + slack + FrameChecked + margin, frameY + slack + Math.Max(_look.RowsBelow, FrameHeight) + margin)
            .ClampTo(copy.Width, copy.Height);
        (frameX, frameY) = (frameX - around.X, frameY - around.Y);
        var picture = copy.Crop(around);
        var corner = unblur is null ? FrameCorner(picture, frameX, frameY, slack) : default;
        if (unblur is not null)
            // The filter the game stretched with shows in the bar's frame, whose colours are known.
            (picture, corner) = unblur.Select(u => u.Restore(picture, copyX + around.X, copyY + around.Y))
                .Select(p => (Picture: p, Corner: FrameCorner(p, frameX, frameY, slack))).MinBy(p => p.Corner.Error);

        var area = PixelRect.FromEdges(corner.X - reach, corner.Y - _look.RowsAbove, corner.X, corner.Y + _look.RowsBelow);
        var inside = area.ClampTo(picture.Width, picture.Height);
        var why = corner.Error > MaxFrameError ? "bar not sharp" : inside.Height != area.Height ? "at the edge of the copy" : null;
        var result = new RowPicture(row, why, around.X + inside.X, around.Y + inside.Y, picture.Crop(inside));
        if (why is null)
            FindColours(result, unblur is null ? _look.InkTolerance : _look.AveragedInkTolerance,
                unblur is null ? _look.DoubtTolerance : _look.AveragedDoubtTolerance);
        return result;
    }

    /// <summary>The part of the bar's frame, from its left, that is compared with how it should look.</summary>
    private const int FrameChecked = 14;

    /// <summary>The most its pixels may be off on average: more isn't the game's bar, or not undone well enough to trust the letters.</summary>
    private const double MaxFrameError = 45;

    /// <summary>
    /// The top left of the bar's 67 × 11 frame near where the bar was found, and how far it is from how the game draws it: a black line
    /// (the corner pixels show what is behind) with a white one inside it. On bright maps we saw the black at up to 76 (2026-12-06).
    /// </summary>
    private static (int X, int Y, double Error) FrameCorner(Frame f, int x, int y, int slack)
    {
        var best = (X: x, Y: y, Error: double.MaxValue);
        for (var y0 = y - slack; y0 <= y + slack; y0++)
        for (var x0 = x - slack; x0 <= x + slack; x0++)
        {
            if (x0 < 0 || y0 < 0 || x0 + FrameChecked > f.Width || y0 + FrameHeight > f.Height) continue;
            double error = 0;
            var n = 0;
            for (var i = 1; i < FrameHeight - 1; i++) Expect(x0, y0 + i, 0);
            for (var i = 2; i < FrameHeight - 2; i++) Expect(x0 + 1, y0 + i, 255);
            for (var i = 2; i < FrameChecked; i++)
            {
                Expect(x0 + i, y0, 0);
                Expect(x0 + i, y0 + 1, 255);
            }
            if (error / n < best.Error) best = (x0, y0, error / n);

            void Expect(int px, int py, int level)
            {
                var (b, g, r) = f.Pixel(px, py);
                error += Math.Max(Math.Abs(b - level), Math.Max(Math.Abs(g - level), Math.Abs(r - level)));
                n++;
            }
        }
        return best;
    }

    /// <summary>
    /// The letters' colour isn't settled: our notes of 2026-12-02 say white, and grey when away; the two other projects say black (and
    /// #404040 when away). So every grey is tried, and the letters must come out clean in one way only.
    /// </summary>
    private static void FindColours(RowPicture row, int inkTolerance, int doubtTolerance)
    {
        bool Beside(bool[] mask, int x, int y)
        {
            for (var yy = Math.Max(0, y - 1); yy <= Math.Min(row.Picture.Height - 1, y + 1); yy++)
            for (var xx = Math.Max(0, x - 1); xx <= Math.Min(row.Picture.Width - 1, x + 1); xx++)
                if (mask[yy * row.Picture.Width + xx]) return true;
            return false;
        }

        var bgra = row.Picture.Bgra;
        int w = row.Picture.Width, h = row.Picture.Height, n = w * h;
        for (var level = 0; level <= 256; level += 8)
        {
            var ink = new bool[n];
            var doubt = new bool[n];
            var any = 0;
            for (var i = 0; i < n; i++)
            {
                int b = bgra[i * 4], g = bgra[i * 4 + 1], r = bgra[i * 4 + 2];
                var off = Math.Max(Math.Abs(b - level), Math.Max(Math.Abs(g - level), Math.Abs(r - level)));
                if (off <= inkTolerance)
                {
                    ink[i] = true;
                    any++;
                }
                else if (off <= doubtTolerance) doubt[i] = true;
            }
            if (any < MinInk) continue;
            var clearFrom = 0;
            for (var y = 0; y < h; y++)
            for (var x = w - 1; x >= clearFrom; x--)
                if (ink[y * w + x] && Beside(doubt, x, y))
                {
                    clearFrom = x + 1;
                    break;
                }
            if (clearFrom < w) row.Colours.Add((ink, clearFrom));
        }
    }

    // ---- where the names start

    /// <summary>
    /// The columns names can start at in this panel, counted back from the bar's frame. All start in the same one. When no name is wide it
    /// is fixed. In a panel made wider for its widest name, that name ends at the bar, and all rows that can be read must start there too.
    /// </summary>
    private List<int> Starts(List<RowPicture> rows)
    {
        var starts = new List<(int Start, int Rows)>();
        var readable = new HashSet<RowPicture>();
        for (var start = _look.NameToBar; start <= _look.MaxNameWidth + _look.NameEndToBar; start++)
        {
            var texts = rows.Where(r => r.Why is null).Select(r => (Row: r, Text: TextFrom(r, start))).Where(t => t.Text is not null).ToList();
            if (texts.Count == 0) continue;
            readable.UnionWith(texts.Select(t => t.Row));
            // The widest name's last letter ends up to 3 columns (a 1) before the name's own width does, or 1 after (an f).
            var room = texts.Min(t => t.Row.Picture.Width - t.Text!.X - t.Text.Width) - _look.NameEndToBar;
            if (start == _look.NameToBar ? room >= -1 : room is >= -1 and <= 4) starts.Add((start, texts.Count));
        }
        // A row that can only be read from another column on contradicts it: something may cover the first letters of one of them.
        return starts.Where(s => s.Rows == readable.Count).Select(s => s.Start).ToList();
    }

    /// <summary>
    /// The letters of a row whose name starts <paramref name="start"/> columns before the bar's frame. Null when no colour gives clean
    /// letters there, or when two colours give different ones.
    /// </summary>
    private Letters? TextFrom(RowPicture row, int start)
    {
        if (row.Texts.TryGetValue(start, out var known)) return known;
        var left = row.Picture.Width - start;
        var texts = row.Colours.Where(c => c.ClearFrom <= left).Select(c => Clean(c.Ink, row.Picture.Width, row.Picture.Height, left))
            .OfType<Letters>().ToList();
        return row.Texts[start] = texts.Count > 0 && texts.All(t => t.SameAs(texts[0])) ? texts[0] : null;
    }

    // ---- the letters

    /// <summary>The ink from column <paramref name="left"/> on, when it is a whole name and nothing else; null otherwise.</summary>
    private Letters? Clean(bool[] ink, int w, int h, int left)
    {
        if (left < _look.GapBefore) return null;
        for (var y = 0; y < h; y++)
        for (var x = left - _look.GapBefore; x < left; x++)
            if (ink[y * w + x]) return null;
        if (OneBefore(ink, w, h, left)) return null;

        // The first letter starts at once (0 or 1 columns in), and no gap is wider than between two letters.
        int first = -1, right = left - 1, top = h, bottom = -1, count = 0;
        for (var x = left; x < w; x++)
        for (var y = 0; y < h; y++)
        {
            if (!ink[y * w + x]) continue;
            if (first < 0) first = x;
            if (x - right > MaxGap + 1) return null;
            right = x;
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
            count++;
        }
        if (first < 0 || first > left + 1 || count < MinInk) return null;
        int width = right + 1 - first, height = bottom + 1 - top;
        if (width < MinWidth || height is < 7 or > MaxLetterHeight) return null;

        var pixels = new bool[width * height];
        for (var y = 0; y < height; y++) Array.Copy(ink, (top + y) * w + first, pixels, y * width, width);
        var text = new Letters(first, top, width, height, pixels);
        return LooksWritten(text, count) ? text : null;
    }

    /// <summary>A 1 right before the name's start (4 empty columns can follow it): then the name starts earlier.</summary>
    private static bool OneBefore(bool[] ink, int w, int h, int left)
    {
        for (var x = left - MaxGap; x < left; x++)
        {
            if (x < 3) continue;
            int run = 0, longest = 0, beyond = 0;
            for (var y = 0; y < h; y++)
            {
                run = ink[y * w + x] ? run + 1 : 0;
                longest = Math.Max(longest, run);
                if (ink[y * w + x - 3]) beyond++;
            }
            if (longest >= 9 && beyond == 0) return true; // its stem; its flag is 2 columns wide, and the letter before it further away
        }
        return false;
    }

    /// <summary>Strokes one pixel thick, in pieces as tall as a letter (or the dot of an i or j): not patches of scenery.</summary>
    private static bool LooksWritten(Letters t, int count)
    {
        var blocks = 0;
        for (var y = 0; y + 1 < t.Height; y++)
        for (var x = 0; x + 1 < t.Width; x++)
            if (t[x, y] && t[x + 1, y] && t[x, y + 1] && t[x + 1, y + 1]) blocks++;
        if (blocks > count * 0.07) return false; // an M has 2 in 33, a 4 has 1, all others none

        var seen = new bool[t.Ink.Length];
        var stack = new Stack<(int X, int Y)>();
        for (var i = 0; i < seen.Length; i++)
        {
            if (!t.Ink[i] || seen[i]) continue;
            int size = 0, x0 = i % t.Width, top = i / t.Width, bottom = top;
            seen[i] = true;
            stack.Push((x0, top));
            while (stack.TryPop(out var p))
            {
                size++;
                bottom = Math.Max(bottom, p.Y);
                for (var y = p.Y - 1; y <= p.Y + 1; y++)
                for (var x = p.X - 1; x <= p.X + 1; x++)
                {
                    if (!t[x, y] || seen[y * t.Width + x]) continue;
                    seen[y * t.Width + x] = true;
                    stack.Push((x, y));
                }
            }
            var dot = size == 1 && !t[x0, top + 1] && t[x0, top + 2] && t[x0, top + 3];
            if (!dot && bottom - top + 1 is < 7 or > MaxLetterHeight) return false;
        }
        return true;
    }

    // ---- the name as text

    private const string Characters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    private const int MaxLetters = 13;

    /// <summary>
    /// The text whose picture in the pickup log's font (Arial 12, <see cref="PickupTypeface"/>) is exactly this, when only one is. A name
    /// with an I or l has two, so it stays unread; so does every name if the panel's font turns out to be another.
    /// </summary>
    private static string? Spell(Letters t)
    {
        if (PickupTypeface.Embedded() is not { } face || t.Height > MaxLetterHeight) return null;
        var found = new List<string>();
        // The first letter's ink starts 0 or 1 columns after the pen; the ink's top is a capital's, or a small letter's 2 rows lower.
        foreach (var top in new[] { 0, -2 })
        foreach (var start in new[] { 0, -1 })
            Next("", 0, new bool[t.Ink.Length], start, top);
        return found.Count == 1 ? found[0] : null;

        // Every letter that fits at the pen: its ink is all there, and nothing before the next letter's column is left unexplained.
        void Next(string text, double pen, bool[] drawn, int start, int top)
        {
            if (text.Length == MaxLetters) return;
            foreach (var c in Characters)
            {
                if (found.Count > 1) return;
                var g = face[c];
                var at = start + (int)Math.Floor(pen + 0.5) + g.Left;
                var with = (bool[])drawn.Clone();
                var fits = true;
                for (var y = 0; y < g.Rows.Length && fits; y++)
                for (var x = 0; x < g.Rows[y].Length && fits; x++)
                {
                    if (g.Rows[y][x] != '#') continue;
                    fits = t[at + x, top + g.Top + y];
                    if (fits) with[(top + g.Top + y) * t.Width + at + x] = true;
                }
                if (!fits) continue;
                var next = Math.Min(t.Width, start + (int)Math.Floor(pen + g.Advance + 0.5));
                for (var y = 0; y < t.Height && fits; y++)
                for (var x = 0; x < next && fits; x++)
                    fits = with[y * t.Width + x] == t[x, y];
                if (!fits) continue;
                if (with.AsSpan().SequenceEqual(t.Ink)) found.Add(text + c);
                else Next(text + c, pen + g.Advance, with, start, top);
            }
        }
    }
}
