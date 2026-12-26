using MapleTracker.Core.Party;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Tracking;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;
using static MapleTracker.Vision.Tests.PartyPanelPainter;

namespace MapleTracker.Vision.Tests;

/// <summary>From a drawn party panel to who is there and their level: the reader (P3) and the roster (P2) as the engine joins them.</summary>
public class PartyFromPictureTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly PixelRect Area = new(0, 0, 320, 230);
    private readonly Clock _clock = new();
    private readonly PartyNameReader _reader = new();
    private int _seed;

    private PartyPresence Look(PartyRoster roster, Window window, params Member[] members)
    {
        _clock.Now += TimeSpan.FromSeconds(1);
        var picture = new Frame(1366, 768, new byte[1366 * 768 * 4]);
        var map = Scenery(350, 260, ++_seed);
        for (var row = 0; row < map.Height; row++)
            Buffer.BlockCopy(map.Bgra, row * map.Width * 4, picture.Bgra, row * picture.Width * 4, map.Width * 4);
        Draw(picture, 12, 60, BlackOnGrey, members);
        var (copy, view) = PartyPanelPainter.Capture(picture, Area, window);
        var panel = PartyPanelReader.Read(copy);
        Assert.NotNull(panel);
        return roster.Resolve(_reader.Read(copy, Area.X, Area.Y, panel, view).Select(n => new PartyRow(n.Fingerprint, n.Lit, n.Name)).ToList());
    }

    [Theory]
    [InlineData(Window.Native, Window.Solved)]
    [InlineData(Window.Averaged, Window.Solved)] // the first seconds after a start at 1920×1080, then the rest
    public void A_level_typed_once_is_found_again_in_another_window_order_and_place(Window first, Window later)
    {
        var roster = new PartyRoster(PartyNameReader.Match, _clock);
        for (var i = 0; i < 20; i++) Look(roster, first, new Member("Brambo", Icon: Icon.Leader), new Member("Mosstoad"));
        Assert.Equal(2, roster.Members.Count);
        var toad = roster.Members.Single(m => m.Name == "Mosstoad");
        roster.SetYou(roster.Members.Single(m => m.Name == "Brambo").Id, true);
        roster.SetLevel(toad.Id, 33);

        var seen = Enumerable.Range(0, 20).Select(_ => Look(roster, later, new Member("Mosstoad", Lit: false, Icon: Icon.Leader), new Member("Brambo")))
            .Select(p => Assert.Single(p.Others)).ToList();
        Assert.All(seen, o => Assert.True(o.Id is null || o == new PartyMemberState(toad.Id, false, 33))); // unread now and then, never another
        Assert.True(seen.Count(o => o.Id is not null) >= 15);
        Assert.Equal(2, roster.Members.Count);
    }

    [Fact]
    public void The_session_gets_stretches_with_the_level_from_the_picture()
    {
        var level = new CharacterLevel(new CharacterSettings(), _clock);
        level.Set(40);
        var session = new TrackerSession(new PriceBook(), time: _clock, level: level);
        var roster = new PartyRoster(PartyNameReader.Match, _clock);
        Member[] party = [new("Brambo", Icon: Icon.Leader), new("Mosstoad")];
        for (var i = 0; i < 15; i++) Look(roster, Window.Solved, party);
        roster.SetYou(roster.Members.Single(m => m.Name == "Brambo").Id, true);
        roster.SetLevel(roster.Members.Single(m => m.Name == "Mosstoad").Id, 38);

        var p = Look(roster, Window.Solved, party);
        session.FeedPartyPanel(p.Members, p.Lit, p.Others);
        var state = Assert.Single(p.Others);
        Assert.Equal((true, 38), (state.Lit, state.Level));
        Assert.Empty(session.PartyStretches()); // no kills yet, and nothing breaks
        Assert.DoesNotContain("Mosstoad", state.ToString());
    }

    [Fact]
    public void The_comparison_keeps_its_meaning()
    {
        Assert.Equal(FingerprintMatch.Unsure, PartyNameReader.Match("pn0:x", "pn0:x")); // another version: can't tell
        Assert.Equal(PartyNameMatch.Unsure, PartyNameReader.Compare("", ""));
    }
}
