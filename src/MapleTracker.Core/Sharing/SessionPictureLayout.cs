using MapleTracker.Core.GameData;

namespace MapleTracker.Core.Sharing;

/// <summary>The picture's colours, by what they are for; the app paints them from its own Palette.</summary>
public enum PictureColor
{
    Background,
    Surface,
    Line,
    IconBack,
    Text,
    TextDim,
    Accent,
    OnAccent,
    Exp,
    Profit,
    Mesos,
    Kills,
    Drops,
}

public readonly record struct PictureRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

public abstract record PictureElement(PictureRect Bounds);

/// <summary>A filled box with round corners (half its height: a disc).</summary>
public sealed record PictureBox(PictureRect Bounds, double Radius, PictureColor Fill, bool Outlined = false) : PictureElement(Bounds);

/// <summary>One line of text. <see cref="PictureElement.Bounds"/> is what its letters cover; it starts at X, on <paramref name="Baseline"/>.</summary>
/// <param name="Size">Font size in pixels.</param>
/// <param name="Bold">Semibold; otherwise regular.</param>
public sealed record PictureText(PictureRect Bounds, string Text, double Size, bool Bold, PictureColor Color, double Baseline) : PictureElement(Bounds);

/// <summary>An item's icon, scaled by a whole number so its pixels stay sharp.</summary>
public sealed record PictureIcon(PictureRect Bounds, string Item) : PictureElement(Bounds);

/// <summary>The character's picture (characters.json's id), scaled by a whole number so its pixels stay sharp.</summary>
public sealed record PictureCharacterImage(PictureRect Bounds, string Id) : PictureElement(Bounds);

/// <summary>The picture: elements at fixed places, drawn in this order.</summary>
/// <param name="WithoutIcon">Shown items whose icon isn't there (yet).</param>
/// <param name="Scene">The map's scenery, behind everything (<see cref="MapSceneLayout"/>); null: a plain background.</param>
public sealed record SessionPicture(int Width, int Height, IReadOnlyList<PictureElement> Elements, IReadOnlyList<string> WithoutIcon,
    MapScene? Scene = null);

/// <summary>The width of a line of text in the font it is painted with.</summary>
public delegate double TextMeasure(string text, double size, bool bold);

/// <summary>
/// Places a <see cref="SessionPictureContent"/> on a canvas 1200 wide, as tall as it needs. Discord shows a picture about 550 wide and
/// 350 tall, so the main figures are large, and the drops are next to them. Text that is too wide gets smaller, then
/// is cut off with "…"; all widths come from <see cref="TextMeasure"/>, so nothing overlaps whatever the font.
/// </summary>
public static class SessionPictureLayout
{
    public const int Width = 1200;

    private const double Margin = 44, Gap = 18, Inner = Width - 2 * Margin, Pad = 26, Radius = 16;
    private const double DropsWidth = 612, LabelSize = 24;
    private const double Slot = 76, MaxIcon = 72;
    private const int MaxIconScale = 2;

    /// <summary>Up to this many figures are large; the others are smaller.</summary>
    private const int Large = 2;

    /// <summary>So few drops go side by side under the figures: next to them they would leave a hole.</summary>
    private const int FewDrops = 2;

    public static SessionPicture Build(SessionPictureContent c, TextMeasure measure)
    {
        var p = new Page(measure);
        var y = Header(p, c) + 30;

        if (c.Drops is { Items.Count: > FewDrops } many && c.Figures.Count > 0)
        {
            var height = Math.Max(DropsHeight(many, RowPitch), ColumnHeight(c.Figures));
            Column(p, c.Figures, y, Inner - DropsWidth - Gap, height);
            DropList(p, many, Width - Margin - DropsWidth, y, DropsWidth, height);
            y += height + Gap;
        }
        else
        {
            y = Rows(p, c.Figures, y);
            if (c.Drops is { } drops)
            {
                var beside = drops.Items.Count <= FewDrops ? drops.Items.Count : 1;
                var height = DropsHeight(drops, RowPitch, beside);
                DropList(p, drops, Margin, y, Inner, height, beside);
                y += height + Gap;
            }
        }
        if (c.Party is { Count: > 0 } party) y = Party(p, party, y);

        var end = c.Drops is null && c.Figures.Count == 0 && c.Party is null ? y - 30 : y - Gap;
        if (c.Credit is { } credit)
        {
            end += 34;
            p.Text(credit, Margin, end, 22, false, PictureColor.TextDim, Inner);
            end += 6;
        }
        return new SessionPicture(Width, (int)Math.Ceiling(end + Margin), p.Elements,
            c.Drops?.Items.Where(d => d.Icon is null).Select(d => d.Item).ToList() ?? [], c.Scene);
    }

