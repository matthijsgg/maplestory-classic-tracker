using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Glyphs;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;

/// <summary>
/// The calibrate tool's <c>character-synth</c>: pastes character sprites (PNG, feet at the middle, as maplestory.io's renderMode=FeetCenter
/// gives them) on map pictures at random places with a made-up name tag under them, optionally stretched as in the 1920×1080 mode and
/// averaged back, and cuts the character out as the app would. Keep the downloaded pictures out of the repo.
/// </summary>
internal static class CharacterSynth
{
    private const string Name = "Synthname";

    public static async Task<int> RunAsync(string[] args)
    {
        var folder = args[1];
        var stretched = args.Contains("--stretched");
        var places = int.TryParse(Option(args, "--places"), out var p) ? p : 8;
        var output = Option(args, "--out");
        var seed = int.TryParse(Option(args, "--seed"), out var s) ? s : 1;
        var maps = new List<Frame>();
        foreach (var file in Directory.EnumerateFiles(folder, "map*.png")) maps.Add(await Frame.LoadAsync(file));
        var sets = Directory.EnumerateFiles(folder, "*-*.png").GroupBy(f => Path.GetFileName(f).Split('-')[0]).ToList();
        var face = PickupTypeface.Embedded()!;
        foreach (var set in sets)
        {
            var stand = new List<Frame>();
            foreach (var file in set.Where(f => f.Contains("-stand1"))) stand.Add(await Frame.LoadAsync(file));
            var others = sets.Where(o => o.Key != set.Key).SelectMany(o => o).Select(f => Frame.LoadAsync(f).Result).ToList();
            var random = new Random(seed);
            var cutout = new CharacterCutout(averaged: stretched);
            int found = 0, missed = 0;
            for (var i = 0; i < places; i++)
            {
                var map = maps[random.Next(maps.Count)];
                var frame = map.Crop(new PixelRect(random.Next(Math.Max(1, map.Width - 1366)), random.Next(Math.Max(1, map.Height - 768)), 1366, 768));
                if (frame.Width != 1366 || frame.Height != 768) { i--; continue; }
                int fx = random.Next(300, 1000), fy = random.Next(220, 600);
                if (random.NextDouble() < 0.3) Paste(frame, others[random.Next(others.Count)], fx + random.Next(25, 45) * (random.Next(2) * 2 - 1), fy);
                Paste(frame, stand[random.Next(stand.Count)], fx, fy);
                Tag(frame, face, fx, fy + 6);
                // The status bar, with the name on it.
                Fill(frame, new PixelRect(0, 728, 1366, 40), (52, 46, 42), 1);
                var nameAt = DrawText(frame, face, Name, 370, 750);
                if (stretched) frame = GameView.ShrinkWindowFrame(Unstretch.Stretch(frame, 1920, 1080));
                var area = PixelRect.FromEdges(nameAt.X - 1, nameAt.Y - 1, nameAt.Right + 1, nameAt.Bottom + 1);
                var name = new StatusName(area, Luminance(frame, area));
                var tag = NameTagFinder.Find(frame, name, new PixelRect(0, 0, 1366, 720));
                if (tag is null) { missed++; continue; }
                found++;
                var copy = CharacterCutout.AreaAbove(tag);
                if (copy.ClampTo(1366, 768) == copy) cutout.Add(frame.Crop(copy));
            }
            var why = new List<string>();
            var picture = cutout.Solve(why.Add);
            Console.WriteLine($"{set.Key}{(stretched ? " (stretched)" : "")}: tag found {found}, missed {missed}; " +
                              (picture is null ? $"no picture ({string.Join("; ", why)})" : $"picture {picture.Picture.Width}x{picture.Picture.Height} from {picture.Places} places"));
            if (picture is not null && output is not null)
            {
                Directory.CreateDirectory(output);
                await picture.Picture.SavePngAsync(Path.GetFullPath(Path.Combine(output, $"{set.Key}{(stretched ? "-stretched" : "")}.png")), keepAlpha: true);
            }
        }
        return 0;
    }

    /// <summary>A sprite with its feet (the middle of the picture) at (x, y).</summary>
    private static void Paste(Frame f, Frame sprite, int x, int y)
    {
        int left = x - sprite.Width / 2, top = y - sprite.Height / 2;
        for (var yy = 0; yy < sprite.Height; yy++)
        for (var xx = 0; xx < sprite.Width; xx++)
        {
            var si = (yy * sprite.Width + xx) * 4;
            var a = sprite.Bgra[si + 3] / 255.0;
            if (a <= 0) continue;
            int px = left + xx, py = top + yy;
            if (px < 0 || py < 0 || px >= f.Width || py >= f.Height) continue;
            var di = (py * f.Width + px) * 4;
            for (var c = 0; c < 3; c++) f.Bgra[di + c] = (byte)Math.Round(f.Bgra[di + c] * (1 - a) + sprite.Bgra[si + c] * a);
        }
    }

    private static void Tag(Frame f, PickupTypeface face, int centre, int top)
    {
        var width = face.Ink(Name).Max(p => p.X) + 1;
        Fill(f, new PixelRect(centre - width / 2 - 3, top, width + 6, 15), (0, 0, 0), 0.55);
        DrawText(f, face, Name, centre - width / 2, top + 2);
    }

    private static PixelRect DrawText(Frame f, PickupTypeface face, string text, int x, int y)
    {
        var ink = face.Ink(text);
        foreach (var (px, py) in ink)
        {
            var i = ((y + py) * f.Width + x + px) * 4;
            f.Bgra[i] = f.Bgra[i + 1] = f.Bgra[i + 2] = 255;
        }
        return PixelRect.FromEdges(x + ink.Min(p => p.X), y + ink.Min(p => p.Y), x + ink.Max(p => p.X) + 1, y + ink.Max(p => p.Y) + 1);
    }

    private static void Fill(Frame f, PixelRect r, (byte R, byte G, byte B) colour, double alpha)
    {
        r = r.ClampTo(f.Width, f.Height);
        for (var y = r.Y; y < r.Bottom; y++)
        for (var x = r.X; x < r.Right; x++)
        {
            var i = (y * f.Width + x) * 4;
            f.Bgra[i] = (byte)(f.Bgra[i] * (1 - alpha) + colour.B * alpha);
            f.Bgra[i + 1] = (byte)(f.Bgra[i + 1] * (1 - alpha) + colour.G * alpha);
            f.Bgra[i + 2] = (byte)(f.Bgra[i + 2] * (1 - alpha) + colour.R * alpha);
        }
    }

    private static float[] Luminance(Frame f, PixelRect r)
    {
        var result = new float[r.Width * r.Height];
        for (var y = 0; y < r.Height; y++)
        for (var x = 0; x < r.Width; x++)
        {
            var (b, g, rr) = f.Pixel(r.X + x, r.Y + y);
            result[y * r.Width + x] = (float)(0.299 * rr + 0.587 * g + 0.114 * b);
        }
        return result;
    }

    private static string? Option(string[] args, string name) =>
        Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
