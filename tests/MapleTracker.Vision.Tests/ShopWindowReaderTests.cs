using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

public class ShopWindowReaderTests
{
    [Theory]
    [InlineData("LEAVE STORE", true)]
    [InlineData("Leave Store", true)]
    [InlineData("LEAVESTORE", true)]
    [InlineData("LEAVE ST0RE", true)]
    [InlineData("BUY ITEM", true)]
    [InlineData("BUY 1TEM", true)]
    [InlineData("SELL ITEM", false)]
    [InlineData("You have gained an item", false)]
    [InlineData("Store", false)]
    public void Knows_the_shop_buttons(string text, bool button) => Assert.Equal(button, ShopWindowReader.IsButton(text));
}
