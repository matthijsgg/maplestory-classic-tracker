using MapleTracker.Vision.Capture;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Ocr;

namespace MapleTracker.Vision.Readers;

/// <summary>The character in the status bar: its name's picture (<see cref="StatusName.Fingerprint"/>) and the name as read, when it could be.</summary>
public sealed record CharacterSighting(string Fingerprint, string? Name)
{
    public override string ToString() => Name is null ? "character, name unread" : "character, name read"; // never the name in a log
}

/// <summary>
/// Follows who is playing and takes the character's picture (docs/tasks/08-character-picture.md). The name in the status bar is read every
/// few seconds; while the app wants a picture of that character, its name tag is looked for twice a second, near where it was last, and
/// the area above it is kept whenever the character stood still (<see cref="CharacterCutout"/>). Once the copies give a sure picture it is
/// handed over, and the looking stops.
/// </summary>
public sealed class CharacterWatch(TextFinder ocr)
{
    private static readonly TimeSpan NameEvery = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan SearchAllEvery = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SolveEvery = TimeSpan.FromSeconds(3);

    /// <summary>A tag seen this recently is looked for near where it was.</summary>
    private static readonly TimeSpan NearFor = TimeSpan.FromSeconds(5);

    /// <summary>How far from the last place the tag is looked for: the camera follows the character, which can walk or jump meanwhile.</summary>
    private const int NearX = 220, NearY = 160;

    /// <summary>Two looks this far apart at most can show that the character stood still.</summary>
    private static readonly TimeSpan StillWithin = TimeSpan.FromSeconds(1.5);

    private DateTimeOffset _lastName = DateTimeOffset.MinValue, _lastLook = DateTimeOffset.MinValue, _lastSearchAll = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSolve = DateTimeOffset.MinValue;
    private StatusName? _name;
    private string? _fingerprint;
    private CharacterCutout? _cutout;
    private bool _averaged;
    private (NameTag Tag, Frame Copy, DateTimeOffset At)? _previous;
    private DateTimeOffset _tagSeen = DateTimeOffset.MinValue;
    private string? _handedOver; // a picture was handed over for this character, and the app hasn't said yet that it has it
    private readonly List<Frame> _avoid = [];

    /// <summary>A character (another one than before) is in the status bar. Raised on the engine's thread.</summary>
    public event Action<CharacterSighting>? Seen;

    /// <summary>A picture of the character with this fingerprint was taken. Raised on the engine's thread.</summary>
    public event Action<string, CharacterPicture>? PictureTaken;

    /// <summary>Whether the app wants a picture of the character with this fingerprint (none yet, or asked to take it again).</summary>
    public Func<string, bool>? WantsPicture { get; set; }

    /// <summary>The fingerprint of the name in the status bar now (<see cref="StatusName.Fingerprint"/>); null before one is seen.</summary>
    public string? Fingerprint => _fingerprint;

    /// <summary>What it is doing, for the diagnostics log (never the name).</summary>
    public string State { get; private set; } = "no name seen";

    /// <summary>
    /// Takes the picture of the character with <paramref name="fingerprint"/> again, in another pose than <paramref name="notLike"/> (the
    /// picture the player didn't want). Safe from any thread: applied at the next look.
    /// </summary>
    public void Retake(string fingerprint, Frame? notLike)
    {
        lock (_avoid)
        {
            if (notLike is not null) _avoid.Add(notLike);
            _retake = fingerprint;
        }
    }

    private string? _retake;

    /// <summary>
    /// Reads the name again at the next look and says <see cref="Seen"/> even when it is the same character (it was forgotten, so it is
    /// somebody new now). Safe from any thread.
    /// </summary>
    public void SeeAgain()
    {
        lock (_avoid) _seeAgain = true;
    }

    private bool _seeAgain;