    /// <summary>The character is at most this high (and wide), at a whole number of times its size.</summary>
    private const double CharacterHeight = 150, CharacterWidth = 200;

    private const int MaxCharacterScale = 3;

    /// <summary>The map, what it was and how long, the mark in the corner and the character under it. Returns where it ends.</summary>
    private static double Header(Page p, SessionPictureContent c)
    {
        const double disc = 40, markSize = 27;
        const string name = "MapleTracker";
        var markLeft = Width - Margin - p.Measure(name, markSize, true) - 12 - disc;
        p.Box(markLeft, Margin, disc, disc, disc / 2, PictureColor.Accent);
        p.Centred("M", markLeft + disc / 2, Margin + 28, 22, PictureColor.OnAccent);
        p.Text(name, markLeft + disc + 12, Margin + 29, markSize, true, PictureColor.TextDim, Inner);

        // The character stands under the mark, on the right; the text keeps clear of it.
        var right = Inner;
        var below = 0.0;
        // A cut-out is never bigger than this (CharacterCutout.Width × Height); one that is, isn't one.
        if (c.Character is { Picture: { Width: > 0 and <= (int)CharacterWidth, Height: > 0 and <= (int)CharacterHeight } size } character)
        {
            var scale = Math.Clamp((int)Math.Min(CharacterHeight / size.Height, CharacterWidth / size.Width), 1, MaxCharacterScale);
            double w = size.Width * scale, h = size.Height * scale, top = Margin + disc + 16;
            p.Character(character.Id, Width - Margin - w, top, w, h);
            right = Width - Margin - w - 30 - Margin;
            below = top + h;
        }

        var room = Math.Min(markLeft - 30 - Margin, right);
        var facts = c.Facts;
        double y;
        // Without a map, the facts are the title.
        if (c.Map is null)
        {
            y = Margin + 42;
            p.Text(facts.Count > 0 ? string.Join("  ·  ", facts) : "Session", Margin, y, 50, true, PictureColor.Text, room, 34);
            return Math.Max(y + 12, below);
        }
        y = Margin + (c.Region is null ? 44 : 28);
        if (c.Region is { } region)
        {
            p.Text(region, Margin, y, 28, false, PictureColor.TextDim, room);
            y += 60;
            room = right;
        }
        const double titleSize = 56, minTitle = 44, moreSize = 32;
        var more = c.MoreMaps is { } m ? p.Measure(m, moreSize, false) + 22 : 0;
        var lines = p.Wrap(c.Map, titleSize, minTitle, true, room, more);
        for (var i = 0; i < lines.Lines.Count; i++)
        {
            if (i > 0) y += lines.Size * 1.12;
            var last = i == lines.Lines.Count - 1;
            var used = p.Text(lines.Lines[i], Margin, y, lines.Size, true, PictureColor.Text, last ? room - more : room);
            if (last && c.MoreMaps is { } text) p.Text(text, Margin + used + 22, y, moreSize, false, PictureColor.TextDim, room);
        }
        if (facts.Count > 0)
        {
            y += 54;
            p.Text(string.Join("  ·  ", facts), Margin, y, 34, true, PictureColor.TextDim, right);
        }
        return Math.Max(y + 10, below);
    }

