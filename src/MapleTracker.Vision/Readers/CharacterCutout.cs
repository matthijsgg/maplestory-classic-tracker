using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Readers;

/// <summary>The character cut out of the scenery: its pixels, see-through around it.</summary>
/// <param name="Picture">BGRA with straight alpha: 255 on the character, 0 elsewhere.</param>
/// <param name="Places">How many places with different scenery it was taken from.</param>
public sealed record CharacterPicture(Frame Picture, int Places);

/// <summary>
/// Cuts the character out of the scenery (docs/tasks/08-character-picture.md). Copies of the area above the name tag are collected while the
/// character stands still; between copies from places with other scenery behind, the character's pixels stay the same and the scenery's
/// don't. The pose that was seen at the most places is taken: there, every pixel that is the same at nearly all of them is the character's.
/// <para>
/// Nothing doubtful is given: too few places, a shape that runs into the edge of the copy (scenery too alike, or a part of the character
/// outside it), or one too small or too large to be a character gives no picture, and copies are collected on. A picture the player
/// doesn't like (the back, on a rope) is taken again in another pose (<see cref="Avoid"/>).
/// </para>
/// </summary>
public sealed class CharacterCutout
{
    /// <summary>The copy's size: room for a raised weapon or a tall hat. The character stands on its bottom edge, in the middle.</summary>
    public const int Width = 128, Height = 104;

    /// <summary>The copy ends this many rows above the name: the tag's box is in between.</summary>
    public const int AboveTag = 3;

    /// <summary>Places with other scenery behind the character needed for a picture.</summary>
    public const int MinPlaces = 5;

    /// <summary>The most copies kept; when full, the oldest goes.</summary>
    public const int MaxSamples = 40;

    /// <summary>
    /// Two pixels are the same when no channel differs more than this. An averaged copy of a stretched window (<see cref="GameView.IsAveraged"/>)
    /// blurs the character a little differently at every place, so it needs more room.
    /// </summary>
    public const int SharpTolerance = 28, AveragedTolerance = 44;

    private readonly int _tolerance;

    /// <param name="averaged">The copies are averaged down from a stretched window, so blurred.</param>
    public CharacterCutout(bool averaged = false) => _tolerance = averaged ? AveragedTolerance : SharpTolerance;

    /// <summary>Two copies have other scenery when at least this share of their edges differs.</summary>
    private const double OtherScenery = 0.3;

    /// <summary>The area right above the tag where the character's body always is: its feet and legs.</summary>
    private static readonly PixelRect Core = new(Width / 2 - 12, Height - 40, 24, 36);

    private const int EdgeColumns = 20, EdgeRows = 14;

    /// <summary>Enclosed holes up to this size are the character's own (a sprite has no larger hole that shows what is behind it).</summary>
    private const int MaxHole = 60;

    private readonly List<byte[]> _samples = [];

    public int Count => _samples.Count;

    /// <summary>The area above <paramref name="tag"/> to copy, in the same coordinates.</summary>
    public static PixelRect AreaAbove(NameTag tag) => new(tag.CentreX - Width / 2, tag.Text.Y - AboveTag - Height, Width, Height);

    /// <summary>
    /// Adds a copy of <see cref="AreaAbove"/>, taken while the character stood still. One at a place already held replaces it (the newer is
    /// kept), so standing in one spot for long doesn't crowd out the others. False when it isn't a whole copy.
    /// </summary>
    public bool Add(Frame copy)
    {
        if (copy.Width != Width || copy.Height != Height) return false;
        var pixels = (byte[])copy.Bgra.Clone();
        var same = _samples.FindIndex(s => !OtherSceneryThan(s, pixels) && CoreAgreement(s, pixels) >= 0.9);
        if (same >= 0) _samples.RemoveAt(same);
        else if (_samples.Count >= MaxSamples) _samples.RemoveAt(0);
        _samples.Add(pixels);
        return true;
    }

    public void Clear() => _samples.Clear();

    /// <summary>Whether two copies show the character standing the same way: the share of the core that agrees.</summary>
    public double CoreAgreement(Frame a, Frame b) => CoreAgreement(a.Bgra, b.Bgra);

