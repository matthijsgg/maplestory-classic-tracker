namespace MapleTracker.Aggregate;

/// <summary>Medians, percentiles, rounding and the Poisson tail the aggregator needs.</summary>
public static class Stats
{
    /// <summary>The p-th quantile (0–1) of the values, linear between neighbours (Excel's PERCENTILE.INC).</summary>
    public static double Quantile(IReadOnlyList<double> values, double p)
    {
        if (values.Count == 0) throw new ArgumentException("No values", nameof(values));
        var sorted = values.Order().ToArray();
        var at = p * (sorted.Length - 1);
        var lo = (int)Math.Floor(at);
        var hi = Math.Min(lo + 1, sorted.Length - 1);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (at - lo);
    }

    public static double Median(IReadOnlyList<double> values) => Quantile(values, 0.5);

    /// <summary>Rounded to <paramref name="figures"/> significant figures (152,345 → 152,000 for 3).</summary>
    public static double Sig(double x, int figures)
    {
        if (x == 0 || double.IsNaN(x) || double.IsInfinity(x)) return x;
        var e = (int)Math.Floor(Math.Log10(Math.Abs(x)));
        var decimals = figures - 1 - e;
        if (decimals > 0) return Round(x, Math.Min(decimals, 15));
        var p = Math.Pow(10, -decimals);
        return Math.Round(x / p, MidpointRounding.AwayFromZero) * p;
    }

    /// <summary>Rounded through decimal, so 2.25 gives exactly the double nearest 2.3.</summary>
    public static double Round(double x, int decimals) =>
        Math.Abs(x) < 7.9e27 ? (double)Math.Round((decimal)x, decimals, MidpointRounding.AwayFromZero) : x;

    /// <summary>P(X ≥ k) for X ~ Poisson(λ).</summary>
    public static double PoissonAtLeast(long k, double lambda)
    {
        if (k <= 0) return 1;
        if (lambda <= 0) return 0;
        if (k <= lambda)
        {
            // 1 − P(X ≤ k − 1), the lower part being the smaller sum here.
            var below = 0.0;
            for (var j = 0L; j < k; j++) below += Math.Exp(LogPmf(j, lambda));
            return Math.Max(0, 1 - below);
        }
        var sum = 0.0;
        for (var j = k; ; j++)
        {
            var t = Math.Exp(LogPmf(j, lambda));
            sum += t;
            if (t < 1e-17 * Math.Max(sum, 1e-300) || j > k + 100000) break;
        }
        return Math.Min(1, sum);
    }

    private static double LogPmf(long k, double lambda) => k * Math.Log(lambda) - lambda - LogGamma(k + 1);

    /// <summary>ln Γ(x), Lanczos (g = 7, n = 9).</summary>
    public static double LogGamma(double x)
    {
        if (x < 0.5) return Math.Log(Math.PI / Math.Sin(Math.PI * x)) - LogGamma(1 - x);
        x -= 1;
        var a = G[0];
        var t = x + 7.5;
        for (var i = 1; i < 9; i++) a += G[i] / (x + i);
        return 0.5 * Math.Log(2 * Math.PI) + (x + 0.5) * Math.Log(t) - t + Math.Log(a);
    }

    private static readonly double[] G =
    [
        0.99999999999980993, 676.5203681218851, -1259.1392167224028, 771.32342877765313, -176.61502916214059,
        12.507343278686905, -0.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7,
    ];
}
