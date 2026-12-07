using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// The party panel under the minimap (docs/PARTY-EXP-PLAN.md, signal 0). Drawn panels always; the 2026-12-01/02 diag
/// frames when present (git-ignored samples): you lit, ZapTax grey, minimap expanded and collapsed, 1366×768 and
/// 1920×1080; and frames where the panel is covered (a loading screen, the inventory).
/// </summary>
public class PartyPanelReaderTests
{
    /// <summary>A panel bar as the game draws it: black outline, white line inside top and bottom, red or grey fill.</summary>
    private static void DrawBar(byte[] px, int width, int x, int y, double redFill)
    {
        void Set(int xx, int yy, byte r, byte g, byte b)
        {
            var i = (yy * width + xx) * 4;
            (px[i], px[i + 1], px[i + 2], px[i + 3]) = (b, g, r, 255);
        }
        for (var xx = x; xx < x + 65; xx++)
        {
            Set(xx, y, 0, 0, 0);
            Set(xx, y + 10, 0, 0, 0);
            Set(xx, y + 1, 255, 255, 255);
            Set(xx, y + 9, 255, 255, 255);
        }
        for (var yy = y + 1; yy < y + 10; yy++)
        {
            Set(x, yy, 0, 0, 0);
            Set(x + 64, yy, 0, 0, 0);
        }
        for (var yy = y + 2; yy <= y + 8; yy++)
        for (var xx = x + 1; xx < x + 64; xx++)
            if (xx - x < 63 * redFill) Set(xx, yy, 221, 0, 0);
            else Set(xx, yy, 75, 63, 66);
    }

    private static Frame Scenery(int w, int h)
    {
        var px = new byte[w * h * 4];
        var rng = new Random(3);
        for (var i = 0; i < px.Length; i += 4)
            (px[i], px[i + 1], px[i + 2], px[i + 3]) = ((byte)rng.Next(60, 200), (byte)rng.Next(90, 220), (byte)rng.Next(60, 200), 255);
        return new Frame(w, h, px);
    }

    [Fact]
    public void Reads_lit_and_grey_rows()
    {
        var f = Scenery(300, 300);
        DrawBar(f.Bgra, f.Width, 95, 120, 0.9); // you
        DrawBar(f.Bgra, f.Width, 95, 137, 0);   // away
        DrawBar(f.Bgra, f.Width, 95, 154, 0.3); // on your map, hurt

        var panel = PartyPanelReader.Read(f)!;
        Assert.Equal(3, panel.Members);
        Assert.Equal(2, panel.Lit);
        Assert.Equal([true, false, true], panel.Rows.Select(r => r.Lit));
        Assert.Equal(0.9, panel.Rows[0].Fill, 1);
    }

    [Fact]
    public void Reads_bars_whose_outline_shows_bright_scenery_through()
    {
        // 2026-12-06, Ant Tunnel I: over the bright yellow cave the bars' outlines are see-through grey, up to
        // (76, 74, 62), not black, in patches; the bars were missed.
        var f = Scenery(300, 300);
        for (var i = 0; i < f.Bgra.Length; i += 4) (f.Bgra[i], f.Bgra[i + 1], f.Bgra[i + 2]) = (98, 179, 196);
        DrawBar(f.Bgra, f.Width, 95, 40, 0.9);
        DrawBar(f.Bgra, f.Width, 95, 57, 0.6);
        DrawBar(f.Bgra, f.Width, 95, 74, 0.5);
        void Grey(int x, int y)
        {
            var i = (y * f.Width + x) * 4;
            (f.Bgra[i], f.Bgra[i + 1], f.Bgra[i + 2]) = (62, 74, 76);
        }
        for (var x = 120; x < 135; x++)
        {
            Grey(x, 74);      // top outline of the third bar
            Grey(x, 57 + 10); // bottom outline of the second
        }

        var panel = PartyPanelReader.Read(f)!;
        Assert.Equal(3, panel.Members);
        Assert.Equal(3, panel.Lit);
    }

    [Fact]
    public void Looks_beside_the_minimap_too()
    {
        // 2026-12-06: the panel at the top edge, right of the minimap window (bars at x ≈ 316 at 1366×768).
        var title = new TextLine("MINI MAP", [new TextWord("MINI", new PixelRect(5, 5, 20, 8)), new TextWord("MAP", new PixelRect(28, 5, 18, 8))]);
        var area = PartyPanelReader.SearchArea(title, 1366, 768);
        Assert.True(area.X <= 5 && area.Right >= 400 && area.Y == 0);
    }

    [Fact]
    public void No_panel_in_plain_scenery()
    {
        Assert.Null(PartyPanelReader.Read(Scenery(300, 300)));
    }

    [Fact]
    public void Without_the_minimap_nothing_is_looked_for()
    {
        Assert.True(PartyPanelReader.SearchArea(null, 1366, 768).IsEmpty);
    }

    public static TheoryData<string, int?, int> Frames => new()
    {
        { "frame-20261201-123636-map.png", 2, 1 },
        { "frame-20261201-123928-potion.png", 2, 1 },      // minimap smaller: panel higher up
        { "frame-20261201-123837-map.png", null, 0 },      // the inventory covers the panel
        { "frame-20261202-135907-map.png", 2, 1 },
        { "frame-20261202-140102-pickup.png", 2, 1 },      // olive and yellow leaves behind the panel
        { "frame-20261202-140211-unreadable.png", null, 0 }, // loading screen: all black
        { "frame-20261202-140314-pickup.png", 2, 1 },      // minimap collapsed
        { "frame-20261202-140359-unreadable.png", 2, 1 },  // 1920×1080, shrunk back
        { "frame-20261202-140732-map.png", 2, 1 },
    };

    [Theory]
    [MemberData(nameof(Frames))]
    public async Task Reads_the_panel_in_diag_frames(string file, int? members, int lit)
    {
        var path = Sample("samples/user/diag-frames/" + file);
        if (path is null) return; // sample not present on this machine

        var frame = GameView.ShrinkWindowFrame(await Frame.LoadAsync(path));
        // As the engine does when the minimap's title wasn't found: the top-left of the frame.
        var area = new PixelRect(0, 0, frame.Width / 3, frame.Height / 2);
        var ocr = new TextFinder();
        if (await MinimapReader.FindTitleAsync(ocr, frame, await ocr.ReadAsync(frame)) is { } title)
            area = PartyPanelReader.SearchArea(title, frame.Width, frame.Height);
        var panel = PartyPanelReader.Read(frame.Crop(area));
        Assert.Equal(members, panel?.Members);
        Assert.Equal(lit, panel?.Lit ?? 0);
    }

    private static string? Sample(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MapleTracker.slnx"))) dir = dir.Parent;
        var path = dir is null ? null : Path.Combine(dir.FullName, relative);
        return path is not null && File.Exists(path) ? path : null;
    }
}