    // ── Figures ────────────────────────────────────────────────────────────────────────────────────────────

    private const double LargeValue = 84, LineHeight = 32, ListRow = 50;

    private static double TileHeight(PictureFigure f, double value) => Pad + 18 + 20 + value * 0.74 + f.Notes.Count * LineHeight + (f.Notes.Count > 0 ? 8 : 0) + Pad;

    private static double RowHeight(PictureFigure f) => ListRow + f.Notes.Count * LineHeight;

    private static double ListHeight(IEnumerable<PictureFigure> figures) => figures.Sum(RowHeight) + 2 * Pad - 14;

    /// <summary>The left column next to the drops: large figures under each other, then the others as a list.</summary>
    private static double ColumnHeight(IReadOnlyList<PictureFigure> figures)
    {
        var rest = figures.Skip(Large).ToList();
        return figures.Take(Large).Sum(f => TileHeight(f, LargeValue) + Gap) - Gap + (rest.Count > 0 ? Gap + ListHeight(rest) : 0);
    }

    private static void Column(Page p, IReadOnlyList<PictureFigure> figures, double y, double width, double height)
    {
        var rest = figures.Skip(Large).ToList();
        var boxes = Math.Min(Large, figures.Count) + (rest.Count > 0 ? 1 : 0);
        var spare = (height - ColumnHeight(figures)) / boxes; // the column ends level with the drops
        foreach (var f in figures.Take(Large))
        {
            var h = TileHeight(f, LargeValue) + spare;
            Tile(p, f, Margin, y, width, h, LargeValue, spare / 2);
            y += h + Gap;
        }
        if (rest.Count == 0) return;
        p.Box(Margin, y, width, ListHeight(rest) + spare, Radius, PictureColor.Surface, outlined: true);
        var each = spare / rest.Count;
        y += Pad - 7;
        foreach (var f in rest)
        {
            var baseline = y + each / 2 + 34;
            var value = p.Right(f.Value, Margin + width - Pad, baseline, 36, PictureColor.Text, (width - 2 * Pad) * 0.62);
            p.Text(f.Label, Margin + Pad, baseline, 28, false, ColorOf(f.Id), width - 2 * Pad - value - 16);
            foreach (var note in f.Notes) p.Text(note, Margin + Pad, baseline += LineHeight, 24, false, PictureColor.TextDim, width - 2 * Pad);
            y += RowHeight(f) + each;
        }
    }

    /// <summary>Without a list of drops, the figures take the full width: large ones side by side, the others in a row under them.</summary>
    private static double Rows(Page p, IReadOnlyList<PictureFigure> figures, double y)
    {
        foreach (var (row, size) in new[] { (figures.Take(Large).ToList(), 100.0), (figures.Skip(Large).ToList(), 54.0) })
        {
            if (row.Count == 0) continue;
            var width = (Inner - (row.Count - 1) * Gap) / row.Count;
            var height = row.Max(f => TileHeight(f, size));
            for (var i = 0; i < row.Count; i++) Tile(p, row[i], Margin + i * (width + Gap), y, width, height, size, 0);
            y += height + Gap;
        }
        return y;
    }

    private static void Tile(Page p, PictureFigure f, double x, double y, double width, double height, double size, double down)
    {
        p.Box(x, y, width, height, Radius, PictureColor.Surface, outlined: true);
        var room = width - 2 * Pad;
        var baseline = y + down + Pad + 18;
        p.Label(f.Label, x + Pad, baseline, ColorOf(f.Id), room);
        baseline += 20 + size * 0.74;
        p.Text(f.Value, x + Pad, baseline, size, true, PictureColor.Text, room, size * 0.4);
        if (f.Notes.Count > 0) baseline += 8;
        foreach (var note in f.Notes) p.Text(note, x + Pad, baseline += LineHeight, 25, false, PictureColor.TextDim, room);
    }

    private static PictureColor ColorOf(string id) => id switch
    {
        "exp" => PictureColor.Exp,
        "profit" => PictureColor.Profit,
        "mesos" => PictureColor.Mesos,
        _ => PictureColor.Kills,
    };

