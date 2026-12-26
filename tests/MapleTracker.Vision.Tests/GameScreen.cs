using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// A drawn game window for each display setting: made-up scenery with the interface where the game has it. The status bar is drawn
/// after real ones (its colours, the outlined labels, white around the gauges), so that it is about as white as theirs: 8.6% around
/// the labels where real ones have 8.2–8.7%.
/// </summary>
public static class GameScreen
{
    public enum Shown { Stretched, Ideal1x, Ideal2x, Filtered, Bicubic }

    /// <param name="Level">The level's digits.</param>
    /// <param name="Log">The pickup log's lines, oldest first.</param>
    /// <param name="Count">The digits (0, 1 or 5) in a quick slot; null for the controller layout, without quick slots.</param>
    /// <param name="Bright">White clouds instead of scenery.</param>
    public sealed record Scene(string Level = "39", string Exp = "5.682[12.03%]", IReadOnlyList<string>? Log = null, string? Count = "150",
        IReadOnlyList<PartyPanelPainter.Member>? Party = null, bool Bright = false, int Seed = 1);

    /// <summary>The window's pixels.</summary>
    public static Frame Window(int width, int height, Shown shown, Scene? scene = null)
    {
        scene ??= new Scene();
        if (shown == Shown.Ideal1x) return Picture(width, height, scene);
        if (shown == Shown.Ideal2x) return ImageOps.ScaleNearest(Picture(width / 2, height / 2, scene), 2);
        var picture = Picture(GameView.PictureWidth(width, height), GameView.PictureHeight, scene);
        if (shown == Shown.Bicubic) return UnstretchTests.StretchBicubic(picture, width, height);
        var stretched = Unstretch.Stretch(picture, width, height);
        return shown == Shown.Filtered ? Sharpen(stretched, (double)height / GameView.PictureHeight) : stretched;
    }

