using MapleTracker.Core.Settings;
using MapleTracker.Vision.Capture;
using Kind = MapleTracker.Vision.Capture.GameWindowLocator.MatchKind;

namespace MapleTracker.Vision.Tests;

public class GameWindowLocatorTests
{
    private static readonly GameWindowSettings Defaults = new();

    private static WindowInfo Win(int handle, string title, string process) => new(handle, title, "", process);

    private static readonly WindowInfo Editor = Win(1, "maplestory-classic-tracker - Visual Studio Code", "Code.exe");
    private static readonly WindowInfo Game = Win(2, "MapleStory", "MapleStory.exe");

    [Fact]
    public void TheGameProcessWinsOverAnEditorAboveIt()
    {
        // The editor is in front (first in Z-order) when the tracker is started from it.
        var picked = GameWindowLocator.Pick([Editor, Game], Defaults);
        Assert.Equal((Game, Kind.Process), picked);
    }

    [Fact]
    public void AClientWithAnotherProgramNameIsFoundByItsExactTitle()
    {
        var renamedClient = Win(3, "MapleStory", "Maple83.exe");
        Assert.Equal((renamedClient, Kind.Title), GameWindowLocator.Pick([Editor, renamedClient], Defaults));
    }

    [Fact]
    public void ATitleThatOnlyStartsLikeTheGameIsNotTheGame()
    {
        // Without the game running, the editor must not be taken for it.
        Assert.Null(GameWindowLocator.Pick([Editor], Defaults));
        Assert.Equal(Kind.None, GameWindowLocator.Rank(Win(4, "MapleStory (sample)", "FakeGame.exe"), Defaults));
        Assert.Equal(Kind.Title, GameWindowLocator.Rank(Win(4, " mapleSTORY ", "FakeGame.exe"), Defaults));
    }

    [Fact]
    public void BrowsersNeverMatch()
    {
        Assert.Equal(Kind.None, GameWindowLocator.Rank(Win(5, "MapleStory - Google Chrome", "chrome.exe"), Defaults));
    }
}
