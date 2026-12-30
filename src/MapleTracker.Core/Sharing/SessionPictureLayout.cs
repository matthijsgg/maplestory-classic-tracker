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
/// <param name="Outlined">White with a dark outline, readable over an icon: a drop's count.</param>
public sealed record PictureText(PictureRect Bounds, string Text, double Size, bool Bold, PictureColor Color, double Baseline, bool Outlined = false)
    : PictureElement(Bounds);

/// <summary>An item's icon, scaled by a whole number so its pixels stay sharp.</summary>
public sealed record PictureIcon(PictureRect Bounds, string Item) : PictureElement(Bounds);

/// <summary>A small platform from the map's tile set (<see cref="MapPlatform"/>), each tile scaled by <paramref name="Scale"/>.</summary>
public sealed record PicturePlatform(PictureRect Bounds, MapPlatform Platform, int Scale) : PictureElement(Bounds);

/// <summary>The character's picture (characters.json's id), scaled by a whole number so its pixels stay sharp.</summary>
public sealed record PictureCharacterImage(PictureRect Bounds, string Id) : PictureElement(Bounds);

/// <summary>The picture: elements at fixed places, drawn in this order.</summary>
/// <param name="Scene">The map's scenery, behind everything (<see cref="MapSceneLayout"/>); null: a plain background.</param>
public sealed record SessionPicture(int Width, int Height, IReadOnlyList<PictureElement> Elements, MapScene? Scene = null);

/// <summary>The width of a line of text in the font it is painted with.</summary>
public delegate double TextMeasure(string text, double size, bool bold);

/// <summary>
/// Places a <see cref="SessionPictureContent"/> on a canvas 1200 wide, as tall as it needs. Discord shows a picture about 550 wide and
/// 350 tall, so the time played and the level are the largest, over the rest. Under them, on the left, the maps the EXP came from with the
/// character standing under them; on the right the figures and the drops' icons, as the HUD shows them. Text that is too wide gets
/// smaller, then is cut off with "…"; all widths come from <see cref="TextMeasure"/>, so nothing overlaps whatever the font.
/// </summary>
public static class SessionPictureLayout
{
    public const int Width = 1200;

    private const double Margin = 44, Gap = 18, Inner = Width - 2 * Margin, Pad = 26, Radius = 16;
    private const double LabelSize = 24;

    /// <summary>The left column: the maps, and the character under them.</summary>
    private const double LeftWidth = 360;

    /// <summary>Up to this many figures are large; the others are a list.</summary>
    private const int Large = 2;

    public static SessionPicture Build(SessionPictureContent c, TextMeasure measure)
    {
        var p = new Page(measure);
        var top = Top(p, c);
        var y = top + 34;

        var character = CharacterSize(c);
        var left = c.Maps.Count > 0 || character is not null;
        var hasRight = c.Figures.Count > 0 || c.Drops is not null;
        // Without anything on the right, the left column has the width; without a left column, the right one has.
        var (rightX, rightWidth) = !left ? (Margin, Inner) : (Margin + LeftWidth + Gap, Inner - LeftWidth - Gap);
        var rightEnd = hasRight ? Right(p, c, rightX, y, rightWidth) : y;
        var leftEnd = left ? Left(p, c, character, y, hasRight ? LeftWidth : Inner, rightEnd) : y;
        var end = Math.Max(rightEnd, leftEnd);
        if (!left && !hasRight) end = top;

        if (c.Party is { Count: > 0 } party) end = Party(p, party, end + Gap);
        return new SessionPicture(Width, (int)Math.Ceiling(end + Margin), p.Elements, c.Scene);
    }

    // ── Top: the mark, the name and date, the time played and the level ────────────────────────────────────

    private const double HeroSize = 96, MinHero = 56, SideSize = 50, HeroGap = 64;

