using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace MapleTracker.Vision.Imaging;

/// <summary>
/// Undoes the game's stretch. Measured on 1920×1080 and 1920×1200 windows, and on a 5120×2880 full screen: the game fills
/// its window from a picture 768 lines high with plain bilinear filtering. Window pixel j samples that picture at
/// (j + 0.5) × drawn ÷ window − 0.5, clamped at the edges, so it mixes two neighbouring drawn pixels in known parts. There
/// are more window pixels than drawn ones, so least squares gives the drawn ones back, along each axis on its own. Every
/// window pixel ties only two neighbours together, which makes the normal equations tridiagonal (Thomas algorithm).
/// <para>
/// This is only right when the picture really was stretched that way; <see cref="Measure"/> says how well it fits.
/// </para>
/// </summary>
public static class Unstretch
{
    /// <summary>
    /// Drawn rows and columns solved beyond an area's edges and then cut off. What lies outside the copy pulls on the solution
    /// less with every pixel, so the part that is kept matches the same part of the whole.
    /// </summary>
    public const int Guard = 16;

    /// <summary>
    /// Below this stretch the equations hardly outnumber the unknowns: everything seems to fit, and the solution amplifies
    /// the window's rounding.
    /// </summary>
    public const double MinScale = 1.1;

    /// <summary>Whether a picture of this size, stretched to this window, can be solved back.</summary>
    public static bool CanSolve(int windowWidth, int windowHeight, int drawnWidth, int drawnHeight) =>
        drawnWidth > 1 && drawnHeight > 1 && windowWidth >= drawnWidth * MinScale && windowHeight >= drawnHeight * MinScale;

    /// <summary>The window pixels needed to recover <paramref name="area"/> (drawn coordinates).</summary>
    public static PixelRect Source(PixelRect area, int windowWidth, int windowHeight, int drawnWidth, int drawnHeight)
    {
        var x = new Axis(windowWidth, drawnWidth, area.X, area.Right, Guard);
        var y = new Axis(windowHeight, drawnHeight, area.Y, area.Bottom, Guard);
        return new PixelRect(x.First, y.First, x.Count, y.Count);
    }

    /// <summary>
    /// The drawn pixels of <paramref name="area"/>, from <paramref name="copy"/>: the window pixels of
    /// <see cref="Source"/> for that area.
    /// </summary>
    public static Frame Recover(Frame copy, PixelRect area, int windowWidth, int windowHeight, int drawnWidth, int drawnHeight)
    {
        var cols = new Axis(windowWidth, drawnWidth, area.X, area.Right, Guard);
        var rows = new Axis(windowHeight, drawnHeight, area.Y, area.Bottom, Guard);
        if (copy.Width != cols.Count || copy.Height != rows.Count)
            throw new ArgumentException($"The copy is {copy.Width}x{copy.Height}, not {cols.Count}x{rows.Count}.", nameof(copy));

        var data = new byte[area.Width * area.Height * 4];
        var stride = copy.Width * 4;
        var solved = ArrayPool<float>.Shared.Rent(area.Height * stride);
        try
        {
            SolveRows(copy, rows, area, solved);
            SolveColumns(solved, stride, cols, area, data);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(solved);
        }
        return new Frame(area.Width, area.Height, data);
    }

    /// <summary>The whole drawn picture behind a copy of the whole window.</summary>
    public static Frame Recover(Frame window, int drawnWidth, int drawnHeight) =>
        Recover(window, new PixelRect(0, 0, drawnWidth, drawnHeight), window.Width, window.Height, drawnWidth, drawnHeight);

