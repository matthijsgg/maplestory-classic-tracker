using MapleTracker.Core.Parsing;
using MapleTracker.Core.Tracking;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// Reads the pickup log ("You have gained mesos (+16)" …). It searches the lower right part of the window
/// until it sees pickup lines, then narrows to where they appeared. Only lines that parse as pickups are
/// returned (top to bottom), so moving name tags or chat don't disturb duplicate detection.
/// <para>
/// Classic at 1366×768 draws the log in a small pixel font with a drop shadow that Windows OCR can't read,
/// so lines are read with the glyph reader (<see cref="ShadowTextLines"/>) first. Characters it has no
/// template for come out as '?', and such lines don't parse. Windows OCR is the fallback for other fonts.
/// </para>
/// </summary>
public sealed partial class PickupLogReader(TextFinder ocr, PickupLogParser parser, GlyphClassifier? font = null)
{
    private static readonly TimeSpan ForgetRegionAfter = TimeSpan.FromSeconds(90);
    private readonly GlyphClassifier _font = font ?? GlyphClassifier.LoadPickupFont();
    private PixelRect? _region;
    private DateTimeOffset _lastHit;
    private int? _gridPhase;

    public PixelRect? Region => _region;

    /// <summary>How the game blurs its picture when it stretches it (its 1920×1080 mode); null when it draws at the window's size.</summary>
    public StretchModel? Stretch
    {
        get => _stretch;
        set
        {
            if (ReferenceEquals(value, _stretch)) return;
            _stretch = value;
            _sentences = null;
        }
    }

    private StretchModel? _stretch;
    private LogSentenceReader? _sentences;
    private bool _noTypeface;

    /// <summary>
    /// A sentence read as a whole counts when it fits this well, or, where the letters read no message, when it fits at least
    /// <see cref="MinSentenceFit"/> and beats every other sentence and number by <see cref="MinSentenceMargin"/>.
    /// </summary>
    public static double SureSentenceFit = 0.4, MinSentenceFit = 0.05, MinSentenceMargin = 0.03;

    /// <summary>
    /// A digit of a sentence that beats the next best digit for its place by less than this can't be told for sure (hidden by
    /// scenery, or faded): unless the letters read the same amount, the line is <see cref="PickupLogLine.Unsure"/>, and
    /// letters that read the line cleanly stand instead.
    /// </summary>
    public static double MinDigitMargin = 0.03;

    /// <summary>A weakly fitting sentence counts only with text in the row above or below it.</summary>
    public static bool WeakNeedsNeighbour = true;

    /// <summary>
    /// The item names an item line can show (the game data's droppable items) by inventory tab ("Equip", "Use", "Etc", "Setup"),
    /// or null for none known: the letters' reading of a name is replaced by the known name of the line's tab that, drawn, fits
    /// the line best, when it fits clearly better than the next (more clearly for an item not expected here, <see cref="ExpectedItem"/>).
    /// </summary>
    public Func<IReadOnlyDictionary<string, IReadOnlyCollection<string>>?>? ItemNames { get; set; }

    /// <summary>The inventory tab of an item line's end ("x1 earned. (Eqp)"), as the game data names it ("Equip").</summary>
    private static string TabOf(string end)
    {
        var tab = end[(end.LastIndexOf('(') + 1)..].TrimEnd(')');
        return tab == "Eqp" ? "Equip" : tab;
    }

    /// <summary>How many names closest to the letters' reading are drawn and compared.</summary>
    public static int NameCandidates = 30;

    /// <summary>A name is looked up only when the letters read at least this many of its letters.</summary>
    public static int MinNameLetters = 4;

    /// <summary>
    /// A drawn name expected on the map (<see cref="ExpectedItem"/>) is taken when it fits at least this well and beats the
    /// next best by <see cref="MinNameMargin"/>.
    /// </summary>
    public static double MinNameFit = 0.1, MinNameMargin = 0.03;

    /// <summary>
    /// A drawn name is sure when it fits at least <see cref="SureNameFit"/>, beats the next best by <see cref="SureNameMargin"/>
    /// and fits at least <see cref="SureNameRatio"/> times as well. Only a sure name is taken for an item not expected on the
    /// map. On the 2026-12 diag frames right names beat the next by 1.17× at least (Octopus Leg / Echopus Leg, Stiff / Soft
    /// Feather, Blue / Red Snail Shell).
    /// </summary>
    public static double SureNameFit = 0.2, SureNameMargin = 0.05, SureNameRatio = 1.15;