    /// <summary>Returns where it ends.</summary>
    private static double Top(Page p, SessionPictureContent c)
    {
        const double disc = 40, markSize = 27;
        const string name = "MapleTracker";
        var markLeft = Width - Margin - p.Measure(name, markSize, true) - 12 - disc;
        p.Box(markLeft, Margin, disc, disc, disc / 2, PictureColor.Accent);
        p.Centred("M", markLeft + disc / 2, Margin + 28, 22, PictureColor.OnAccent);
        p.Text(name, markLeft + disc + 12, Margin + 29, markSize, true, PictureColor.TextDim, Inner);
        var besideMark = markLeft - 30 - Margin;

        var label = Margin + 29;
        if (c.Facts.Count > 0)
        {
            p.Text(string.Join("  ·  ", c.Facts), Margin, label, 30, true, PictureColor.TextDim, besideMark);
            label += 62;
        }
        if (c.Heroes.Count == 0)
        {
            if (c.Facts.Count > 0) return label - 62 + 12;
            p.Text("Session", Margin, Margin + 42, 50, true, PictureColor.Text, besideMark);
            return Margin + 54;
        }

        // Each as wide as it wants; when they don't all fit, each gets its share.
        double Natural(PictureHero h) => Math.Max(p.LabelWidth(h.Label),
            p.Measure(h.Value, HeroSize, true) + (h.Side is { } side ? 18 + p.Measure(side, SideSize, true) : 0));
        var widths = c.Heroes.Select(Natural).ToList();
        var room = Inner - HeroGap * (c.Heroes.Count - 1);
        if (widths.Sum() > room) widths = widths.Select(w => room * w / widths.Sum()).ToList();

        var value = label + 20 + HeroSize * 0.74;
        var x = Margin;
        for (var i = 0; i < c.Heroes.Count; i++)
        {
            var h = c.Heroes[i];
            var width = widths[i];
            // The label is level with the mark when there is no line over it.
            p.Label(h.Label, x, label, h.Id == "level" ? PictureColor.Exp : PictureColor.Accent, c.Facts.Count > 0 ? width : Math.Min(width, besideMark - (x - Margin)));
            var sideWidth = h.Side is { } s ? Math.Min(p.Measure(s, SideSize, true), width * 0.45) : 0;
            var used = p.Text(h.Value, x, value, HeroSize, true, PictureColor.Text, width - (sideWidth > 0 ? sideWidth + 18 : 0), MinHero);
            if (h.Side is { } sideText) p.Text(sideText, x + used + 18, value, SideSize, true, PictureColor.Exp, width - used - 18, 30);
            x += width + HeroGap;
        }
        return value + 24;
    }

    // ── Left: the maps, and the character under them ───────────────────────────────────────────────────────

    /// <summary>The character is at most this high, at a whole number of times its size, and as wide as the column.</summary>
    private const double CharacterHeight = 400;

    private const int MaxCharacterScale = 5;

    /// <summary>Platform tiles are drawn this many times their size, or once when that doesn't fit.</summary>
    private const int PlatformScale = 2;

    /// <summary>The character's own size; null without one that fits.</summary>
    private static IconSize? CharacterSize(SessionPictureContent c) =>
        // A cut-out is never bigger than this (CharacterCutout.Width × Height); one that is, isn't one.
        c.Character is { Picture: { Width: > 0 and <= 200, Height: > 0 and <= 150 } size } ? size : null;