    /// <summary>One look: the name from the status bar, then (when a picture is wanted) the tag.</summary>
    /// <param name="status">A copy of the status bar, as <paramref name="layout"/> describes it (relative to the copy).</param>
    /// <param name="sceneBottom">Where the scene ends: the top of the status bar, in drawn coordinates.</param>
    /// <param name="copy">Copies an area of the game's picture (drawn coordinates).</param>
    public async Task LookAsync(Frame status, StatusBarLayout layout, GameView view, int sceneBottom, Func<PixelRect, Frame?> copy, DateTimeOffset now)
    {
        lock (_avoid)
            if (_seeAgain)
            {
                (_seeAgain, _fingerprint, _lastName) = (false, null, DateTimeOffset.MinValue);
            }
        if (now - _lastName >= NameEvery)
        {
            _lastName = now;
            if (CharacterNameReader.Read(status, layout) is { } name && (_fingerprint is null || !StatusName.Same(_fingerprint, name.Fingerprint)))
            {
                _name = name;
                _fingerprint = name.Fingerprint;
                lock (_avoid) _avoid.Clear(); // poses not to take were another character's
                Start(view);
                Seen?.Invoke(new CharacterSighting(_fingerprint, await ReadNameAsync(status, name.Area)));
            }
        }
        if (_fingerprint is not { } fingerprint || _name is not { } statusName) return;

        lock (_avoid)
            if (_retake is { } retake && StatusName.Same(retake, fingerprint))
            {
                _retake = null;
                _handedOver = null;
                Start(view);
            }
        var wanted = WantsPicture?.Invoke(fingerprint) == true;
        if (_handedOver == fingerprint)
        {
            if (!wanted) _handedOver = null; // the app has it
            State = "picture taken";
            return;
        }
        if (!wanted)
        {
            State = "no picture wanted";
            return;
        }
        if (view.IsAveraged != _averaged) Start(view); // blurred another way: the copies so far don't compare
        if (now - _lastLook < LookEvery) return;
        _lastLook = now;

        // Near the last place, or (now and then) the whole scene.
        PixelRect area;
        if (_previous is { } last && now - _tagSeen <= NearFor)
            area = PixelRect.FromEdges(last.Tag.Text.X - NearX, last.Tag.Text.Y - NearY, last.Tag.Text.Right + NearX, last.Tag.Text.Bottom + NearY);
        else if (now - _lastSearchAll >= SearchAllEvery)
        {
            _lastSearchAll = now;
            area = new PixelRect(0, 0, view.Width, sceneBottom);
        }
        else return;
        area = PixelRect.FromEdges(area.X, area.Y, area.Right, Math.Min(area.Bottom, sceneBottom)).ClampTo(view.Width, view.Height);
        if (area.IsEmpty || copy(area) is not { } scene) return;
        if (NameTagFinder.Find(scene, statusName, scene.Bounds) is not { } found)
        {
            State = $"looking for the name tag, {_cutout!.Count} copies";
            return;
        }
        var tag = found with { Text = found.Text with { X = found.Text.X + area.X, Y = found.Text.Y + area.Y } };
        _tagSeen = now;
        var above = CharacterCutout.AreaAbove(tag);
        if (above.ClampTo(view.Width, sceneBottom) != above || copy(above) is not { } picture)
        {
            State = $"name tag at the edge, {_cutout!.Count} copies";
            _previous = null;
            return;
        }

        // Still: the tag where it was a moment ago, and the character's feet and legs unchanged.
        var still = _previous is { } prev && prev.Tag.Text == tag.Text && now - prev.At <= StillWithin &&
                    _cutout!.CoreAgreement(prev.Copy, picture) >= 0.95;
        _previous = (tag, picture, now);
        if (still) _cutout!.Add(picture);
        State = $"collecting, {_cutout!.Count} copies";
        if (!still || _cutout.Count < CharacterCutout.MinPlaces || now - _lastSolve < SolveEvery) return;
        _lastSolve = now;
        if (_cutout.Solve() is not { } result) return;
        _handedOver = fingerprint;
        _cutout = new CharacterCutout(view.IsAveraged);
        State = "picture taken";
        PictureTaken?.Invoke(fingerprint, result);
    }

    /// <summary>Starts collecting afresh: another character, another way of capturing, or a picture to take again.</summary>
    private void Start(GameView view)
    {
        _averaged = view.IsAveraged;
        _cutout = new CharacterCutout(_averaged);
        lock (_avoid)
            foreach (var avoid in _avoid)
                _cutout.Avoid(avoid);
        _previous = null;
    }

    /// <summary>The name as text, by Windows OCR, letters and digits only (names have nothing else); null when nothing is read.</summary>
    private async Task<string?> ReadNameAsync(Frame status, PixelRect area)
    {
        var around = PixelRect.FromEdges(area.X - 2, area.Y - 2, area.Right + 2, area.Bottom + 2).ClampTo(status.Width, status.Height);
        var lines = await ocr.ReadAsync(status, around, scale: 3, pad: 6,
            preprocess: f => ImageOps.LightTextToBlackOnWhite(f, minLuminance: 130, maxSaturation: 255));
        var text = string.Concat(string.Concat(lines.Select(l => l.Text)).Where(char.IsAsciiLetterOrDigit));
        return text.Length is >= 2 and <= 13 ? text : null;
    }
}