    /// <summary>
    /// Whether an item is expected to drop where the character is now (<see cref="Core.GameData.DropVocabulary.Expected"/>);
    /// null: every item is.
    /// </summary>
    public Func<string, bool>? ExpectedItem { get; set; }

    /// <summary>The rows (in the window) that line tops lie on, mod <see cref="ShadowTextLines.LinePitch"/>; null until learned.</summary>
    public int? GridPhase => _gridPhase;

    /// <summary>
    /// The lines of the last read that look like text, recognised or not ('?' for unknown characters).
    /// For diagnostics: they show which characters still need templates.
    /// </summary>
    public IReadOnlyList<string> LastSeen { get; private set; } = [];

    /// <summary>For diagnostics: per row of the last read, the sentence that fit best and whether it was taken.</summary>
    public IReadOnlyList<string> LastSentences { get; private set; } = [];

    /// <summary>How many of <see cref="LastSeen"/> did not parse as a pickup.</summary>
    public int LastUnread { get; private set; }

    /// <summary>
    /// The picture is another height now (the window was resized, or is captured another way): the log hangs from the bottom edge,
    /// so its lines, their grid and the place to look moved with it.
    /// </summary>
    /// <returns>How many rows further down the same lines are read from now on (<see cref="PickupLogTracker.Moved"/>).</returns>
    public int Resized(int oldHeight, int newHeight)
    {
        _region = null;
        var before = _gridPhase ?? ShadowTextLines.DefaultGridPhase(oldHeight);
        var after = ShadowTextLines.Mod(before + newHeight - oldHeight, ShadowTextLines.LinePitch);
        if (_gridPhase is not null) _gridPhase = after;
        return (newHeight - oldHeight + before - after) / ShadowTextLines.LinePitch;
    }

    public async Task<IReadOnlyList<PickupLogLine>> ReadAsync(Frame frame, StatusBarLayout? status, DateTimeOffset now)
    {
        var area = SearchArea(frame.Width, frame.Height, status, now);
        return await ReadAreaAsync(frame.Crop(area), area, frame.Width, frame.Height, now);
    }

    /// <summary>Where to look now: where messages appeared before, or the lower right part of the window.</summary>
    public PixelRect SearchArea(int frameWidth, int frameHeight, StatusBarLayout? status, DateTimeOffset now)
    {
        if (_region is not null && now - _lastHit > ForgetRegionAfter) _region = null;
        return (_region ?? DefaultSearch(frameWidth, frameHeight, status)).ClampTo(frameWidth, frameHeight);
    }

    /// <summary>
    /// Read the log from a copy of <paramref name="area"/> (a <see cref="SearchArea"/>). Returns every line
    /// that looks like text, also ones that don't parse (yet): their rows let <see cref="PickupLogTracker"/>
    /// follow the log as it scrolls. Nothing when no line parses.
    /// </summary>
    public async Task<IReadOnlyList<PickupLogLine>> ReadAreaAsync(Frame crop, PixelRect area, int frameWidth, int frameHeight,
        DateTimeOffset now)
    {
        // The search area always reaches the window's right edge, where the log's lines end. The lines lie on
        // a grid: where earlier lines were, or where Classic puts them in a window of this height.
        var phase = _gridPhase ?? ShadowTextLines.DefaultGridPhase(frameHeight);
        var gridPhase = ShadowTextLines.Mod(phase - area.Y, ShadowTextLines.LinePitch);
        var glyphLines = WithSentences(crop, area, gridPhase, Merge(Read(crop, gridPhase, yellow: false), Read(crop, gridPhase, yellow: true)));
        LastSeen = glyphLines.Select(l => l.Yellow ? "[yellow] " + l.Text : l.Text).ToList();
        LastUnread = glyphLines.Count(l => parser.Parse(l.Text) is null && !PickupLogParser.IsDismissed(l.Text));
        // Lines read surely: by the letters, or as a sentence that fits well. Sentences that only fit weakly don't stop the
        // fallback to Windows OCR (text in another font can look like faint sentences), and count only when it finds nothing.
        var hits = glyphLines.Where(l => !l.Weak && parser.Parse(l.Text) is not null).ToList();
        var lines = glyphLines;
        if (hits.Count > 0)
        {
            // Learn the grid from lines of normal height (no scenery stuck on top).
            var phases = hits.Where(l => l.Box.Height <= ShadowTextLines.LineHeight)
                .GroupBy(l => ShadowTextLines.Mod(l.Box.Y + area.Y, ShadowTextLines.LinePitch))
                .OrderByDescending(g => g.Count()).ToList();
            if (phases.Count > 0) _gridPhase = phases[0].Key;
        }

        if (hits.Count == 0)
        {
            var ocrLines = await ocr.ReadAsync(crop, scale: 2,
                preprocess: f => ImageOps.LightTextToBlackOnWhite(f, minLuminance: 170, maxSaturation: 90));
            var ocrHits = ocrLines.Where(l => parser.Parse(l.Text) is not null).Select(l => new Line(l.Text, l.Box, false, null)).ToList();
            if (ocrHits.Count > 0)
            {
                lines = hits = ocrHits;
                LastSeen = LastSeen.Concat(hits.Select(h => h.Text)).ToList();
            }
            else if (glyphLines.Any(l => parser.Parse(l.Text) is not null))
            {
                // Only faint sentences: the log, as far as can be told, but no place to learn it from.
                _lastHit = now;
                return Rows(lines, crop, area, _gridPhase ?? phase);
            }
        }
        if (hits.Count == 0) return [];

        // Positions in the whole window, for learning where the log is.
        var boxes = hits.Select(l => l.Box with { X = l.Box.X + area.X, Y = l.Box.Y + area.Y }).ToList();
        _lastHit = now;
        var h = Math.Max(8, boxes.Max(b => b.Height));
        var left = Math.Max(0, boxes.Min(b => b.X) - 3 * h);
        var top = Math.Max(0, boxes.Min(b => b.Y) - 8 * h);
        var bottom = Math.Min(frameHeight, boxes.Max(b => b.Bottom) + 2 * h);
        var learned = PixelRect.FromEdges(left, top, frameWidth, bottom);
        _region = _region is { } old
            ? PixelRect.FromEdges(Math.Min(old.X, learned.X), Math.Min(old.Y, learned.Y), frameWidth,
                Math.Max(old.Bottom, learned.Bottom))
            : learned;

        return Rows(lines, crop, area, _gridPhase ?? phase);
    }

