using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;
using MapleTracker.Vision.Readers;

/// <summary>
/// The calibrate tool's <c>character</c>: finds the name in the status bar and the name tag in each frame, and cuts the character out of all
/// of them together. Frames are as the tracker saves them (diag-frames), or raw screenshots of the game window. THE OUTPUT SHOWS THE
/// CHARACTER (and with --sheet, its name): keep it on this PC.
/// </summary>
internal static class Characters
{
    public static async Task<int> RunAsync(string[] args, TextFinder finder)
    {
        var files = args.Skip(1).TakeWhile(a => !a.StartsWith("--")).SelectMany(Expand).Order(StringComparer.Ordinal).ToList();
        var output = Option(args, "--out");
        var sheet = Option(args, "--sheet");
        var cutouts = new Dictionary<string, CharacterCutout>();
        var crops = new List<Frame>();
        foreach (var file in files)
        {
            var frame = StretchCheck.AsRead(await Frame.LoadAsync(file));
            var layout = await StatusBarReader.FindAsync(finder, frame, await finder.ReadAsync(frame));
            var label = Path.GetFileNameWithoutExtension(file);
            var why = new List<string>();
            if (layout is null || CharacterNameReader.Read(frame, layout, why.Add) is not { } name)
            {
                Console.WriteLine($"{label}: no name in the status bar ({(layout is null ? "no status bar" : string.Join("; ", why))})");
                continue;
            }
            var scene = PixelRect.FromEdges(0, 0, frame.Width, layout.Bounds.Y);
            var tag = NameTagFinder.Find(frame, name, scene, why.Add);
            var key = cutouts.Keys.FirstOrDefault(k => StatusName.Same(k, name.Fingerprint)) ?? name.Fingerprint;
            var cutout = cutouts.TryGetValue(key, out var c) ? c : cutouts[key] = new CharacterCutout(averaged: args.Contains("--averaged"));
            var area = tag is null ? default : CharacterCutout.AreaAbove(tag);
            var added = tag is not null && area.ClampTo(frame.Width, frame.Height) == area && cutout.Add(frame.Crop(area));
            if (added) crops.Add(frame.Crop(PixelRect.FromEdges(area.X, area.Y, area.Right, tag!.Text.Bottom + 2)));
            Console.WriteLine($"{label}: name {name.Width}x{name.Height} (character {cutouts.Keys.ToList().IndexOf(key) + 1}), " +
                              (tag is null ? $"no tag ({string.Join("; ", why)})" : $"tag {tag.Score:0.000} at {tag.Text.X},{tag.Text.Y}{(added ? "" : ", too near the edge")}"));
        }

        var n = 0;
        foreach (var (_, cutout) in cutouts)
        {
            n++;
            var reasons = new List<string>();
            var picture = cutout.Solve(reasons.Add);
            Console.WriteLine($"character {n}: {cutout.Count} copies, " + (picture is null ? $"no picture ({string.Join("; ", reasons)})" : $"picture {picture.Picture.Width}x{picture.Picture.Height} from {picture.Places} places"));
            if (picture is not null && output is not null)
            {
                Directory.CreateDirectory(output);
                var path = Path.Combine(output, $"character-{n}.png");
                await picture.Picture.SavePngAsync(Path.GetFullPath(path), keepAlpha: true);
                Console.WriteLine($"  saved {path}");
            }
        }
        if (sheet is not null && crops.Count > 0)
        {
            const int columns = 10;
            int w = crops.Max(c => c.Width), h = crops.Max(c => c.Height);
            var rows = (crops.Count + columns - 1) / columns;
            var data = new byte[columns * w * rows * h * 4];
            for (var i = 0; i < crops.Count; i++)
            for (var y = 0; y < crops[i].Height; y++)
                Buffer.BlockCopy(crops[i].Bgra, y * crops[i].Width * 4, data, (((i / columns) * h + y) * columns * w + (i % columns) * w) * 4, crops[i].Width * 4);
            await new Frame(columns * w, rows * h, data).SavePngAsync(Path.GetFullPath(sheet));
            Console.WriteLine($"sheet: {sheet} ({crops.Count} copies)");
        }
        return 0;
    }

    private static string? Option(string[] args, string name) =>
        Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

    private static IEnumerable<string> Expand(string pattern)
    {
        var dir = Path.GetDirectoryName(pattern) is { Length: > 0 } d ? d : ".";
        var name = Path.GetFileName(pattern);
        return name.Contains('*') || name.Contains('?') ? Directory.EnumerateFiles(dir, name) : [pattern];
    }
}