    /// <summary>Along the vertical axis: the drawn rows of the area, still as wide as the window copy.</summary>
    private static void SolveRows(Frame copy, Axis axis, PixelRect area, float[] result)
    {
        const int band = 64 * 4; // window columns solved together, so that their rows stay in the processor's cache
        var stride = copy.Width * 4;
        var skip = area.Y - axis.From;
        var work = ArrayPool<float>.Shared.Rent(axis.Unknowns * band);
        Span<float> line = stackalloc float[band];
        try
        {
            for (var start = 0; start < stride; start += band)
            {
                var n = Math.Min(band, stride - start);
                Array.Clear(work, 0, axis.Unknowns * band);
                Span<float> Row(int k) => work.AsSpan(k * band, n);

                for (var j = 0; j < axis.Count; j++)
                {
                    ToFloats(copy.Bgra.AsSpan(j * stride + start, n), line);
                    var (lo, hi, a, b) = axis.Taps[j];
                    AddScaled(Row(lo), line[..n], a, 1);
                    AddScaled(Row(hi), line[..n], b, 1);
                }
                AddScaled(Row(0), Row(0), 0, axis.Inverse[0]);
                for (var k = 1; k < axis.Unknowns; k++) AddScaled(Row(k), Row(k - 1), -axis.Off[k - 1], axis.Inverse[k]);
                for (var k = axis.Unknowns - 2; k >= skip; k--) AddScaled(Row(k), Row(k + 1), -axis.Next[k], 1);
                for (var j = 0; j < area.Height; j++) Row(skip + j).CopyTo(result.AsSpan(j * stride + start, n));
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(work);
        }
    }

    /// <summary>
    /// Along the horizontal axis: each solved row down to the area's columns, as pixels. Every step waits on the one before,
    /// so two rows are solved side by side.
    /// </summary>
    private static void SolveColumns(float[] rows, int stride, Axis axis, PixelRect area, byte[] result)
    {
        var skip = area.X - axis.From;
        var x = new Vector256<float>[axis.Unknowns];
        var (inverse, off, next) = (axis.Inverse, axis.Off, axis.Next);
        for (var j = 0; j < area.Height; j += 2)
        {
            var second = Math.Min(j + 1, area.Height - 1);
            var upper = MemoryMarshal.Cast<float, Vector128<float>>(rows.AsSpan(j * stride, stride));
            var lower = MemoryMarshal.Cast<float, Vector128<float>>(rows.AsSpan(second * stride, stride));
            Array.Clear(x);
            for (var i = 0; i < axis.Taps.Length; i++)
            {
                var (lo, hi, a, b) = axis.Taps[i];
                var pixels = Vector256.Create(upper[i], lower[i]);
                x[lo] += pixels * a;
                x[hi] += pixels * b;
            }
            var before = x[0] *= inverse[0];
            for (var k = 1; k < x.Length; k++) x[k] = before = (x[k] - before * off[k - 1]) * inverse[k];
            for (var k = x.Length - 2; k >= skip; k--) x[k] = before = x[k] - before * next[k];

            var top = MemoryMarshal.Cast<byte, uint>(result.AsSpan(j * area.Width * 4, area.Width * 4));
            var bottom = MemoryMarshal.Cast<byte, uint>(result.AsSpan(second * area.Width * 4, area.Width * 4));
            for (var i = 0; i < area.Width; i++)
            {
                // Rounded, and packed from 32 to 8 bits with everything outside 0–255 cut off.
                var whole = Vector256.ConvertToInt32(Vector256.Floor(x[skip + i] + Vector256.Create(0.5f)));
                whole = Vector256.Min(Vector256.Max(whole, Vector256<int>.Zero), Vector256.Create(255));
                var shorts = Vector128.Narrow(whole.GetLower(), whole.GetUpper()).AsUInt16();
                var both = Vector128.Narrow(shorts, shorts).AsUInt32();
                top[i] = both.GetElement(0) | 0xFF000000;
                bottom[i] = both.GetElement(1) | 0xFF000000;
            }
        }
    }

    private static void ToFloats(ReadOnlySpan<byte> from, Span<float> to)
    {
        var i = 0;
        var step = Vector<float>.Count;
        for (; i + Vector<byte>.Count <= from.Length; i += Vector<byte>.Count)
        {
            Vector.Widen(new Vector<byte>(from[i..]), out var low, out var high);
            Vector.Widen(low, out var a, out var b);
            Vector.Widen(high, out var c, out var d);
            Vector.ConvertToSingle(a).CopyTo(to[i..]);
            Vector.ConvertToSingle(b).CopyTo(to[(i + step)..]);
            Vector.ConvertToSingle(c).CopyTo(to[(i + 2 * step)..]);
            Vector.ConvertToSingle(d).CopyTo(to[(i + 3 * step)..]);
        }
        for (; i < from.Length; i++) to[i] = from[i];
    }

    /// <summary>to = (to + from × by) × scale.</summary>
    private static void AddScaled(Span<float> to, ReadOnlySpan<float> from, float by, float scale)
    {
        var tv = MemoryMarshal.Cast<float, Vector<float>>(to);
        var fv = MemoryMarshal.Cast<float, Vector<float>>(from)[..tv.Length];
        var (byV, scaleV) = (new Vector<float>(by), new Vector<float>(scale));
        for (var i = 0; i < tv.Length; i++) tv[i] = (tv[i] + fv[i] * byV) * scaleV;
        for (var i = tv.Length * Vector<float>.Count; i < to.Length; i++) to[i] = (to[i] + from[i] * by) * scale;
    }

    /// <summary>The picture stretched to a window the way the game does it (tests, and simulating a window).</summary>
    public static Frame Stretch(Frame drawn, int windowWidth, int windowHeight)
    {
        var cols = new Axis(windowWidth, drawn.Width, 0, drawn.Width, 0);
        var rows = new Axis(windowHeight, drawn.Height, 0, drawn.Height, 0);
        var data = new byte[windowWidth * windowHeight * 4];
        for (var y = 0; y < windowHeight; y++)
        for (var x = 0; x < windowWidth; x++)
        {
            var (top, bottom, a, b) = rows.Taps[y];
            var (left, right, c, d) = cols.Taps[x];
            var o = (y * windowWidth + x) * 4;
            for (var k = 0; k < 3; k++)
            {
                float At(int px, int py) => drawn.Bgra[(py * drawn.Width + px) * 4 + k];
                data[o + k] = (byte)Math.Clamp(
                    a * (c * At(left, top) + d * At(right, top)) + b * (c * At(left, bottom) + d * At(right, bottom)) + 0.5f, 0, 255);
            }
            data[o + 3] = 255;
        }
        return new Frame(windowWidth, windowHeight, data);
    }

    /// <summary>
    /// How well a bilinear stretch explains a copy of the window: along each axis the lines are solved, stretched again and
    /// compared. Only lines with a sharp edge in them count; flat ones fit every stretch and prove nothing.
    /// </summary>
    /// <param name="copy">The window pixels of <see cref="Source"/> for <paramref name="area"/>.</param>
    public static StretchFit Measure(Frame copy, PixelRect area, int windowWidth, int windowHeight, int drawnWidth, int drawnHeight)
    {
        var cols = new Axis(windowWidth, drawnWidth, area.X, area.Right, Guard);
        var rows = new Axis(windowHeight, drawnHeight, area.Y, area.Bottom, Guard);
        if (copy.Width != cols.Count || copy.Height != rows.Count)
            throw new ArgumentException($"The copy is {copy.Width}x{copy.Height}, not {cols.Count}x{rows.Count}.", nameof(copy));
        return new StretchFit(Residual(copy, cols, vertical: false), Residual(copy, rows, vertical: true));
    }

    private const int SharpEdge = 40, MinLines = 24;

    /// <summary>
    /// What the best bilinear explanation leaves over along one axis, in grey levels (root mean square per spare equation:
    /// a true bilinear stretch leaves only its rounding to whole levels, about 0.3). Null without enough lines to tell.
    /// </summary>
    internal static double? Residual(Frame copy, Axis axis, bool vertical)
    {
        var spare = axis.Count - axis.Unknowns;
        if (spare < 4) return null;
        int lines = 0, across = vertical ? copy.Width : copy.Height;
        double sum = 0;
        var values = new double[axis.Count];
        var x = new double[axis.Unknowns];
        for (var line = 0; line < across; line++)
        for (var channel = 0; channel < 3; channel++)
        {
            var sharpest = 0.0;
            for (var j = 0; j < values.Length; j++)
            {
                values[j] = copy.Bgra[(vertical ? j * copy.Width + line : line * copy.Width + j) * 4 + channel];
                if (j > 0) sharpest = Math.Max(sharpest, Math.Abs(values[j] - values[j - 1]));
            }
            if (sharpest < SharpEdge) continue;
            lines++;
            Array.Clear(x);
            for (var j = 0; j < values.Length; j++)
            {
                var (lo, hi, a, b) = axis.Taps[j];
                x[lo] += a * values[j];
                x[hi] += b * values[j];
            }
            x[0] *= axis.Inverse[0];
            for (var k = 1; k < x.Length; k++) x[k] = (x[k] - x[k - 1] * axis.Off[k - 1]) * axis.Inverse[k];
            for (var k = x.Length - 2; k >= 0; k--) x[k] -= x[k + 1] * axis.Next[k];
            for (var j = 0; j < values.Length; j++)
            {
                var (lo, hi, a, b) = axis.Taps[j];
                var left = values[j] - a * x[lo] - b * x[hi];
                sum += left * left;
            }
        }
        return lines < MinLines ? null : Math.Sqrt(sum / ((double)lines * spare));
    }

    /// <summary>
    /// The stretch along one axis around drawn pixels [from, to): which window pixels are used, how each mixes two unknowns,
    /// and the factorised normal equations.
    /// </summary>
    internal sealed class Axis
    {
        /// <summary>The first drawn pixel solved for, and how many.</summary>
        public int From { get; }
        public int Unknowns { get; }

        /// <summary>The first window pixel used, and how many.</summary>
        public int First { get; }
        public int Count => Taps.Length;

        /// <summary>Per window pixel: A × unknown Lo + B × unknown Hi.</summary>
        public (int Lo, int Hi, float A, float B)[] Taps { get; }

        /// <summary>The matrix's off-diagonal; and from the elimination, one over each pivot and the factor of the next unknown.</summary>
        public float[] Off { get; }
        public float[] Inverse { get; }
        public float[] Next { get; }

        public Axis(int window, int drawn, int from, int to, int guard)
        {
            From = Math.Max(0, from - guard);
            Unknowns = Math.Min(drawn, to + guard) - From;
            var taps = new List<(int, int, float, float)>();
            var first = -1;
            var scale = (double)drawn / window;
            for (var j = Math.Max(0, (int)((From - 1) / scale)); j < window; j++)
            {
                var at = Math.Clamp((j + 0.5) * scale - 0.5, 0, drawn - 1);
                var lo = (int)at;
                var hi = Math.Min(lo + 1, drawn - 1);
                if (lo < From) continue;
                if (hi >= From + Unknowns) break;
                if (first < 0) first = j;
                taps.Add((lo - From, hi - From, (float)(1 - (at - lo)), (float)(at - lo)));
            }
            First = Math.Max(0, first);
            Taps = taps.ToArray();

            // A trace of damping: an unknown at the very edge of a part can be all but absent from it.
            var diagonal = Enumerable.Repeat(1e-5, Unknowns).ToArray();
            var off = new double[Unknowns];
            foreach (var (lo, hi, a, b) in Taps)
            {
                diagonal[lo] += (double)a * a;
                diagonal[hi] += (double)b * b;
                if (hi != lo) off[lo] += (double)a * b;
            }
            Off = off.Select(v => (float)v).ToArray();
            Inverse = new float[Unknowns];
            Next = new float[Unknowns];
            double before = 0;
            for (var k = 0; k < Unknowns; k++)
            {
                var pivot = diagonal[k] - (k > 0 ? off[k - 1] * before : 0);
                Inverse[k] = (float)(1 / pivot);
                before = off[k] / pivot;
                Next[k] = (float)before;
            }
        }
    }
}

/// <summary>
/// How well a bilinear stretch explains a window (<see cref="Unstretch.Measure"/>): what is left over along each axis, in
/// grey levels of 255. Null: too little on screen to tell (a black or loading screen).
/// </summary>
public readonly record struct StretchFit(double? Horizontal, double? Vertical)
{
    /// <summary>
    /// The most that may be left over. Real windows: 0.2–0.3. Seen when it is not a plain bilinear stretch: 3.3–3.7 with
    /// the game's "Filter Applied", and 2.4–3.5 for a real status bar stretched with a bicubic filter.
    /// </summary>
    public const double Limit = 1.0;

    /// <summary>The worse of the two axes; null when either can't tell.</summary>
    public double? Worst => Horizontal is { } h && Vertical is { } v ? Math.Max(h, v) : null;

    /// <summary>True: a bilinear stretch. False: something else (one bad axis is enough). Null: can't tell.</summary>
    public bool? Fits => Horizontal > Limit || Vertical > Limit ? false : Worst is null ? null : true;

    public override string ToString() => FormattableString.Invariant($"{Show(Horizontal)}/{Show(Vertical)}");

    private static string Show(double? v) => v is { } x ? x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "-";
}
