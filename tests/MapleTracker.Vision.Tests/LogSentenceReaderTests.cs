using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// Log lines drawn the way the game draws them (<see cref="PickupTypeface"/>, a black shadow one pixel down and right, faded
/// into the scene), over textured scenery, and read back whole by <see cref="LogSentenceReader"/>.
/// </summary>
public class LogSentenceReaderTests
{
    // A crop of the lower right of a 1366×768 window, as the tracker reads the log from.
    private const int OriginX = 1133, OriginY = 430, CropWidth = 233, CropHeight = 215;
    private const int Top = 150;

    private static readonly (byte R, byte G, byte B) White = (255, 255, 255), Yellow = (255, 255, 0);

    private static readonly PickupTypeface Face = PickupTypeface.Embedded()
                                                  ?? throw new InvalidOperationException("pickup-typeface.json is not built in");

    /// <summary>Grass and dirt: what the log is often seen over.</summary>
    private static (float B, float G, float R) Scenery(int x, int y)
    {
        var v = Math.Sin(x * 0.45) * Math.Cos(y * 0.6) + 0.5 * Math.Sin((x + 2 * y) * 0.21);
        return ((float)(40 + 15 * v), (float)(110 + 35 * v), (float)(70 + 30 * v));
    }

    private static Frame Draw(string? text, (byte R, byte G, byte B) ink, double fade, StretchModel? stretch)
    {
        var right = CropWidth - LogSentenceReader.RightMargin;
        var textInk = text is null ? [] : Face.InkEndingAt(text, right).Select(p => (OriginX + p.X, OriginY + Top + p.Y)).ToHashSet();
        (float B, float G, float R) Drawn(int x, int y)
        {
            var bg = Scenery(x, y);
            if (textInk.Contains((x, y)))
                return ((float)(fade * ink.B + (1 - fade) * bg.B), (float)(fade * ink.G + (1 - fade) * bg.G), (float)(fade * ink.R + (1 - fade) * bg.R));
            if (textInk.Contains((x - 1, y - 1)))
                return ((float)((1 - fade) * bg.B), (float)((1 - fade) * bg.G), (float)((1 - fade) * bg.R));
            return bg;
        }

        var area = new PixelRect(OriginX, OriginY, CropWidth, CropHeight);
        var bgra = new byte[CropWidth * CropHeight * 4];
        var blurred = stretch?.Blur(area, Drawn);
        for (var y = 0; y < CropHeight; y++)
        for (var x = 0; x < CropWidth; x++)
        {
            var k = y * CropWidth + x;
            var (b, g, r) = blurred is null ? Drawn(OriginX + x, OriginY + y) : (blurred[3 * k], blurred[3 * k + 1], blurred[3 * k + 2]);
            bgra[4 * k] = (byte)Math.Clamp(Math.Round(b), 0, 255);
            bgra[4 * k + 1] = (byte)Math.Clamp(Math.Round(g), 0, 255);
            bgra[4 * k + 2] = (byte)Math.Clamp(Math.Round(r), 0, 255);
            bgra[4 * k + 3] = 255;
        }
        return new Frame(CropWidth, CropHeight, bgra);
    }

    public static TheoryData<string, bool, double, bool, string> Lines => new()
    {
        { "You have gained mesos (+52)", false, 1.0, false, "You have gained mesos (+52)" },
        { "You received EXP (+1234)", false, 0.6, true, "You received EXP (+1234)" },
        { "You received EXP (+18)", true, 0.5, true, "You received EXP (+18)" },
        // Faded yellow over scenery: the lines the letter reader loses.
        { "Bonus EXP for PARTY (+4)", true, 0.4, true, "Bonus EXP for PARTY (+4)" },
        { "Red Potion x12 earned. (Use)", false, 0.8, true, "x12 earned. (Use)" },
        { "Wild Boar Tooth x1 earned. (Etc)", false, 0.5, false, "x1 earned. (Etc)" },
        { "You can't get anymore items.", false, 1.0, true, "You can't get anymore items." },
    };

    [Theory]
    [MemberData(nameof(Lines))]
    public void A_drawn_line_reads_as_its_sentence(string text, bool yellow, double fade, bool stretched, string expected)
    {
        var stretch = stretched ? StretchModel.For(1920, 1080, 1366, 768) : null;
        var reader = new LogSentenceReader(Face, stretch);
        var r = reader.Read(Draw(text, yellow ? Yellow : White, fade, stretch), OriginX, OriginY, Top);

        Assert.NotNull(r);
        Assert.Equal(expected, r.Text);
        Assert.Equal(yellow, r.Yellow);
        Assert.True(r.Fit >= Readers.PickupLogReader.SureSentenceFit, $"fit {r.Fit:0.000}");
    }

    [Theory]
    [InlineData("Wild Boar Tooth", "Wild Boar Tooth")]      // 86.0 wide: shown whole
    [InlineData("Charm of the Undead", "Charm of the U...")] // cut as the game cuts it
    [InlineData("Horny Mushroom Cap", "Horny Mushroo...")]
    [InlineData("Green Mushroom Cap", "Green Mushroo...")]
    public void Long_item_names_are_shown_cut_short(string name, string shown) => Assert.Equal(shown, Face.ShownName(name));

    private static readonly string[] Candidates =
        ["Orange Potion", "Blue Potion", "Red Potion", "Speed Potion", "Horny Mushroom Cap", "Blue Mushroom Cap", "Mushroom Spore"];

    [Theory]
    [InlineData("Orange Potion", "Use", 0.6, "Orange Potion")]
    [InlineData("Blue Potion", "Use", 0.4, "Blue Potion")]
    [InlineData("Horny Mushroom Cap", "Etc", 0.6, "Horny Mushroom Cap")] // drawn cut short, as the game does
    public void A_drawn_item_name_fits_best_as_itself(string name, string tab, double fade, string expected)
    {
        var stretch = StretchModel.For(1920, 1080, 1366, 768);
        var end = $"x1 earned. ({tab})";
        var crop = Draw(Face.ShownName(name) + " " + end, White, fade, stretch);
        var fits = new LogSentenceReader(Face, stretch).FitNames(crop, OriginX, OriginY, Top, end, Candidates);

        Assert.Equal(expected, fits[0].Name);
        Assert.True(fits[0].Fit - fits[1].Fit >= Readers.PickupLogReader.MinNameMargin, $"{fits[0]} vs {fits[1]}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Scenery_alone_fits_no_sentence(bool stretched)
    {
        var stretch = stretched ? StretchModel.For(1920, 1080, 1366, 768) : null;
        var r = new LogSentenceReader(Face, stretch).Read(Draw(null, White, 1, stretch), OriginX, OriginY, Top);

        Assert.True(r is null || r.Fit < Readers.PickupLogReader.MinSentenceFit, $"{r?.Text} fit {r?.Fit:0.000}");
    }
}