    /// <summary>
    /// "Default Ratio (Filter Applied)": the picture plus 1.1 times its difference from a blurred copy (sigma 0.55 drawn pixels). The two
    /// numbers are from beanguri's Maple Classic Exp Overlay (MIT), which fitted them on real filtered windows. Checked here on its one
    /// real piece: 138 white pixels in the EXP label where the real one has 141, and 98 without the filter.
    /// </summary>
    public static Frame Sharpen(Frame f, double scale)
    {
        var sigma = 0.55 * scale;
        var reach = (int)Math.Ceiling(3 * sigma);
        var weights = Enumerable.Range(-reach, 2 * reach + 1).Select(i => (float)Math.Exp(-i * i / (2 * sigma * sigma))).ToArray();
        var total = weights.Sum();
        int w = f.Width, h = f.Height;
        var across = new float[w * h * 3];
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            for (var k = 0; k < 3; k++)
            {
                float v = 0;
                for (var i = -reach; i <= reach; i++) v += weights[i + reach] * f.Bgra[(y * w + Math.Clamp(x + i, 0, w - 1)) * 4 + k];
                across[(y * w + x) * 3 + k] = v / total;
            }
        });
        var px = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var o = (y * w + x) * 4;
                for (var k = 0; k < 3; k++)
                {
                    float v = 0;
                    for (var i = -reach; i <= reach; i++) v += weights[i + reach] * across[(Math.Clamp(y + i, 0, h - 1) * w + x) * 3 + k];
                    px[o + k] = (byte)Math.Clamp(Math.Round(f.Bgra[o + k] + 1.1 * (f.Bgra[o + k] - v / total)), 0, 255);
                }
                px[o + 3] = 255;
            }
        });
        return new Frame(w, h, px);
    }

    /// <summary>The picture the game draws at this size, with its interface at 1×.</summary>
    public static Frame Picture(int width, int height, Scene scene)
    {
        var f = new Frame(width, height, new byte[width * height * 4]);
        var tile = scene.Bright ? Clouds(320, 200) : PartyPanelPainter.Scenery(320, 200, scene.Seed);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x += tile.Width)
            Buffer.BlockCopy(tile.Bgra, y % tile.Height * tile.Width * 4, f.Bgra, (y * width + x) * 4, Math.Min(tile.Width, width - x) * 4);

        StatusBar(f, scene);
        if (scene.Count is { } count)
        {
            var (x, y) = SlotAt(width, height);
            QuickSlotReaderTests.Fill(f, x - 38, y - 4, 74, 72, 0x17, 0x17, 0x17);
            QuickSlotReaderTests.DrawSlot(f, x, y, count.Select(c => c.ToString()).ToArray());
        }
        if (scene.Party is { } party) PartyPanelPainter.Draw(f, 12, 60, PartyPanelPainter.BlackOnGrey, [.. party]);
        for (var i = 0; i < (scene.Log?.Count ?? 0); i++)
        {
            var top = height - ShadowTextLines.BottomLineOffset - (scene.Log!.Count - 1 - i) * ShadowTextLines.LinePitch;
            var ink = PickupTypeface.Embedded()!.InkEndingAt(scene.Log[i], width - LogSentenceReader.RightMargin);
            foreach (var (x, y) in ink) PartyPanelPainter.Blend(f, x + 1, top + y + 1, 0, 0, 0, 1);
            foreach (var (x, y) in ink) PartyPanelPainter.Blend(f, x, top + y, 255, 255, 255, 1);
        }
        return f;
    }

    /// <summary>Where the quick slot is: beside the status bar's right end, as in our 1366×768 frames.</summary>
    public static (int X, int Y) SlotAt(int width, int height) => (width / 2 + 362, height - 138);

    /// <summary>The status bar's fields, as its reader is given them, in a picture of this size.</summary>
    public static Readers.StatusBarLayout Layout(int width, int height)
    {
        var left = width / 2 - 512;
        PixelRect Field(int from, int to) => PixelRect.FromEdges(left + from, height - 34, left + to, height - 19);
        return new Readers.StatusBarLayout(Field(331, 436), Field(439, 540), Field(552, 680), Field(300, 540),
            PixelRect.FromEdges(left + 60, height - 39, left + 320, height - 3));
    }

    private static Frame Clouds(int width, int height)
    {
        var f = PartyPanelPainter.Scenery(width, height, 2);
        for (var i = 0; i < f.Bgra.Length; i++)
            if (i % 4 != 3) f.Bgra[i] = (byte)Math.Min(255, 215 + f.Bgra[i] / 4);
        return f;
    }

    private static readonly Dictionary<char, string[]> Label = new()
    {
        ['H'] = ["##..##", "##..##", "##..##", "######", "######", "##..##", "##..##", "##..##"],
        ['P'] = ["#####.", "##..##", "##..##", "##..##", "#####.", "##....", "##....", "##...."],
        ['M'] = ["##...##", "###.###", "#######", "#######", "##.#.##", "##...##", "##...##", "##...##"],
        ['E'] = ["######", "##....", "##....", "#####.", "#####.", "##....", "##....", "######"],
        ['X'] = ["##..##", "##..##", ".####.", "..##..", "..##..", ".####.", "##..##", "##..##"],
        ['.'] = ["..", "..", "..", "..", "..", "..", "##", "##"],
        ['L'] = ["##....", "##....", "##....", "##....", "##....", "##....", "######", "######"],
        ['V'] = ["##..##", "##..##", "##..##", "##..##", "##..##", ".####.", ".####.", "..##.."],
    };

    private static void StatusBar(Frame f, Scene scene)
    {
        int left = f.Width / 2 - 512, bottom = f.Height;
        void Fill(int x, int up, int w, int h, int grey, int g = -1, int b = -1) =>
            QuickSlotReaderTests.Fill(f, Math.Max(0, left + x), bottom - up, Math.Min(w, f.Width), h, (byte)grey, (byte)(g < 0 ? grey : g), (byte)(b < 0 ? grey : b));
        void Ink(string[] rows, int x, int up, (int R, int G, int B) c, bool outlined)
        {
            for (var pass = outlined ? 0 : 1; pass < 2; pass++)
            for (var y = 0; y < rows.Length; y++)
            for (var i = 0; i < rows[y].Length; i++)
            {
                if (rows[y][i] != '#') continue;
                if (pass == 0) Fill(x + i - 1, up - y + 1, 3, 3, 20);
                else Fill(x + i, up - y, 1, 1, c.R, c.G, c.B);
            }
        }
        void Outlined(string text, int x, int up)
        {
            foreach (var c in text)
            {
                Ink(Label[c], x, up, (255, 255, 255), outlined: true);
                x += Label[c][0].Length + 1;
            }
        }
        void Number(string text, int x)
        {
            foreach (var c in text)
            {
                Ink(StatusText.Font[c], x, c is '[' or ']' ? 31 : 30, c is '[' or ']' ? (170, 238, 0) : (255, 255, 255), outlined: false);
                x += StatusText.Font[c][0].Length + 1;
            }
        }

        // The panel: light edges, dark grey getting darker downwards; the buttons on its right.
        Fill(0, 46, 1024, 46, 170, 185, 198);
        for (var row = 0; row < 36; row++) Fill(3, 37 - row, 725, 1, 118 - 2 * row, 124 - 2 * row, 130 - 2 * row);
        Fill(272, 37, 2, 36, 170, 185, 198);
        foreach (var (x, r, g, b) in new[] { (734, 200, 10, 40), (828, 10, 110, 200), (922, 10, 110, 200) })
        {
            Fill(x, 38, 92, 36, r, g, b);
            for (var i = 0; i < 9; i++) Fill(x + 14 + 7 * i, 12, 4, 7, 255); // its caption
        }
        Fill(4, 36, 84, 34, 28);
        Outlined("LV.", 118, 22);

        var boxes = LevelReaderTests.Draw(scene.Level);
        for (var y = 0; y < 13; y++)
        for (var x = 0; x < 12 * scene.Level.Length - 1; x++)
        {
            var (b, g, r) = boxes.Pixel(10 + x, 8 + y);
            Fill(158 + x, 24 - y, 1, 1, r, g, b);
        }

        Outlined("HP", 332, 31);
        Number("[871/974]", 350);
        Outlined("MP", 440, 31);
        Number("[98/443]", 460);
        Outlined("EXP.", 553, 31);
        Number(scene.Exp, 582);
        foreach (var (x, w, fill, r, g, b) in new[] { (331, 106, 90, 230, 10, 10), (439, 106, 30, 10, 120, 230), (552, 117, 14, 200, 240, 0) })
        {
            Fill(x, 18, w, 15, 255);
            Fill(x + 2, 16, w - 4, 11, 190);
            Fill(x + 2, 16, fill, 11, r, g, b);
        }
    }
}