    /// <summary>
    /// The lines on the log's grid (lines read slightly off it, under scenery, round to their row), each with how faded it
    /// is (<see cref="ShadowTextLines.Strength"/>), which tells new lines from old ones.
    /// </summary>
    private static List<PickupLogLine> Rows(List<Line> lines, Frame crop, PixelRect area, int grid) =>
        lines.OrderBy(l => l.Box.Y)
            .Select(l =>
            {
                var row = (int)Math.Round((l.Box.Y + area.Y - grid) / (double)ShadowTextLines.LinePitch);
                var strength = ShadowTextLines.Strength(crop, row * ShadowTextLines.LinePitch + grid - area.Y, l.Yellow);
                return new PickupLogLine(row, l.Text, l.Yellow, l.Unsure, l.WeakName, l.NameGuess, strength);
            })
            .ToList();

    private List<Line> Read(Frame crop, int gridPhase, bool yellow) =>
        ShadowTextLines.Find(crop, crop.Bounds, gridPhase, yellow)
            .Select(l => new Line(l.Read(_font), l.Box, yellow, l)).Where(l => LooksLikeText(l.Text)).ToList();

    /// <summary>A grid row read as a sentence: its text (an item's with the name the letters read), and what the letters read there.</summary>
    /// <param name="WeakName">An item's name drawn and fitted, but not surely (<see cref="PickupLogLine.WeakName"/>).</param>
    /// <param name="NameGuess">The drawn name that fit the item line best, taken or not (<see cref="PickupLogLine.NameGuess"/>).</param>
    private sealed record Row(int Top, LogSentenceReader.Reading R, string Text, Line? Letters, PickupEvent? LettersEvent, bool WeakName = false,
        string? NameGuess = null);

    /// <summary>A line read: its text, where it is in the crop, its colour, and its glyphs when the letters found it.</summary>
    /// <param name="Weak">A sentence that fits only weakly (below <see cref="SureSentenceFit"/>).</param>
    /// <param name="Unsure">A sentence whose number isn't sure (<see cref="MinDigitMargin"/>).</param>
    /// <param name="WeakName">See <see cref="PickupLogLine.WeakName"/>.</param>
    /// <param name="NameGuess">See <see cref="PickupLogLine.NameGuess"/>.</param>
    private sealed record Line(string Text, PixelRect Box, bool Yellow, GlyphLine? Glyphs, bool Weak = false, bool Unsure = false,
        bool WeakName = false, string? NameGuess = null);