    // ── Drops ──────────────────────────────────────────────────────────────────────────────────────────────

    private const double RowPitch = 88, DropsHead = Pad + 18 + 20, MoreHeight = 40;

    /// <param name="beside">How many drops are next to each other.</param>
    private static double DropsHeight(PictureDrops d, double pitch, int beside = 1) =>
        DropsHead + Lines(d, beside) * pitch - (pitch - Slot) + (d.More is null ? 0 : MoreHeight) + Pad;

    private static int Lines(PictureDrops d, int beside) => (d.Items.Count + beside - 1) / beside;

    private static void DropList(Page p, PictureDrops d, double x, double y, double width, double height, int beside = 1)
    {
        p.Box(x, y, width, height, Radius, PictureColor.Surface, outlined: true);
        var (left, right) = (x + Pad, x + width - Pad);
        var note = d.Note is { } n ? p.Right(n, right, y + Pad + 18, LabelSize, PictureColor.TextDim, (right - left) * 0.5, bold: false) + 20 : 0;
        p.Label(d.Title, left, y + Pad + 18, PictureColor.Drops, right - left - note);

        // A few drops next to a tall column get a little more room between them.
        var pitch = RowPitch;
        if (Lines(d, beside) is > 1 and var lines) pitch += Math.Min(40, (height - DropsHeight(d, RowPitch, beside)) / (lines - 1));
        var column = (right - left + Gap) / beside;
        for (var i = 0; i < d.Items.Count; i++)
            Drop(p, d.Items[i], left + i % beside * column, y + DropsHead + i / beside * pitch, column - Gap);
        if (d.More is { } more) p.Text(more, left, y + DropsHead + (Lines(d, beside) - 1) * pitch + Slot + 34, 26, false, PictureColor.TextDim, right - left);
    }

    private static void Drop(Page p, PictureDrop drop, double x, double y, double width)
    {
        var text = x;
        if (drop.Icon is { Width: > 0, Height: > 0 } icon && Math.Max(icon.Width, icon.Height) <= MaxIcon)
        {
            var scale = Math.Clamp((int)(MaxIcon / Math.Max(icon.Width, icon.Height)), 1, MaxIconScale);
            p.Box(x, y, Slot, Slot, 10, PictureColor.IconBack);
            p.Icon(drop.Item, Math.Floor(x + (Slot - icon.Width * scale) / 2), Math.Floor(y + (Slot - icon.Height * scale) / 2),
                icon.Width * scale, icon.Height * scale);
            text += Slot + 18;
        }
        p.Text(drop.Item, text, y + 32, 31, true, PictureColor.Text, x + width - text, 23);
        p.Text(drop.Detail, text, y + 66, 27, false, PictureColor.TextDim, x + width - text);
    }

    // ── Party ──────────────────────────────────────────────────────────────────────────────────────────────

    private static double Party(Page p, IReadOnlyList<string> parts, double y)
    {
        const double size = 28, min = 25;
        var label = p.LabelWidth("Party") + 26;
        var room = Inner - 2 * Pad - label;
        // Each part whole: on one line when they fit, else over more.
        var lines = new List<string>();
        foreach (var part in parts)
        {
            if (lines.Count > 0 && p.Measure($"{lines[^1]}  ·  {part}", min, false) <= room) lines[^1] += $"  ·  {part}";
            else lines.Add(part);
        }
        var height = 72 + (lines.Count - 1) * 38;
        p.Box(Margin, y, Inner, height, Radius, PictureColor.Surface, outlined: true);
        var baseline = y + 46;
        p.Label("Party", Margin + Pad, baseline, PictureColor.Kills, label);
        lines[0] = char.ToUpperInvariant(lines[0][0]) + lines[0][1..];
        foreach (var line in lines)
        {
            p.Text(line, Margin + Pad + label, baseline, size, false, PictureColor.Text, room);
            baseline += 38;
        }
        return y + height + Gap;
    }

