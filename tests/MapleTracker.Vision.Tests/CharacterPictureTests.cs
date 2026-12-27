using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// The player's character: its name in the status bar, its name tag in the scene, and the picture cut out of places where it stood
/// still (docs/tasks/08-character-picture.md). All drawn: a made-up name, a made-up figure of blocks, made-up scenery.
/// </summary>
public class CharacterPictureTests
{
    private const string Name = "Synthname", Other = "Othername";
    private static readonly PickupTypeface Face = PickupTypeface.Embedded()!;

    // ── The name in the status bar ────────────────────────────────────────────────────────────────────────

    /// <summary>The drawn game window (1366×768) with a job and a name right of the level boxes, and the layout's level area.</summary>
    private static (Frame Frame, StatusBarLayout Layout, PixelRect Name) StatusBar(string name, bool job = true)
    {
        var f = GameScreen.Window(1366, 768, GameScreen.Shown.Ideal1x);
        int left = 1366 / 2 - 512, bottom = 768;
        if (job) Text(f, "Spearman", left + 186, bottom - 36);
        var at = Text(f, name, left + 186, bottom - 21);
        var layout = new StatusBarLayout(null, null, new PixelRect(left + 550, bottom - 20, 120, 16), new PixelRect(left + 550, bottom - 20, 120, 16),
            Level: PixelRect.FromEdges(left + 110, bottom - 38, left + 330, bottom - 1));
        return (f, layout, at);
    }

    [Fact]
    public void Reads_the_name_under_the_job()
    {
        var (frame, layout, at) = StatusBar(Name);
        var name = CharacterNameReader.Read(frame, layout);
        Assert.NotNull(name);
        Assert.True(Inside(at, name.Area) && name.Area.Width <= at.Width + 3 && name.Area.Height <= at.Height + 3, $"{name.Area} for the name at {at}");
        Assert.DoesNotContain(Name, name.ToString());
    }

    [Fact]
    public void Without_two_lines_there_is_no_name()
    {
        var (frame, layout, _) = StatusBar(Name, job: false);
        var why = new List<string>();
        Assert.Null(CharacterNameReader.Read(frame, layout, why.Add));
        Assert.Contains("lines", why.Single());
        Assert.Null(CharacterNameReader.Read(frame, layout with { Level = null }));
    }

    [Fact]
    public void The_fingerprint_tells_the_same_name_from_another()
    {
        var name = Read(Name);
        var again = Read(Name);
        var other = Read(Other);
        Assert.True(StatusName.Same(name.Fingerprint, again.Fingerprint));
        Assert.False(StatusName.Same(name.Fingerprint, other.Fingerprint));
        Assert.False(StatusName.Same(name.Fingerprint, Read("Synthnamx").Fingerprint)); // one letter off
        Assert.False(StatusName.Same(name.Fingerprint, "not a fingerprint"));

        var back = StatusName.FromFingerprint(name.Fingerprint);
        Assert.NotNull(back);
        Assert.Equal((name.Width, name.Height), (back.Width, back.Height));
        Assert.Equal(name.Luminance.Select(v => (int)Math.Round(v)), back.Luminance.Select(v => (int)Math.Round(v)));
        Assert.Null(StatusName.FromFingerprint("sn1:3x3:broken"));

        static StatusName Read(string text)
        {
            var (frame, layout, _) = StatusBar(text);
            return CharacterNameReader.Read(frame, layout)!;
        }
    }

    // ── The name tag in the scene ─────────────────────────────────────────────────────────────────────────

    private static StatusName StatusNameOf(string name)
    {
        var (frame, layout, _) = StatusBar(name);
        return CharacterNameReader.Read(frame, layout)!;
    }

    private static readonly PixelRect Scene = new(0, 0, 1366, 720);

    [Fact]
    public void Finds_the_tag_under_the_character()
    {
        var name = StatusNameOf(Name);
        var f = Scenery(3);
        var text = Tag(f, Name, 700, 400);
        Tag(f, Other, 300, 500); // somebody else
        var tag = NameTagFinder.Find(f, name, Scene);
        Assert.NotNull(tag);
        Assert.True(Math.Abs(tag.Text.X - text.X) <= 2 && Math.Abs(tag.Text.Y - text.Y) <= 2, $"{tag.Text} for the tag at {text}");
        Assert.InRange(tag.Score, NameTagFinder.MinScore, 1);
    }

