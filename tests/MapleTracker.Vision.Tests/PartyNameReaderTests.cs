using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;
using Xunit.Abstractions;
using static MapleTracker.Vision.Tests.PartyPanelPainter;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// Recognising party members by their name's picture (docs/PARTY-STATS-PLAN.md, P3), on drawn panels with invented names. How the real
/// panel looks is only known from descriptions, so these show that the method works, not that the look is right.
/// </summary>
public class PartyNameReaderTests(ITestOutputHelper output)
{
    private static readonly PixelRect Area = new(0, 0, 320, 230);
    private readonly PartyNameReader _reader = new();

    /// <summary>A panel over made-up scenery, captured as the tracker does; the readings, or null when the bars weren't found.</summary>
    private IReadOnlyList<PartyNameReading>? Look(int seed, Style style, Window window, int x, int y, params Member[] members)
    {
        var picture = new Frame(1366, 768, new byte[1366 * 768 * 4]);
        var map = Scenery(Area.Width + 30, Area.Height + 30, seed);
        for (var row = 0; row < map.Height; row++)
            Buffer.BlockCopy(map.Bgra, row * map.Width * 4, picture.Bgra, row * picture.Width * 4, map.Width * 4);
        Draw(picture, x, y, style, members);
        return ReadNames(picture, window);
    }

    private IReadOnlyList<PartyNameReading>? ReadNames(Frame picture, Window window)
    {
        var (copy, view) = PartyPanelPainter.Capture(picture, Area, window);
        return PartyPanelReader.Read(copy) is { } panel ? _reader.Read(copy, Area.X, Area.Y, panel, view) : null;
    }

    /// <summary>
    /// A name's fingerprint over plain ground, in the row under your own. (Your row shows where names start. A lone row with a wide name
    /// and a grey bullet gives nothing: the bullet could be its first letter. But only you can be a lone row, and you are never grey.)
    /// </summary>
    private string Print(string name, Window window = Window.Native, Icon icon = Icon.Member, bool lit = true)
    {
        var picture = new Frame(1366, 768, new byte[1366 * 768 * 4]);
        for (var i = 0; i < picture.Bgra.Length; i++) picture.Bgra[i] = 150;
        Draw(picture, 12, 40, BlackOnGrey, new Member("Owner", Icon: Icon.Leader), new Member(name, lit, icon));
        return Assert.IsType<string>(ReadNames(picture, window)![1].Fingerprint);
    }

    [Fact]
    public void The_drawn_window_is_stretched_as_the_game_does()
    {
        var picture = Scenery(1366, 768, 4);
        var part = new PixelRect(300, 200, 150, 90);
        var whole = Unstretch.Stretch(picture, 1920, 1080).Crop(part);
        var drawn = PartyPanelPainter.Stretch(picture, part, 1920, 1080, bicubic: false);
        Assert.All(whole.Bgra.Zip(drawn.Bgra), p => Assert.InRange(p.First - p.Second, -1, 1));
    }

    [Fact]
    public void Gives_a_fingerprint_the_text_and_who_is_away()
    {
        var rows = Look(3, BlackOnGrey, Window.Native, 12, 60, new Member("Brambo", Icon: Icon.Leader), new Member("Mosstoad", Lit: false), new Member("Bolt9"))!;
        Assert.Equal([true, false, true], rows.Select(r => r.Lit));
        Assert.Equal(["Brambo", "Mosstoad", null], rows.Select(r => r.Name)); // an l could be an I
        Assert.All(rows, r => Assert.StartsWith("pn1:d:", r.Fingerprint));
        Assert.DoesNotContain("Brambo", rows[0].ToString());
        Assert.DoesNotContain(rows[0].Fingerprint!, rows[0].ToString());
    }

    [Theory]
    [InlineData(Window.Native, Window.Native)]
    [InlineData(Window.Solved, Window.Solved)]
    [InlineData(Window.Solved, Window.Native)]
    [InlineData(Window.Averaged, Window.Averaged)]
    [InlineData(Window.Averaged, Window.Native)]
    [InlineData(Window.AveragedBicubic, Window.AveragedBicubic)]
    public void The_star_the_colour_and_the_hp_change_nothing(Window one, Window other)
    {
        foreach (var name in new[] { "Hexo", "Quennoth", "WWMMQQWWMMQQ", "x1o0sz" })
        {
            var known = Print(name, one, Icon.Leader);
            foreach (var icon in Enum.GetValues<Icon>())
            foreach (var lit in new[] { true, false })
                Assert.Equal(PartyNameMatch.Same, PartyNameReader.Compare(known, Print(name, other, icon, lit)));
        }
    }

    [Fact]
    public void A_wider_name_in_the_party_moves_the_others_but_changes_nothing()
    {
        var alone = Look(1, BlackOnGrey, Window.Solved, 12, 60, new Member("Tomba"), new Member("Vexy"))!;
        var with = Look(6, BlackOnGrey, Window.Solved, 12, 60, new Member("Tomba"), new Member("Vexy"), new Member("Mushwarden99"))!;
        Assert.NotEqual(alone[0].Row.Bar.X, with[0].Row.Bar.X);
        for (var i = 0; i < 2; i++)
            Assert.Equal(PartyNameMatch.Same, PartyNameReader.Compare(alone[i].Fingerprint!, with[i].Fingerprint!));
    }

    public static TheoryData<string, string, bool> Near => new()
    {
        // Different, or (false) too close to be sure.
        { "Bobo", "B0bo", true }, { "Aria", "Ariana", true }, { "Mossy", "mossy", true }, { "Zevon", "Zevoz", true }, { "Vexy", "VeXy", true },
        { "Snowcapper12", "Snowcapper13", true }, { "Tomba", "Tombe", true },
        { "Aria", "Arla", false }, { "Hanna", "Hannh", false }, { "Oxbow", "Cxbow", false }, { "honk", "nonk", false },
    };

