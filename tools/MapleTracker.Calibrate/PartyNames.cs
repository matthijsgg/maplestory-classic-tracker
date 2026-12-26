using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;

/// <summary>
/// The calibrate tool's <c>party-names</c>: what <see cref="PartyNameReader"/> makes of the party panel in saved screenshots, to check
/// its assumptions (<see cref="PartyNameReader.Look"/>) against the real game. Only prints; the names go nowhere else.
/// <para>
/// Screenshots are raw ones of the window; the stretch is undone as the app would (<c>--window</c>, <c>--client</c> as for
/// <c>stretch</c>). For a diagnostics frame that the app already averaged down, give the window it came from: <c>--averaged-from 1920x1080</c>.
/// The panel is looked for in the left half of the picture, or in <c>--area</c> (drawn pixels).
/// </para>
/// </summary>
internal static class PartyNames
{
    private static readonly string[] WithValue = ["--zoom", "--area", "--averaged-from", "--window", "--client"];

    public static async Task<int> RunAsync(string[] args)
    {
        var files = args.Skip(1).Where((a, i) => !a.StartsWith("--") && !WithValue.Contains(args[i])).ToList();
        if (files.Count == 0)
        {
            Console.WriteLine("party-names <screenshot.png> [<another.png> ...] [--art] [--zoom <out.png>] [--area x,y,w,h] [--averaged-from WxH]");
            return 1;
        }
        Console.WriteLine("This shows players' names: keep the output (and --zoom pictures) on this PC.");
        var reader = new PartyNameReader();
        var seen = new List<(string Where, PartyNameReading Reading)>();
        for (var i = 0; i < files.Count; i++)
        {
            Console.WriteLine($"\n[{i + 1}] {Path.GetFileName(files[i])}");
            var shot = await Frame.LoadAsync(files[i]);
            Frame picture;
            GameView view;
            if (Numbers(args, "--averaged-from") is [var fromW, var fromH])
                (picture, view) = (shot, new GameView(new PixelRect(0, 0, fromW, fromH), shot.Width, shot.Height));
            else if (StretchCheck.Open(shot, args) is var (window, how)) (picture, view) = (StretchCheck.Picture(window, how), how);
            else return 1;

            var area = Numbers(args, "--area") is [var x, var y, var w, var h] ? new PixelRect(x, y, w, h)
                : new PixelRect(0, 0, picture.Width / 2, picture.Height * 2 / 3);
            area = area.ClampTo(picture.Width, picture.Height);
            var copy = picture.Crop(area);
            if (PartyPanelReader.Read(copy) is not { } panel)
            {
                Console.WriteLine($"No party panel found in {area}.");
                continue;
            }
            Console.WriteLine($"Panel: {panel}");
            var readings = reader.Read(copy, area.X, area.Y, panel, view);
            for (var row = 0; row < readings.Count; row++)
            {
                var r = readings[row];
                Console.WriteLine($"  row {row + 1} {(r.Lit ? "lit " : "grey")} HP {r.Row.Fill:P0}, bar at {r.Row.Bar.X + area.X},{r.Row.Bar.Y + area.Y}, " +
                                  $"name {(r.Fingerprint is null ? "looked for" : "found")} in {r.Area with { X = r.Area.X + area.X, Y = r.Area.Y + area.Y }}");
                if (r.Fingerprint is not { } print)
                {
                    Console.WriteLine($"      no fingerprint: {r.Why}");
                    continue;
                }
                // The first letter's place and the colours, which the reader's constants are about.
                var letters = PartyNameReader.Draw(print);
                Console.WriteLine($"      starts {r.Row.Bar.X - 1 - r.Area.X} columns before the bar, {r.Area.Y - r.Row.Bar.Y} rows below its top; " +
                                  $"letters {Colour(copy, r.Area, letters, '#')}, behind them {Colour(copy, r.Area, letters, '.')} (red green blue)");
                Console.WriteLine($"      text {r.Name ?? "(not certain)"}   fingerprint {print}");
                if (args.Contains("--art"))
                    foreach (var line in letters) Console.WriteLine($"      {line}");
                seen.Add(($"[{i + 1}] row {row + 1}", r));
            }
            if (Value(args, "--zoom") is { } zoom)
            {
                var path = files.Count == 1 ? zoom : Path.Combine(Path.GetDirectoryName(zoom) ?? "", $"{Path.GetFileNameWithoutExtension(zoom)}-{i + 1}.png");
                var bars = panel.Rows.Select(r => r.Bar).ToList();
                var rows = PixelRect.FromEdges(bars[0].X - 130, bars[0].Y - 12, bars[0].Right + 12, bars[^1].Bottom + 12).ClampTo(copy.Width, copy.Height);
                await ImageOps.ScaleNearest(copy.Crop(rows), 6).SavePngAsync(path);
                Console.WriteLine($"  rows, 6× enlarged: {path}");
            }
        }

        if (seen.Count > 1) Console.WriteLine("\nCompared:");
        for (var a = 0; a < seen.Count; a++)
        for (var b = a + 1; b < seen.Count; b++)
            Console.WriteLine($"  {seen[a].Where} and {seen[b].Where}: {PartyNameReader.Compare(seen[a].Reading.Fingerprint!, seen[b].Reading.Fingerprint!)}");
        return 0;
    }

    /// <summary>The average colour of the letters' pixels, or of those between them.</summary>
    private static string Colour(Frame f, PixelRect area, IReadOnlyList<string> letters, char which)
    {
        int n = 0, r = 0, g = 0, b = 0;
        for (var y = 0; y < letters.Count; y++)
        for (var x = 0; x < letters[y].Length; x++)
        {
            if (letters[y][x] != which || area.X + x >= f.Width || area.Y + y >= f.Height) continue;
            var p = f.Pixel(area.X + x, area.Y + y);
            (n, r, g, b) = (n + 1, r + p.R, g + p.G, b + p.B);
        }
        return n == 0 ? "-" : $"{r / n} {g / n} {b / n}";
    }

    private static string? Value(string[] args, string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();

    private static int[] Numbers(string[] args, string name) => Value(args, name)?.Split(',', 'x').Select(int.Parse).ToArray() ?? [];
}