    /// <summary>
    /// The maps, and under them the character, standing on a small ledge of the map's own tiles when its scenery is there. It ends level
    /// with the right column: the character is made as large as fits there, and only when it doesn't fit even at its own size does
    /// the column grow.
    /// </summary>
    /// <param name="ground">Where the right column ends.</param>
    private static double Left(Page p, SessionPictureContent c, IconSize? character, double y, double width, double ground)
    {
        var end = y;
        if (c.Maps.Count > 0) end = Maps(p, c.Maps, Margin, y, width);
        if (character is not { } size) return end;
        var room = Math.Min(width, LeftWidth);
        var above = c.Maps.Count > 0 ? end + 30 : y;

        // The largest that fits the column's width and the room above the ground, else its own size.
        // A larger character comes first; for each, the ledge's tiles at twice their size, else at their own.
        IEnumerable<(int Scale, (MapPlatform Shape, int Scale)? Stand)> Fits(int scale) =>
            c.Scene?.Ground is { } tiles
                ? new[] { PlatformScale, 1 }.Select(t => (scale, Platform(tiles, size.Width * scale, room, t))).Where(f => f.Item2 is not null)
                : [(scale, null)];
        static double Below((MapPlatform Shape, int Scale)? stand) => stand is { } s ? (s.Shape.Height - s.Shape.Line) * s.Scale : 0;
        var largest = Math.Clamp((int)Math.Min(CharacterHeight / size.Height, room / size.Width), 1, MaxCharacterScale);
        var fit = Enumerable.Range(1, largest).Reverse().SelectMany(Fits)
            .FirstOrDefault(f => above + size.Height * f.Scale + Below(f.Stand) <= ground + 0.01, Fits(1).FirstOrDefault((1, null)));
        double w = size.Width * fit.Scale, h = size.Height * fit.Scale;

        if (fit.Stand is not { } stand)
        {
            var top = Math.Max(above, ground - h);
            p.Character(c.Character!.Id, Margin + (room - w) / 2, top, w, h);
            return top + h;
        }
        var (shape, tileScale) = stand;
        double pw = shape.Width * tileScale, ph = shape.Height * tileScale, line = shape.Line * tileScale;
        // The character's feet on the line, its head under the maps; the ledge's bottom level with the right column.
        var platformTop = Math.Floor(Math.Max(Math.Max(above, above + h - line), ground - ph));
        var left = Math.Floor(Margin + (room - pw) / 2);
        p.Platform(shape, tileScale, left, platformTop, pw, ph);
        p.Character(c.Character!.Id, left + shape.Middle * tileScale - w / 2, platformTop + line - h, w, h);
        return platformTop + ph;
    }

    /// <summary>A ledge a little wider than the character, its tiles <paramref name="scale"/> times their size, as wide as fits in
    /// <paramref name="room"/>; null when none does.</summary>
    private static (MapPlatform Shape, int Scale)? Platform(SceneGround ground, double character, double room, int scale)
    {
        for (var tiles = Math.Max(1, (int)Math.Ceiling((character + 40) / (SceneGround.TileWidth * scale))); tiles >= 1; tiles--)
            if (MapPlatform.Build(ground, tiles) is { } shape && shape.Width * scale <= room) return (shape, scale);
        return null;
    }

    private const double MapLine = 48, MapDetail = 32, MapRank = 36, MapName = 31, MinMapName = 24;

    /// <summary>A map's name on one line, smaller if needed, or on two.</summary>
    private static (IReadOnlyList<string> Lines, double Size) MapLines(Page p, PictureMap m, double room) => p.Wrap(m.Name, MapName, MinMapName, true, room, 0);

    private static double MapHeight((IReadOnlyList<string> Lines, double Size) name, PictureMap m) =>
        MapLine + (name.Lines.Count - 1) * name.Size * 1.15 + (m.Exp is not null ? MapDetail : 0);

