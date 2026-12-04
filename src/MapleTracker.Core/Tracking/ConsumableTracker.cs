namespace MapleTracker.Core.Tracking;

/// <summary>
/// Counts potions used from on-screen stack counts (e.g. "158" on a quick slot), per item. A drop in a count is usage;
/// a rise is a restock (<see cref="Restocked"/>), not use. Changed counts must be read twice in a row before they count.
/// <list type="bullet">
/// <item>A drop of more than <see cref="MaxUsePerReading"/> at once is not drinking but selling or dropping the stack:
/// it isn't counted (<see cref="NotUsed"/>).</item>
/// <item>Potions looted (<see cref="AddFree"/>) cost nothing: they are used up first, and counted in <see cref="FreeUsed"/>.</item>
/// </list>
/// </summary>
public sealed class ConsumableTracker
{
    /// <summary>More than this gone between two readings (about a second apart) is not use.</summary>
    public const int MaxUsePerReading = 10;

    private readonly Dictionary<string, int> _last = new(StringComparer.OrdinalIgnoreCase);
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

    /// <summary>An item's count fell by more than <see cref="MaxUsePerReading"/> at once: not counted as use.</summary>
    public event Action<string, int>? NotUsed;

    /// <summary>The counts confirmed (read the same twice), per item.</summary>
    public IReadOnlyDictionary<string, int> Counts => _last;

    /// <summary>Units used that were bought: <see cref="Used"/> minus <see cref="FreeUsed"/>.</summary>
    public long Paid(string item) => _used.GetValueOrDefault(item) - _freeUsed.GetValueOrDefault(item);

    /// <summary><paramref name="count"/> units of the item were looted: the next ones used cost nothing.</summary>
    public void AddFree(string item, long count)
    {
        if (count > 0) _free[item] = _free.GetValueOrDefault(item) + count;
    }

    /// <summary>Starts over for this item (its slot now holds something else); what was used is kept.</summary>
    public void Forget(string item)
    {
        _last.Remove(item);
        _pending.Remove(item);
    }

    /// <summary>The count read now. Returns how many units this reading confirmed as used (0 mostly).</summary>
    public int Feed(string item, int count)
    {
        if (count < 0) return 0;
        if (!_last.TryGetValue(item, out var last))
        {
            if (_pending.TryGetValue(item, out var p) && p == count)
            {
                _last[item] = count;
                _pending.Remove(item);
            }
            else
            {
                _pending[item] = count;
            }
            return 0;
        }
        if (count == last)
        {
            _pending.Remove(item);
            return 0;
        }
        if (!_pending.TryGetValue(item, out var pending) || pending != count)
        {
            _pending[item] = count;
            return 0;
        }
        _pending.Remove(item);
        _last[item] = count;
        if (count > last)
        {
            Restocked?.Invoke(item, count - last);
            return 0;
        }
        var gone = last - count;
        if (gone > MaxUsePerReading)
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