    [Theory]
    [MemberData(nameof(Near))]
    public void A_name_that_is_nearly_the_same_is_never_the_same(string one, string other, bool sure)
    {
        foreach (var window in new[] { Window.Native, Window.Solved, Window.Averaged })
        foreach (var also in new[] { Window.Native, Window.Averaged })
        {
            var match = PartyNameReader.Compare(Print(one, window), Print(other, also));
            Assert.NotEqual(PartyNameMatch.Same, match);
            if (sure) Assert.Equal(PartyNameMatch.Different, match);
        }
    }

    [Fact]
    public void Two_rows_that_look_the_same_say_nothing()
    {
        // I and l are the same bar in this font: "Ivy" and "lvy" can't be told apart.
        var rows = Look(3, BlackOnGrey, Window.Native, 12, 60, new Member("Ivy77"), new Member("lvy77"), new Member("Tomba"))!;
        Assert.Equal([null, null, "Tomba"], rows.Select(r => r.Name));
        Assert.Equal([true, true, false], rows.Select(r => r.Fingerprint is null));
    }

    [Fact]
    public void Another_version_or_a_broken_fingerprint_is_unsure()
    {
        var print = Print("Tomba");
        foreach (var other in new[] { "", "pn2" + print[3..], print[..^4], "pn1:d:5000x9:AAAA", "pn1:x" + print[5..], "Tomba" })
            Assert.Equal(PartyNameMatch.Unsure, PartyNameReader.Compare(print, other));
        Assert.Equal(PartyNameMatch.Same, PartyNameReader.Compare(print, print));
    }

    [Fact]
    public void A_name_covered_on_its_left_or_in_the_middle_gives_nothing()
    {
        foreach (var (from, to) in new[] { (20, 30), (38, 46) })
        {
            var picture = Scenery(1366, 768, 2);
            Draw(picture, 12, 60, BlackOnGrey, new Member("Snapdragon"), new Member("Tomba"));
            for (var y = 62; y < 81; y++)
            for (var x = from; x < to; x++) Blend(picture, 12 + x, y, 200, 200, 200, 1);
            var rows = ReadNames(picture, Window.Native)!;
            Assert.Null(rows[0].Fingerprint);
        }
    }

    [Fact]
    public void Scenery_of_the_letters_colour_against_them_gives_nothing()
    {
        // White letters over a cloud: only what is certain counts.
        var picture = Scenery(1366, 768, 0);
        Draw(picture, 12, 60, WhiteOnMap with { Shadow = false }, new Member("Tomba"));
        for (var x = 40; x < 50; x++)
        for (var y = 60; y < 80; y++) Blend(picture, 12 + x, y, 235, 238, 240, 0.9);
        Draw(picture, 12, 60, WhiteOnMap with { Shadow = false }, new Member("Tomba"));
        Assert.Null(Assert.Single(ReadNames(picture, Window.Native)!).Fingerprint);
    }

    /// <summary>
    /// Many parties of names that differ in one letter, over ever new scenery, in every window: no two different names may ever count as
    /// the same. How often a name is read depends on the look, which is only assumed; those numbers are written out.
    /// </summary>
    [Fact]
    public void Never_takes_one_name_for_another()
    {
        const string letters = "ABCDEFGHJKLMNOPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz0123456789"; // without I and l
        foreach (var (what, style) in new[] { ("black on a grey panel", BlackOnGrey), ("white on the map", WhiteOnMap) })
        {
            int rows = 0, read = 0, same = 0, missed = 0;
            for (var party = 0; party < 12; party++)
            {
                var rng = new Random(party);
                var first = string.Concat(Enumerable.Range(0, rng.Next(4, 14)).Select(_ => letters[rng.Next(letters.Length)]));
                var near = first.ToCharArray();
                var at = rng.Next(near.Length);
                near[at] = letters[(letters.IndexOf(near[at]) + rng.Next(1, letters.Length)) % letters.Length];
                string[] names = [first, new string(near), first[..^1] + "zz"];
                var prints = new List<(int Name, bool Averaged, string Print)>();
                for (var look = 0; look < 8; look++)
                {
                    var window = (Window)(look % 4);
                    var seen = Look(party * 100 + look, style, window, 5 + party, 40 + party,
                        names.Select((n, i) => new Member(n, look % 3 != i, i == look % 3 ? Icon.Leader : Icon.Member, rng.NextDouble())).ToArray());
                    if (seen is null || seen.Count != names.Length) continue;
                    for (var i = 0; i < names.Length; i++)
                    {
                        rows++;
                        if (seen[i].Name is { } text) Assert.Equal(names[i], text);
                        if (seen[i].Fingerprint is not { } print) continue;
                        read++;
                        prints.Add((i, window >= Window.Averaged, print));
                    }
                }
                foreach (var a in prints)
                foreach (var b in prints)
                {
                    var match = PartyNameReader.Compare(a.Print, b.Print);
                    if (a.Name != b.Name) Assert.NotEqual(PartyNameMatch.Same, match);
                    else
                    {
                        Assert.NotEqual(PartyNameMatch.Different, match);
                        if (match == PartyNameMatch.Same) same++;
                        else missed++;
                    }
                }
            }
            output.WriteLine($"{what}: {read} of {rows} names read; same name {same} times recognised, {missed} times unsure");
            if (style == BlackOnGrey) Assert.True(read > rows * 0.9, $"{read} of {rows}");
        }
    }
}