    /// <summary>The maps as a numbered list; returns where it ends.</summary>
    private static double Maps(Page p, IReadOnlyList<PictureMap> maps, double x, double y, double width)
    {
        var (left, room) = (x + Pad, width - 2 * Pad);
        var indent = maps.Count > 1 ? MapRank : 0;
        var names = maps.Select(m => MapLines(p, m, room - indent)).ToList();
        var height = DropsHead + maps.Select((m, i) => MapHeight(names[i], m)).Sum() - 12 + Pad;
        p.Box(x, y, width, height, Radius, PictureColor.Surface, outlined: true);
        p.Label(maps.Count == 1 ? "Map" : "Maps", left, y + Pad + 18, PictureColor.Drops, room);
        var row = y + DropsHead;
        for (var i = 0; i < maps.Count; i++)
        {
            var (m, name) = (maps[i], names[i]);
            var baseline = row + 30;
            if (maps.Count > 1) p.Text($"{i + 1}", left, baseline, 30, true, PictureColor.TextDim, MapRank);
            for (var l = 0; l < name.Lines.Count; l++)
            {
                if (l > 0) baseline += name.Size * 1.15;
                p.Text(name.Lines[l], left + indent, baseline, name.Size, true, PictureColor.Text, room - indent, MinMapName);
            }
            if (m.Exp is { } exp) p.Text(exp, left + indent, baseline + MapDetail, 24, false, PictureColor.TextDim, room - indent, 18);
            row += MapHeight(name, m);
        }
        return y + height;
    }

    // ── Right: the figures and the drops ───────────────────────────────────────────────────────────────────

    private const double LargeValue = 72, LineHeight = 32, ListRow = 50;

    private static double TileHeight(PictureFigure f, double value) => Pad + 18 + 20 + value * 0.74 + f.Notes.Count * LineHeight + (f.Notes.Count > 0 ? 8 : 0) + Pad;

    private static double RowHeight(PictureFigure f) => ListRow + f.Notes.Count * LineHeight;

    private static double ListHeight(IEnumerable<PictureFigure> figures) => figures.Sum(RowHeight) + 2 * Pad - 14;

    /// <summary>The large figures side by side, the others as a list under them, then the drops; returns where it ends.</summary>
    private static double Right(Page p, SessionPictureContent c, double x, double y, double width)
    {
        var large = c.Figures.Take(Large).ToList();
        if (large.Count > 0)
        {
            var each = (width - (large.Count - 1) * Gap) / large.Count;
            var height = large.Max(f => TileHeight(f, LargeValue));
            for (var i = 0; i < large.Count; i++) Tile(p, large[i], x + i * (each + Gap), y, each, height, LargeValue);
            y += height + Gap;
        }
        var rest = c.Figures.Skip(Large).ToList();
        if (rest.Count > 0) y = List(p, rest, x, y, width) + Gap;
        if (c.Drops is { } drops) y = DropGrid(p, drops, x, y, width) + Gap;
        return y - Gap;
    }

    private static double List(Page p, IReadOnlyList<PictureFigure> figures, double x, double y, double width)
    {
        var height = ListHeight(figures);
        p.Box(x, y, width, height, Radius, PictureColor.Surface, outlined: true);
        var row = y + Pad - 7;
        foreach (var f in figures)
        {
            var baseline = row + 34;
            var value = p.Right(f.Value, x + width - Pad, baseline, 36, PictureColor.Text, (width - 2 * Pad) * 0.62);
            p.Text(f.Label, x + Pad, baseline, 28, false, ColorOf(f.Id), width - 2 * Pad - value - 16);
            foreach (var note in f.Notes) p.Text(note, x + Pad, baseline += LineHeight, 24, false, PictureColor.TextDim, width - 2 * Pad);
            row += RowHeight(f);
        }
        return y + height;
    }

