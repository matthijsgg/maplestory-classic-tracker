using MapleTracker.Core.Streaming;

namespace MapleTracker.Core.Tests;

public class StreamFilesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mt-stream-" + Guid.NewGuid().ToString("N"));

    private static readonly StreamLine[] Lines =
    [
        new("exp", "EXP", "1.24M/h · Lv 42m", "#f2a33a"),
        new("map", "Map", "Ant Tunnel <I> \"&\"", "#5aa0e6"),
    ];

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Writes_the_text_the_data_and_the_page()
    {
        var files = new StreamFiles(_folder);
        files.Write(Lines, new DateTimeOffset(2026, 12, 9, 20, 0, 0, TimeSpan.Zero));

        var text = File.ReadAllLines(Path.Combine(_folder, StreamFiles.TextFile));
        Assert.Equal(["EXP  1.24M/h · Lv 42m", "Map  Ant Tunnel <I> \"&\""], text);
        var data = File.ReadAllText(Path.Combine(_folder, StreamFiles.DataFile));
        Assert.StartsWith(StreamFiles.Callback + "({", data);
        Assert.Contains("\"at\":1796846400000", data);
        // Map names go in as JSON strings, never as markup.
        Assert.DoesNotContain("<I>", data);
        Assert.Contains(StreamFiles.Callback, File.ReadAllText(Path.Combine(_folder, StreamFiles.PageFile)));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void The_page_shows_text_as_text()
    {
        var page = StreamFiles.Page();
        Assert.Contains("textContent", page);
        Assert.DoesNotContain("innerHTML", page);
        Assert.Contains(StreamFiles.DataFile, page);
    }
}
