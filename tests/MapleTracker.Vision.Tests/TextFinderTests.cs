using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Tests;

public class TextFinderTests
{
    [Fact]
    public void Tiles_cover_a_wide_area_within_the_size_limit()
    {
        // The bottom of a 1920×1080 window enlarged ×2 is too wide for Windows OCR (2600 px): 1300 px per tile.
        var area = PixelRect.FromEdges(0, 648, 1920, 1080);
        var tiles = TextFinder.Tiles(area, max: 1300, overlap: 300).ToList();

        Assert.Equal(2, tiles.Count);
        Assert.All(tiles, t => Assert.True(t.Width <= 1300 && t.Height <= 1300));
        Assert.Equal(0, tiles[0].X);
        Assert.Equal(1920, tiles[^1].Right);
        Assert.True(tiles[0].Right - tiles[1].X >= 300); // text on the seam is whole in one of them
    }

    [Fact]
    public void Small_area_is_one_tile()
    {
        var area = new PixelRect(10, 20, 800, 600);
        Assert.Equal([area], TextFinder.Tiles(area, max: 1300, overlap: 300));
    }
}