    /// <summary>The character cut out, or null while the copies don't give a sure one.</summary>
    /// <param name="why">Told, per pose tried, how far it got (for the calibrate tool).</param>
    public CharacterPicture? Solve(Action<string>? why = null)
    {
        if (_samples.Count < MinPlaces)
        {
            why?.Invoke($"{_samples.Count} copies, {MinPlaces} needed");
            return null;
        }
        (bool[] Mask, List<int> Chosen, double Score)? best = null;
        var reasons = new Dictionary<string, int>();
        for (var r = 0; r < _samples.Count; r++)
        {
            if (Attempt(r, reason => reasons[reason] = reasons.GetValueOrDefault(reason) + 1) is not var (mask, chosen)) continue;
            // From behind (on a rope or ladder) a character looks much like its mirror image; from the side it usually doesn't. It is no
            // sure sign (a plain outfit is nearly symmetric from the side too), so it only gives way to a pose seen nearly as often.
            var score = chosen.Count - (Mirrored(mask) >= MirrorLike ? 3 : 0);
            if (best is null || score > best.Value.Score) best = (mask, chosen, score);
        }
        foreach (var (reason, count) in reasons.OrderByDescending(r => r.Value)) why?.Invoke($"{count}× {reason}");
        if (best is not { } found) return null;
        return new CharacterPicture(Paint(found.Mask, found.Chosen), found.Chosen.Count);
    }

    /// <summary>
    /// Poses not to take: those of pictures the player asked to take again. A pose that covers nearly the same pixels (standing on the
    /// tag in the same place) is skipped.
    /// </summary>
    public void Avoid(Frame picture)
    {
        if (picture.Width > Width || picture.Height > Height) return;
        var mask = new bool[Width * Height];
        int left = (Width - picture.Width) / 2, top = Height - picture.Height;
        for (var y = 0; y < picture.Height; y++)
        for (var x = 0; x < picture.Width; x++)
            mask[(top + y) * Width + left + x] = picture.Bgra[(y * picture.Width + x) * 4 + 3] >= 128;
        _avoid.Add(mask);
    }

    private readonly List<bool[]> _avoid = [];