    private sealed class Page(TextMeasure measure)
    {
        public List<PictureElement> Elements { get; } = [];

        public double Measure(string text, double size, bool bold) => measure(text, size, bold);

        public void Box(double x, double y, double width, double height, double radius, PictureColor fill, bool outlined = false) =>
            Elements.Add(new PictureBox(new(x, y, width, height), radius, fill, outlined));

        public void Icon(string item, double x, double y, double width, double height) => Elements.Add(new PictureIcon(new(x, y, width, height), item));

        public void Character(string id, double x, double y, double width, double height) =>
            Elements.Add(new PictureCharacterImage(new(Math.Floor(x), Math.Floor(y), width, height), id));

        /// <summary>Text from x on, made to fit; returns its width.</summary>
        /// <param name="min">The smallest size before it is cut off; 0: about four fifths of <paramref name="size"/>.</param>
        public double Text(string text, double x, double baseline, double size, bool bold, PictureColor color, double room, double min = 0)
        {
            var fit = Fit(text, size, min > 0 ? min : size * 0.8, bold, room);
            Add(fit.Text, x, baseline, fit.Size, bold, color, fit.Width);
            return fit.Width;
        }

        public double Right(string text, double right, double baseline, double size, PictureColor color, double room, bool bold = true)
        {
            var fit = Fit(text, size, size * 0.6, bold, room);
            Add(fit.Text, right - fit.Width, baseline, fit.Size, bold, color, fit.Width);
            return fit.Width;
        }

        public void Centred(string text, double x, double baseline, double size, PictureColor color)
        {
            var width = measure(text, size, true);
            Add(text, x - width / 2, baseline, size, true, color, width);
        }

        /// <summary>A heading as in the panels: a coloured dot and capitals ("EXP/h" stays as it is written).</summary>
        public void Label(string label, double x, double baseline, PictureColor color, double room)
        {
            const double dot = 13;
            Box(x, baseline - 15, dot, dot, dot / 2, color);
            Text(Capitals(label), x + dot + 12, baseline, LabelSize, true, color, room - dot - 12);
        }

        public double LabelWidth(string label) => 25 + measure(Capitals(label), LabelSize, true);

        private static string Capitals(string label) => label.ToUpperInvariant().Replace("/H", "/h");

        /// <summary>One line if it fits, smaller if needed; else two, broken between words.</summary>
        /// <param name="after">Room to keep free after the last line.</param>
        public (IReadOnlyList<string> Lines, double Size) Wrap(string text, double size, double min, bool bold, double room, double after)
        {
            for (var s = size; s >= min; s -= 2)
                if (measure(text, s, bold) <= room - after) return ([text], s);
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var first = words[0];
            var n = 1;
            while (n < words.Length - 1 && measure($"{first} {words[n]}", min, bold) <= room) first += " " + words[n++];
            return n < words.Length ? ([first, string.Join(' ', words[n..])], min) : ([text], min);
        }

        private (string Text, double Size, double Width) Fit(string text, double size, double min, bool bold, double room)
        {
            for (var s = size; s >= min; s--)
                if (measure(text, s, bold) is var w && w <= room) return (text, s, w);
            if (measure(text, min, bold) is var least && least <= room) return (text, min, least);
            // A scroll's chance ("… for ATT 60%") says more than the words before it.
            var end = text.LastIndexOf(' ') is > 0 and var space && text.EndsWith('%') && text.Length - space <= 5 ? text[space..] : "";
            var start = text[..^end.Length];
            while (start.Length > 1 && measure(start + "…" + end, min, bold) > room) start = start[..^1].TrimEnd();
            var cut = start + "…" + end;
            return (cut, min, Math.Min(room, measure(cut, min, bold)));
        }

        private void Add(string text, double x, double baseline, double size, bool bold, PictureColor color, double width) =>
            Elements.Add(new PictureText(new(x, baseline - 0.76 * size, width, 0.98 * size), text, size, bold, color, baseline));
    }
}