    /// <summary>
    /// Every row of the grid read as one of the log's fixed sentences too (<see cref="LogSentenceReader"/>): where one fits
    /// well, or fits where the letters read no message, it replaces the letters' reading or adds the line they missed
    /// (faded lines often show the letter reader no ink at all). The end of an item line ("x1 earned. (Etc)") keeps the name
    /// the letters read before it.
    /// </summary>
    private List<Line> WithSentences(Frame crop, PixelRect area, int gridPhase, List<Line> lines)
    {
        if (_noTypeface) return lines;
        if (_sentences is null)
        {
            if (PickupTypeface.Embedded() is not { } face)
            {
                _noTypeface = true;
                return lines;
            }
            _sentences = new LogSentenceReader(face, _stretch);
        }
        var result = new List<Line>(lines);
        var rows = new List<Row>();
        var notes = new List<string>();
        for (var top = gridPhase; top + ShadowTextLines.LineHeight + 4 <= crop.Height; top += ShadowTextLines.LinePitch)
        {
            if (_sentences.Read(crop, area.X, area.Y, top) is not { } r) continue;
            var letters = result.FirstOrDefault(l => Math.Abs(l.Box.Y - top) <= 3);
            var text = r.Text;
            var weakName = false;
            string? guess = null;
            if (r.IsItemEnd)
            {
                // The name the letters read before the end; without one there is no item to count.
                var name = letters?.Glyphs?.Read(_font, before: r.Left - 1).Trim() ?? "";
                if (name.Count(char.IsLetter) < 2)
                {
                    notes.Add($"{top}: {r.Text} fit {r.Fit:0.000}, no name before it in \"{letters?.Text}\"");
                    continue;
                }
                // The known name that, drawn, fits best. A reading that starts with an unknown or small letter lost the
                // name's first letters: its line may start further left than the letters saw ink. So did one that reads as
                // a known name from a later word on ("Eye Tail", with "Curse" behind a tree trunk).
                if (name.Count(char.IsLetterOrDigit) >= MinNameLetters &&
                    ItemNames?.Invoke() is { } byTab && byTab.TryGetValue(TabOf(r.Text), out var known) &&
                    ItemNameMatcher.Closest(name, known, NameCandidates) is { Count: > 0 } candidates)
                {
                    var startSeen = char.IsUpper(name[0]) && name[0] != 'I' && !ItemNameMatcher.StartsAtLaterWord(name, candidates);
                    var fits = _sentences.FitNames(crop, area.X, area.Y, top, r.Text, candidates, letters?.Box.X, startSeen);
                    if (fits.Count > 0)
                    {
                        var (best, second) = (fits[0], fits.Count > 1 ? fits[1].Fit : 0);
                        guess = best.Name;
                        var margin = best.Fit - second;
                        var sure = best.Fit >= SureNameFit && margin >= SureNameMargin && best.Fit >= second * SureNameRatio;
                        // Compared with every name, so the pixels say which is closest; an item not expected here needs a sure fit.
                        var expected = ExpectedItem?.Invoke(best.Name) ?? true;
                        var take = expected ? best.Fit >= MinNameFit && margin >= MinNameMargin : sure;
                        // The pixels only judge the names they could draw here. One the letters read closer, that couldn't be
                        // drawn (wider than the area read, or starting elsewhere), may well be it: the letters stand
                        // (2026-12-29: "?rihalcon Ore" taken for Emerald Ore, Orihalcon Ore not drawn).
                        var undrawn = candidates.Where(c => !fits.Any(f => string.Equals(f.Name, c, StringComparison.OrdinalIgnoreCase))).ToList();
                        var closerUndrawn = take && undrawn.Count > 0 && !ItemNameMatcher.NoneCloser(name, best.Name, undrawn);
                        if (closerUndrawn) take = false;
                        notes.Add($"{top}: name \"{name}\" -> " + string.Join(", ", fits.Take(3).Select(f => $"{f.Name} {f.Fit:0.000}")) +
                                  (take ? sure ? " (sure)" : " (taken)" : closerUndrawn ? " (not taken: a closer name couldn't be drawn)" :
                                      expected ? " (not taken)" : " (not taken: not expected here)"));
                        if (take)
                        {
                            // Letters that spelled this very name, every one recognised, make it sure too.
                            weakName = !sure && !string.Equals(name, best.Name, StringComparison.OrdinalIgnoreCase);
                            name = best.Name;
                        }
                    }
                }
                text = name + " " + r.Text;
            }
            rows.Add(new Row(top, r, text, letters, letters is null ? null : parser.Parse(letters.Text), weakName, guess));
        }

        // Which sentences count. One that fits well always does. Where the letters read a message without unknown characters,
        // theirs stands; where theirs has some ('?', repaired by the parser), a sentence saying the same replaces it, so the
        // line is sure at once. Where the letters read no message, a sentence fitting weakly counts when it beats the others
        // and the row above or below holds text too (a line the letters found, or another sentence): the log is one stack
        // of lines, while scenery away from it can now and then look like a faint sentence.
        bool Sure(Row x) => x.R.Fit >= SureSentenceFit;
        bool Confirms(Row x) => x.LettersEvent is { } e && x.Letters!.Text.Contains('?') &&
                                parser.Parse(x.Text) is { } s && s.Kind == e.Kind && s.Amount == e.Amount && x.R.Fit >= MinSentenceFit;
        var weak = rows.Where(x => !Sure(x) && x.LettersEvent is null && x.R.Fit >= MinSentenceFit && x.R.Margin >= MinSentenceMargin).ToList();
        var texts = result.Select(l => l.Box.Y).Concat(rows.Where(Sure).Select(x => x.Top)).Concat(weak.Select(x => x.Top)).ToList();
        // A sentence whose number can't be told reads '?' for its digits (unless the letters read the same amount), and
        // doesn't replace letters that read the line cleanly.
        bool UnsureDigits(Row x) => x.R.DigitMargin < MinDigitMargin && !Confirms(x);
        bool LettersClean(Row x) => x.LettersEvent is not null && !x.Letters!.Text.Contains('?');
        var taken = rows.Where(x => Sure(x) || Confirms(x))
            .Concat(weak.Where(x => !WeakNeedsNeighbour || texts.Any(t => Math.Abs(Math.Abs(t - x.Top) - ShadowTextLines.LinePitch) <= 3)))
            .Where(x => !(UnsureDigits(x) && LettersClean(x)))
            .ToList();
        LastSentences = rows.Select(x => $"{x.Top}: {x.Text} fit {x.R.Fit:0.000} margin {x.R.Margin:0.000} digits {x.R.DigitMargin:0.000}" +
            (taken.Contains(x) ? "" : " (not taken)")).Concat(notes).ToList();

        foreach (var x in taken)
        {
            var i = x.Letters is null ? -1 : result.IndexOf(x.Letters);
            // The sentence's colour: the letters' white mask often reads yellow lines too.
            var yellow = !x.R.IsItemEnd && x.R.Yellow;
            var line = new Line(x.Text, x.Letters?.Box ?? PixelRect.FromEdges(x.R.Left, x.Top, x.R.Right, x.Top + ShadowTextLines.LineHeight),
                yellow, x.Letters?.Glyphs, Weak: !Sure(x) && !Confirms(x), Unsure: UnsureDigits(x), WeakName: x.WeakName,
                NameGuess: x.NameGuess);
            if (i >= 0) result[i] = line;
            else result.Add(line);
        }
        // Letters that stand for an item line keep the name drawn there as their guess too.
        foreach (var x in rows.Where(x => !taken.Contains(x) && x.NameGuess is not null && x.Letters is not null &&
                                          x.LettersEvent?.Kind == PickupKind.Item))
            if (result.IndexOf(x.Letters!) is var i and >= 0)
                result[i] = x.Letters! with { NameGuess = x.NameGuess };
        return result.OrderBy(l => l.Box.Y).ToList();
    }