    /// <summary>The share of two masks' pixels they have in common, lined up by the middle of their columns and by their lowest row (the feet).</summary>
    private static double Overlap(bool[] a, bool[] b)
    {
        var ((ax, ay), (bx, by)) = (Feet(a), Feet(b));
        int both = 0, either = 0;
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var va = a[y * Width + x];
            int x2 = x - ax + bx, y2 = y - ay + by;
            var vb = x2 >= 0 && x2 < Width && y2 >= 0 && y2 < Height && b[y2 * Width + x2];
            if (va && vb) both++;
            if (va || vb) either++;
        }
        // What of b falls outside a's frame when shifted.
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            int x1 = x - bx + ax, y1 = y - by + ay;
            if (b[y * Width + x] && (x1 < 0 || x1 >= Width || y1 < 0 || y1 >= Height)) either++;
        }
        return either == 0 ? 0 : both / (double)either;

        static (int X, int Y) Feet(bool[] m)
        {
            int left = Width, right = -1, bottom = -1;
            for (var i = 0; i < m.Length; i++)
                if (m[i])
                    (left, right, bottom) = (Math.Min(left, i % Width), Math.Max(right, i % Width), Math.Max(bottom, i / Width));
            return right < 0 ? (Width / 2, Height - 1) : ((left + right) / 2, bottom);
        }
    }

    /// <summary>With copy <paramref name="r"/> as the pose: the copies at other places in the same pose, and the pixels they agree on.</summary>
    private (bool[] Mask, List<int> Chosen)? Attempt(int r, Action<string> why)
    {
        var reference = _samples[r];
        // Same pose: the core agrees. The core is mostly character, but not all of it, so this only starts the choice.
        var pose = Enumerable.Range(0, _samples.Count).Where(k => k != r && CoreAgreement(reference, _samples[k]) >= 0.6).ToList();
        if (pose.Count < MinPlaces - 1)
        {
            why($"{pose.Count + 1} in the same pose");
            return null;
        }
        // Then, twice: the copies that agree on (nearly) the whole character are in that very pose. The standing animation moves an arm or
        // the body by a pixel, which the core alone doesn't tell.
        (bool[] Mask, List<int> Chosen)? result = null;
        for (var round = 0; round < 3; round++)
        {
            var chosen = Places(r, pose);
            if (chosen.Count < MinPlaces)
            {
                why($"{pose.Count + 1} in the same pose, at {chosen.Count} places{(round > 0 ? " that agree on all of it" : "")}");
                return result is null || round < 2 ? null : result;
            }
            var mask = Agreed(r, chosen);
            Clean(mask);
            if (Implausible(mask) is { } wrong)
            {
                why(wrong);
                return null;
            }
            if (_avoid.Any(a => Overlap(a, mask) >= SameShape))
            {
                why("the pose of a picture to take again");
                return null;
            }
            result = (mask, chosen);
            var area = mask.Count(m => m);
            var kept = pose.Where(k => Agreement(reference, _samples[k], mask) >= SamePose * area).ToList();
            if (kept.Count == pose.Count) break;
            pose = kept;
        }
        return result;
    }

    /// <summary>A copy shows the very same pose when at least this share of the character agrees.</summary>
    private const double SamePose = 0.96;

    /// <summary>The reference and, of the others, each whose scenery differs from all chosen so far.</summary>
    private List<int> Places(int r, List<int> candidates)
    {
        var chosen = new List<int> { r };
        foreach (var k in candidates)
            if (chosen.All(c => OtherSceneryThan(_samples[c], _samples[k])))
                chosen.Add(k);
        return chosen;
    }

    /// <summary>Pixels where the reference agrees with nearly all other chosen copies.</summary>
    private bool[] Agreed(int r, List<int> chosen)
    {
        var reference = _samples[r];
        var others = chosen.Where(k => k != r).Select(k => _samples[k]).ToList();
        var need = Math.Max(others.Count - 1, (int)Math.Ceiling(others.Count * 0.85));
        var mask = new bool[Width * Height];
        for (var i = 0; i < mask.Length; i++)
        {
            var agree = 0;
            foreach (var o in others)
                if (Same(reference, o, i)) agree++;
            mask[i] = agree >= need;
        }
        return mask;
    }

    /// <summary>
    /// Takes away specks of scenery that happened to agree: loose pixels and tips go, then all that isn't joined to the core. Holes inside
    /// the character (where the blur differed, or the animation moved a pixel) are filled.
    /// </summary>
    private static void Clean(bool[] mask)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            var loose = Enumerable.Range(0, mask.Length).Where(i => mask[i] && Neighbours(i).Count(q => mask[q]) <= 1).ToList();
            foreach (var i in loose) mask[i] = false;
        }

        var keep = new bool[mask.Length];
        var stack = new Stack<int>();
        for (var y = Core.Y; y < Core.Bottom; y++)
        for (var x = Core.X; x < Core.Right; x++)
        {
            var i = y * Width + x;
            if (!mask[i] || keep[i]) continue;
            keep[i] = true;
            stack.Push(i);
            while (stack.TryPop(out var p))
                foreach (var q in Neighbours(p))
                    if (mask[q] && !keep[q])
                    {
                        keep[q] = true;
                        stack.Push(q);
                    }
        }
        Array.Copy(keep, mask, mask.Length);

        // Holes: empty areas that don't reach the edge, up to a few dozen pixels.
        var seen = new bool[mask.Length];
        for (var start = 0; start < mask.Length; start++)
        {
            if (mask[start] || seen[start]) continue;
            var region = new List<int>();
            var edge = false;
            seen[start] = true;
            stack.Push(start);
            while (stack.TryPop(out var p))
            {
                region.Add(p);
                int x = p % Width, y = p / Width;
                if (x == 0 || y == 0 || x == Width - 1 || y == Height - 1) edge = true;
                foreach (var q in Neighbours4(p))
                    if (!mask[q] && !seen[q])
                    {
                        seen[q] = true;
                        stack.Push(q);
                    }
            }
            if (!edge && region.Count <= MaxHole)
                foreach (var p in region) mask[p] = true;
        }
    }

    /// <summary>What makes it no character, or null: big enough, not too big, standing in the middle, and not running into the copy's edges.</summary>
    private static string? Implausible(bool[] mask)
    {
        int area = 0, left = Width, right = -1, top = Height, bottom = -1, edge = 0, core = 0;
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            if (!mask[y * Width + x]) continue;
            area++;
            (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
            if (x == 0 || x == Width - 1 || y == 0) edge++;
            if (x >= Core.X && x < Core.Right && y >= Core.Y && y < Core.Bottom) core++;
        }
        return area < 400 ? "too small"
            : area > Width * Height / 2 ? "too large"
            : bottom - top + 1 < 30 || right - left + 1 < 14 ? "too low or narrow"
            : edge > 3 ? "runs into the edge"
            : core < Core.Width * Core.Height * 0.3 || bottom < Height - 12 ? "not standing on the tag"
            : null;
    }

    /// <summary>How much a shape is like its mirror image: the share of its pixels it keeps when flipped.</summary>
    private static double Mirrored(bool[] mask)
    {
        int left = Width, right = -1;
        for (var i = 0; i < mask.Length; i++)
            if (mask[i])
                (left, right) = (Math.Min(left, i % Width), Math.Max(right, i % Width));
        int both = 0, either = 0;
        for (var y = 0; y < Height; y++)
        for (var x = left; x <= right; x++)
        {
            bool a = mask[y * Width + x], b = mask[y * Width + left + right - x];
            if (a && b) both++;
            if (a || b) either++;
        }
        return either == 0 ? 0 : both / (double)either;
    }

    /// <summary>Two poses this much alike are the same.</summary>
    private const double SameShape = 0.85;

    /// <summary>
    /// A shape this much like its mirror image may be seen from behind (the back on a rope: 0.88). From the side, sprites from maplestory.io
    /// gave 0.55–0.80, but one in a plain outfit 0.86.
    /// </summary>
    private const double MirrorLike = 0.85;

    /// <summary>The character's pixels: each the middle value of the chosen copies, cut to its outline.</summary>
    private Frame Paint(bool[] mask, List<int> chosen)
    {
        int left = Width, right = -1, top = Height, bottom = -1;
        for (var i = 0; i < mask.Length; i++)
        {
            if (!mask[i]) continue;
            int x = i % Width, y = i / Width;
            (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
        }
        int w = right - left + 1, h = bottom - top + 1;
        var data = new byte[w * h * 4];
        var values = new byte[chosen.Count];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var i = (top + y) * Width + left + x;
            if (!mask[i]) continue;
            var o = (y * w + x) * 4;
            for (var c = 0; c < 3; c++)
            {
                for (var k = 0; k < chosen.Count; k++) values[k] = _samples[chosen[k]][i * 4 + c];
                Array.Sort(values);
                data[o + c] = values[values.Length / 2];
            }
            data[o + 3] = 255;
        }
        return new Frame(w, h, data);
    }

    // ---- comparing copies

    private bool Same(byte[] a, byte[] b, int i)
    {
        var o = i * 4;
        return Math.Abs(a[o] - b[o]) <= _tolerance && Math.Abs(a[o + 1] - b[o + 1]) <= _tolerance && Math.Abs(a[o + 2] - b[o + 2]) <= _tolerance;
    }

    private double CoreAgreement(byte[] a, byte[] b)
    {
        var same = 0;
        for (var y = Core.Y; y < Core.Bottom; y++)
        for (var x = Core.X; x < Core.Right; x++)
            if (Same(a, b, y * Width + x)) same++;
        return same / (double)(Core.Width * Core.Height);
    }

    private int Agreement(byte[] a, byte[] b, bool[] mask)
    {
        var same = 0;
        for (var i = 0; i < mask.Length; i++)
            if (mask[i] && Same(a, b, i)) same++;
        return same;
    }

    /// <summary>Whether the scenery differs: at the copy's sides and top, away from the character, most pixels do.</summary>
    private bool OtherSceneryThan(byte[] a, byte[] b)
    {
        int differ = 0, n = 0;
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            if (x >= EdgeColumns && x < Width - EdgeColumns && y >= EdgeRows) continue;
            n++;
            if (!Same(a, b, y * Width + x)) differ++;
        }
        return differ >= n * OtherScenery;
    }

    // ---- shapes

    private static IEnumerable<int> Neighbours(int p)
    {
        int x = p % Width, y = p / Width;
        for (var dy = -1; dy <= 1; dy++)
        for (var dx = -1; dx <= 1; dx++)
        {
            if (dx == 0 && dy == 0) continue;
            int nx = x + dx, ny = y + dy;
            if (nx >= 0 && ny >= 0 && nx < Width && ny < Height) yield return ny * Width + nx;
        }
    }

    private static IEnumerable<int> Neighbours4(int p)
    {
        int x = p % Width, y = p / Width;
        if (x > 0) yield return p - 1;
        if (x < Width - 1) yield return p + 1;
        if (y > 0) yield return p - Width;
        if (y < Height - 1) yield return p + Width;
    }
}
