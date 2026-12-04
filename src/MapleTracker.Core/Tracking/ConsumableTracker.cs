namespace MapleTracker.Core.Tracking;

/// <summary>
/// Counts potions used from on-screen stack counts (e.g. "158" on a quick slot), per item. A drop in a count is usage;
/// a rise is a restock (<see cref="Restocked"/>), not use. Changed counts must be read twice in a row before they count.
/// <para>
/// The count need not be on screen all the time (on controller the potions are on a quick slot page that only shows
/// while a shoulder button is held): what went between two sightings is what was used in between.
/// </para>
/// <list type="bullet">
/// <item>A drop larger than <see cref="MaxUsePerReading"/>, plus <see cref="UsesPerSecond"/> for every second the count
/// wasn't seen, is not drinking but selling or dropping the stack: it isn't counted (<see cref="NotUsed"/>).</item>
/// <item>Potions looted cost nothing: they are used up first, and counted in <see cref="FreeUsed"/>. Loot picked up
/// while the count is out of sight raises the count expected (<see cref="Looted"/>), so the next sighting only shows
/// what was drunk.</item>
/// </list>
/// </summary>
public sealed class ConsumableTracker(TimeProvider? time = null)
{
    /// <summary>More than this gone between two readings about a second apart is not use.</summary>
    public const int MaxUsePerReading = 10;

    /// <summary>Potions that can be drunk per second, at most: the limit grows by this while the count is out of sight.</summary>
    public const double UsesPerSecond = 3;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, int> _last = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _used = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _free = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _freeUsed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Units used per item (looted ones included).</summary>
    public IReadOnlyDictionary<string, long> Used => _used;

    /// <summary>Of <see cref="Used"/>, the units that were looted rather than bought: they cost nothing.</summary>
    public IReadOnlyDictionary<string, long> FreeUsed => _freeUsed;

    /// <summary>An item's confirmed count went up (bought, picked up or moved in): the item and how many more.</summary>
    public event Action<string, int>? Restocked;

    /// <summary>An item's count fell by more than could have been drunk since it was last seen: not counted as use.</summary>
    public event Action<string, int>? NotUsed;

    /// <summary>The counts confirmed (read the same twice), per item, with loot since added.</summary>
    public IReadOnlyDictionary<string, int> Counts => _last;

    /// <summary>Units used that were bought: <see cref="Used"/> minus <see cref="FreeUsed"/>.</summary>
    public long Paid(string item) => _used.GetValueOrDefault(item) - _freeUsed.GetValueOrDefault(item);

    /// <summary><paramref name="count"/> units of the item were looted: the next ones used cost nothing.</summary>
    public void AddFree(string item, long count)
    {
        if (count > 0) _free[item] = _free.GetValueOrDefault(item) + count;
    }

    /// <summary>
    /// <paramref name="count"/> units were picked up (the pickup log said so) and no rise of the count has shown them
    /// yet: the count goes up by that much now, and those units are free. False when the count isn't known yet (its
    /// first sighting will include them).
    /// </summary>
    public bool Looted(string item, long count)
    {
        if (count <= 0 || !_last.TryGetValue(item, out var last)) return false;
        _last[item] = (int)Math.Min(int.MaxValue, last + count);
        _pending.Remove(item);
        AddFree(item, count);
        return true;
    }

    /// <summary>Starts over for this item (its slot now holds something else); what was used is kept.</summary>
    public void Forget(string item)
    {
        _last.Remove(item);
        _pending.Remove(item);
        _seen.Remove(item);
    }

    /// <summary>The count read now. Returns how many units this reading confirmed as used (0 mostly).</summary>
    public int Feed(string item, int count)
    {
        if (count < 0) return 0;
        var now = _time.GetUtcNow();
        if (!_last.TryGetValue(item, out var last))
        {
            if (_pending.TryGetValue(item, out var p) && p == count)
            {
                _last[item] = count;
                _seen[item] = now;
                _pending.Remove(item);
            }
            else
            {
                _pending[item] = count;
            }
            return 0;
        }
        var unseen = now - _seen.GetValueOrDefault(item, now);
        if (count == last)
        {
            _pending.Remove(item);
            _seen[item] = now;
            return 0;
        }
        if (!_pending.TryGetValue(item, out var pending) || pending != count)
        {
            _pending[item] = count;
            return 0;
        }
        _pending.Remove(item);
        _last[item] = count;
        _seen[item] = now;
        if (count > last)
        {
            Restocked?.Invoke(item, count - last);
            return 0;
        }
        var gone = last - count;
        if (gone > MaxUsePerReading + UsesPerSecond * Math.Max(0, unseen.TotalSeconds))
        {
            NotUsed?.Invoke(item, gone);
            return 0;
        }
        _used[item] = _used.GetValueOrDefault(item) + gone;
        var free = Math.Min(gone, _free.GetValueOrDefault(item));
        if (free > 0)
        {
            _free[item] -= free;
            _freeUsed[item] = _freeUsed.GetValueOrDefault(item) + free;
        }
        return gone;
    }
}