    /// <summary>
    /// The white and the yellow lines together. Where both colours found a line on the same row (scenery read as
    /// text in one of them), the one that parses wins, the white one when both do.
    /// </summary>
    private List<Line> Merge(List<Line> white, List<Line> yellow)
    {
        var lines = new List<Line>(white);
        foreach (var y in yellow)
        {
            var i = lines.FindIndex(w => Math.Abs(w.Box.Y - y.Box.Y) <= 3);
            if (i < 0) lines.Add(y);
            else if (parser.Parse(lines[i].Text) is null && parser.Parse(y.Text) is not null) lines[i] = y;
        }
        return lines.OrderBy(l => l.Box.Y).ToList();
    }

    /// <summary>Enough recognised letters to be a line of text rather than scenery read as '?', '.' and '\''.</summary>
    private static bool LooksLikeText(string line) => line.Count(char.IsLetterOrDigit) >= 6;

    /// <summary>Where the log is looked for before any line has been seen: the lower right part of the window.</summary>
    public static PixelRect DefaultSearch(int frameWidth, int frameHeight, StatusBarLayout? status = null)
    {
        var bottom = status is not null ? status.Exp.Y : (int)(frameHeight * 0.92);
        return PixelRect.FromEdges(frameWidth / 2, (int)(frameHeight * 0.35), frameWidth, bottom);
    }
}
