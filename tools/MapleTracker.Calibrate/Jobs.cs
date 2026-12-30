using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

/// <summary>
/// The calibrate tool's <c>jobs</c>: reads the job in the status bar of each frame, as the tracker does (<see cref="JobReader"/>), and
/// prints one line per frame: the job's key or "null" and why, and what the OCR read on the job's line (only that line: the name under it
/// is never read). Then the count per result. Frames are as the tracker saves them (diag-frames), or raw screenshots of the game window.
/// </summary>
internal static class Jobs
{
    public static async Task<int> RunAsync(string[] args, TextFinder finder)
    {
        var files = args.Skip(1).TakeWhile(a => !a.StartsWith("--")).SelectMany(Expand).Distinct().Order(StringComparer.Ordinal).ToList();
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            string result, text = "";
            try
            {
                var frame = StretchCheck.AsRead(await Frame.LoadAsync(file));
                var layout = await StatusBarReader.FindAsync(finder, frame, await finder.ReadAsync(frame));
                if (layout is null) result = "null (no status bar)";
                else
                {
                    var reading = await JobReader.ReadAsync(finder, frame, layout);
                    result = reading.Key ?? $"null ({Short(reading.Why)})";
                    text = reading.Text;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                result = $"null (unreadable file: {ex.GetType().Name})";
            }
            counts[result] = counts.GetValueOrDefault(result) + 1;
            Console.WriteLine($"{Path.GetFileName(file)}\t{result}\t{(text.Length > 0 ? $"\"{text}\"" : "")}");
        }
        Console.WriteLine();
        Console.WriteLine($"{files.Count} frames");
        foreach (var (result, n) in counts.OrderByDescending(c => c.Value)) Console.WriteLine($"{n,5}  {result}");
        return 0;
    }

    /// <summary>The reason without places ("2 lines in (x, y, w, h)" → "2 lines"), so that counts group.</summary>
    private static string Short(string? why) => why is null ? "" : why.Split(" in ", 2)[0].Split(':', 2)[0];

    private static IEnumerable<string> Expand(string pattern)
    {
        if (Directory.Exists(pattern)) return Directory.EnumerateFiles(pattern, "*.png");
        var dir = Path.GetDirectoryName(pattern) is { Length: > 0 } d ? d : ".";
        var name = Path.GetFileName(pattern);
        return name.Contains('*') || name.Contains('?') ? Directory.EnumerateFiles(dir, name) : [pattern];
    }
}