    [Fact]
    public void No_tag_without_the_name_or_on_a_light_background()
    {
        var name = StatusNameOf(Name);
        var f = Scenery(4);
        Tag(f, Other, 700, 400);
        Assert.Null(NameTagFinder.Find(f, name, Scene));

        // The name in light text on a light window (a chat line, a list) isn't a tag.
        var light = Scenery(5);
        Fill(light, new PixelRect(600, 380, 200, 40), (225, 225, 230), 1);
        Text(light, Name, 640, 392);
        Assert.Null(NameTagFinder.Find(light, name, Scene));
    }

    // ── The picture ───────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One place: scenery, the figure with its feet at (x, feet), its tag under it; and what is copied above the tag.</summary>
    private static Frame? Place(CharacterCutout cutout, StatusName name, int seed, int x, int feet, bool otherPose = false, bool stretched = false)
    {
        var f = Scenery(seed);
        Figure(f, x, feet, otherPose);
        Tag(f, Name, x, feet + 6);
        if (stretched) f = GameView.ShrinkWindowFrame(Unstretch.Stretch(f, 1920, 1080));
        if (NameTagFinder.Find(f, name, Scene) is not { } tag) return null;
        var copy = f.Crop(CharacterCutout.AreaAbove(tag));
        cutout.Add(copy);
        return copy;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cuts_the_character_out_of_places_where_it_stood_still(bool stretched)
    {
        var name = StatusNameOf(Name);
        var cutout = new CharacterCutout(averaged: stretched);
        var random = new Random(7);
        for (var i = 0; i < 8; i++)
            Assert.NotNull(Place(cutout, name, 100 + i, random.Next(200, 1100), random.Next(200, 600), stretched: stretched));
        var why = new List<string>();
        var picture = cutout.Solve(why.Add);
        Assert.True(picture is not null, string.Join("; ", why));
        Assert.InRange(picture.Places, CharacterCutout.MinPlaces, 8);

        // The figure's own pixels, and nothing of the scenery: see-through around it.
        var p = picture.Picture;
        Assert.InRange(p.Width, FigureWidth - 2, FigureWidth + 2);
        Assert.InRange(p.Height, FigureHeight - 2, FigureHeight + 2);
        var (opaque, figure) = (0, 0);
        for (var y = 0; y < p.Height; y++)
        for (var x = 0; x < p.Width; x++)
        {
            var i = (y * p.Width + x) * 4;
            if (p.Bgra[i + 3] == 0) continue;
            opaque++;
            if (FigureColours.Any(c => Math.Abs(p.Bgra[i + 2] - c.R) + Math.Abs(p.Bgra[i + 1] - c.G) + Math.Abs(p.Bgra[i] - c.B) <= (stretched ? 60 : 3))) figure++;
        }
        Assert.InRange(opaque, FigurePixels * 0.9, FigurePixels * 1.1);
        Assert.True(figure >= opaque * (stretched ? 0.85 : 0.98), $"{figure} of {opaque} pixels are the figure's");
    }

    [Fact]
    public void Too_few_places_or_the_same_place_give_no_picture()
    {
        var name = StatusNameOf(Name);
        var few = new CharacterCutout();
        for (var i = 0; i < CharacterCutout.MinPlaces - 1; i++) Place(few, name, 200 + i, 400 + 40 * i, 400);
        var why = new List<string>();
        Assert.Null(few.Solve(why.Add));
        Assert.NotEmpty(why);

        // Standing in one place: the scenery agrees as much as the character does.
        var same = new CharacterCutout();
        for (var i = 0; i < 8; i++) Place(same, name, 300, 600, 400);
        Assert.Equal(1, same.Count); // the same copy replaces the one before
        Assert.Null(same.Solve());
    }

    [Fact]
    public void Take_again_avoids_the_pose_it_had()
    {
        var name = StatusNameOf(Name);
        var cutout = new CharacterCutout();
        for (var i = 0; i < 6; i++) Place(cutout, name, 400 + i, 300 + 120 * i, 300 + 30 * i);
        for (var i = 0; i < 6; i++) Place(cutout, name, 500 + i, 320 + 120 * i, 350 + 30 * i, otherPose: true);
        var first = cutout.Solve();
        Assert.NotNull(first);
        cutout.Avoid(first.Picture);
        var why = new List<string>();
        var second = cutout.Solve(why.Add);
        Assert.True(second is not null, $"{cutout.Count} copies; {string.Join("; ", why)}");
        Assert.Contains(why, w => w.Contains("the pose of a picture to take again"));
        Assert.NotEqual(first.Picture.Bgra, second.Picture.Bgra);
    }

    // ── Drawing ───────────────────────────────────────────────────────────────────────────────────────────

    private const int FigureWidth = 28, FigureHeight = 50;

    private static readonly (int R, int G, int B)[] FigureColours = [(240, 200, 160), (40, 90, 200), (70, 50, 40), (200, 200, 215), (30, 30, 30)];

    /// <summary>A head, a body, two legs and a sword: blocks of the figure's colours.</summary>
    private static readonly (int X, int Y, int W, int H, int Colour)[] Blocks =
    [
        (6, 0, 16, 4, 2), (6, 4, 16, 14, 0), (10, 9, 2, 2, 4), (17, 9, 2, 2, 4), (0, 18, 28, 20, 1), (4, 38, 9, 12, 2), (15, 38, 9, 12, 2),
        (26, 6, 2, 12, 3),
    ];

    /// <summary>Another pose: a tall hat, a grey coat, legs apart.</summary>
    private static readonly (int X, int Y, int W, int H, int Colour)[] OtherBlocks =
    [
        (4, 0, 20, 8, 4), (6, 8, 16, 12, 0), (2, 20, 24, 18, 3), (0, 38, 8, 12, 2), (20, 38, 8, 12, 2),
    ];

    private static int FigurePixels => Enumerable.Range(0, FigureWidth * FigureHeight).Count(i => Blocks.Any(b => In(b, i % FigureWidth, i / FigureWidth)));

    private static bool In((int X, int Y, int W, int H, int Colour) b, int x, int y) => x >= b.X && x < b.X + b.W && y >= b.Y && y < b.Y + b.H;

    private static void Figure(Frame f, int centre, int feet, bool otherPose)
    {
        int left = centre - FigureWidth / 2, top = feet - FigureHeight;
        foreach (var b in otherPose ? OtherBlocks : Blocks) Fill(f, new PixelRect(left + b.X, top + b.Y, b.W, b.H), FigureColours[b.Colour], 1);
    }

    /// <summary>Busy made-up scenery: blocks of colour, different for each seed.</summary>
    private static Frame Scenery(int seed)
    {
        var random = new Random(seed);
        var f = new Frame(1366, 768, new byte[1366 * 768 * 4]);
        for (var y = 0; y < 768; y += 12)
        for (var x = 0; x < 1366; x += 12)
            Fill(f, new PixelRect(x, y, 12, 12), (random.Next(256), random.Next(256), random.Next(256)), 1);
        for (var i = 0; i < f.Bgra.Length; i += 4) f.Bgra[i + 3] = 255;
        return f;
    }

    /// <summary>A name tag: the name in white on a half-dark box, centred at x. Returns where the text is.</summary>
    private static PixelRect Tag(Frame f, string name, int centre, int top)
    {
        var width = Face.Ink(name).Max(p => p.X) + 1;
        Fill(f, new PixelRect(centre - width / 2 - 3, top, width + 6, 15), (0, 0, 0), 0.6);
        return Text(f, name, centre - width / 2, top + 2);
    }

    private static PixelRect Text(Frame f, string text, int x, int y)
    {
        var ink = Face.Ink(text);
        foreach (var (px, py) in ink)
        {
            var i = ((y + py) * f.Width + x + px) * 4;
            f.Bgra[i] = f.Bgra[i + 1] = f.Bgra[i + 2] = 255;
        }
        return PixelRect.FromEdges(x + ink.Min(p => p.X), y + ink.Min(p => p.Y), x + ink.Max(p => p.X) + 1, y + ink.Max(p => p.Y) + 1);
    }

    private static void Fill(Frame f, PixelRect r, (int R, int G, int B) colour, double alpha)
    {
        r = r.ClampTo(f.Width, f.Height);
        for (var y = r.Y; y < r.Bottom; y++)
        for (var x = r.X; x < r.Right; x++)
        {
            var i = (y * f.Width + x) * 4;
            f.Bgra[i] = (byte)(f.Bgra[i] * (1 - alpha) + colour.B * alpha);
            f.Bgra[i + 1] = (byte)(f.Bgra[i + 1] * (1 - alpha) + colour.G * alpha);
            f.Bgra[i + 2] = (byte)(f.Bgra[i + 2] * (1 - alpha) + colour.R * alpha);
        }
    }

    private static bool Inside(PixelRect a, PixelRect b) => a.X >= b.X && a.Y >= b.Y && a.Right <= b.Right && a.Bottom <= b.Bottom;
}
