using System.Globalization;
using MapleTracker.Vision.Diagnostics;

/// <summary>
/// "looks &lt;recording folder&gt;": whether a recording kept the looks between reads (<see cref="PickupLook"/>) and
/// how closely they follow each other: how many, how many a second, the longest gaps, and the size on disk. A line
/// stays on screen for about 5 seconds, so gaps much shorter than that see every message come in.
/// </summary>
internal static class Looks
{
    public static int Run(string[] args)
    {
        var dir = args[1];
        var looks = PickupRecorder.LoadLooks(dir);
        if (looks.Count == 0)
        {
            Console.WriteLine($"no {PickupRecorder.LooksFile} in {dir}: recorded before looks were kept");
            return 1;
        }
        var span = (looks[^1].At - looks[0].At).TotalSeconds;
        var gaps = looks.Zip(looks.Skip(1), (a, b) => (From: a, Gap: (b.At - a.At).TotalSeconds)).ToList();
        var sorted = gaps.Select(g => g.Gap).Order().ToList();
        double Pct(double p) => sorted.Count == 0 ? 0 : sorted[(int)Math.Min(sorted.Count - 1, p * sorted.Count)];
        var reads = looks.Count(l => l.Read is not null);
        var missing = looks.Count(l => !File.Exists(Path.Combine(dir, l.Image)));
        var bytes = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        var c = CultureInfo.InvariantCulture;
        Console.WriteLine(string.Format(c, "{0} looks ({1} read) over {2:0.0} s: {3:0.0} a second", looks.Count, reads, span,
            span > 0 ? (looks.Count - 1) / span : 0));
        Console.WriteLine(string.Format(c, "gap between looks: median {0:0.000} s, 99th percentile {1:0.000} s, longest {2:0.000} s",
            Pct(0.5), Pct(0.99), sorted.Count > 0 ? sorted[^1] : 0));
        foreach (var g in gaps.Where(g => g.Gap > 0.5).OrderByDescending(g => g.Gap).Take(5))
            Console.WriteLine(string.Format(c, "  {0:0.000} s gap after look {1} ({2:HH:mm:ss.f})", g.Gap, g.From.Index, g.From.At));
        if (missing > 0) Console.WriteLine($"{missing} looks have no image");
        Console.WriteLine(string.Format(c, "{0:0.0} MB on disk", bytes / 1e6));
        return 0;
    }
}