    private static void Tile(Page p, PictureFigure f, double x, double y, double width, double height, double size)
    {
        p.Box(x, y, width, height, Radius, PictureColor.Surface, outlined: true);
        var room = width - 2 * Pad;
        var baseline = y + Pad + 18;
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

    private const double Slot = 84, SlotGap = 10, DropsHead = Pad + 18 + 20, MoreHeight = 44, MaxIcon = 76, CountSize = 25;
    private const int MaxIconScale = 2;

    /// <summary>The drops as the HUD shows them: icons in a grid, the count in the bottom right corner. Returns where it ends.</summary>
    private static double DropGrid(Page p, PictureDrops d, double x, double y, double width)
    {
        var (left, right) = (x + Pad, x + width - Pad);
        var columns = Math.Max(1, (int)((right - left + SlotGap) / (Slot + SlotGap)));
        var rows = (d.Items.Count + columns - 1) / columns;
        var height = DropsHead + rows * (Slot + SlotGap) - SlotGap + (d.More is null ? 0 : MoreHeight) + Pad;
        p.Box(x, y, width, height, Radius, PictureColor.Surface, outlined: true);
        p.Label(d.Title, left, y + Pad + 18, PictureColor.Drops, right - left);
        for (var i = 0; i < d.Items.Count; i++)
            Drop(p, d.Items[i], left + i % columns * (Slot + SlotGap), y + DropsHead + i / columns * (Slot + SlotGap));
        if (d.More is { } more) p.Text(more, left, y + DropsHead + rows * (Slot + SlotGap) - SlotGap + 38, 26, false, PictureColor.TextDim, right - left);
        return y + height;
    }

    private static void Drop(Page p, PictureDrop drop, double x, double y)
    {
        p.Box(x, y, Slot, Slot, 10, PictureColor.IconBack);
        // An icon too large for its place is scaled down evenly by the painter, rather than left out.
        var icon = drop.Icon;
        var largest = Math.Max(1, Math.Max(icon.Width, icon.Height));
        var scale = largest <= MaxIcon ? Math.Clamp((int)(MaxIcon / largest), 1, MaxIconScale) : MaxIcon / largest;
        double w = icon.Width * scale, h = icon.Height * scale;
        p.Icon(drop.Item, Math.Floor(x + (Slot - w) / 2), Math.Floor(y + (Slot - h) / 2), w, h);
        if (drop.Count is { } count) p.Count(count, x + Slot - 5, y + Slot - 7, CountSize, Slot - 8);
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
        return y + height;
    }

    private sealed class Page(TextMeasure measure)
    {
        public List<PictureElement> Elements { get; } = [];

        public double Measure(string text, double size, bool bold) => measure(text, size, bold);

        public void Box(double x, double y, double width, double height, double radius, PictureColor fill, bool outlined = false) =>
            Elements.Add(new PictureBox(new(x, y, width, height), radius, fill, outlined));

        public void Icon(string item, double x, double y, double width, double height) => Elements.Add(new PictureIcon(new(x, y, width, height), item));

        public void Platform(MapPlatform platform, int scale, double x, double y, double width, double height) =>
            Elements.Add(new PicturePlatform(new(x, y, width, height), platform, scale));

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

        /// <summary>An icon's count, as the HUD writes it: bold and outlined, ending at <paramref name="right"/>.</summary>
        public void Count(string text, double right, double baseline, double size, double room)
        {
            var fit = Fit(text, size, size * 0.6, true, room);
            Elements.Add(new PictureText(new(right - fit.Width, baseline - 0.76 * fit.Size, fit.Width, 0.98 * fit.Size), fit.Text, fit.Size, true,
                PictureColor.Text, baseline, Outlined: true));
        }

        /// <summary>A heading in its colour, in capitals ("EXP/h" stays as it is written).</summary>
        public void Label(string label, double x, double baseline, PictureColor color, double room) =>
            Text(Capitals(label), x, baseline, LabelSize, true, color, room);

        public double LabelWidth(string label) => measure(Capitals(label), LabelSize, true);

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
            var start = text;
            while (start.Length > 1 && measure(start + "…", min, bold) > room) start = start[..^1].TrimEnd();
            var cut = start + "…";
            return (cut, min, Math.Min(room, measure(cut, min, bold)));
        }

        private void Add(string text, double x, double baseline, double size, bool bold, PictureColor color, double width) =>
            Elements.Add(new PictureText(new(x, baseline - 0.76 * size, width, 0.98 * size), text, size, bold, color, baseline));
    }
}
