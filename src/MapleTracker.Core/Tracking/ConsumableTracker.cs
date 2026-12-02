namespace MapleTracker.Core.Tracking;

/// <summary>
/// Counts potions used from on-screen stack counts (e.g. "158" on a quick slot). A drop in a count is usage;
/// a rise is a restock and is ignored. Changed counts must be read twice in a row before they count.
/// </summary>
public sealed class ConsumableTracker
{
    private readonly Dictionary<string, int> _last = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _used = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, long> Used => _used;

    /// <summary>The counts confirmed (read the same twice), per item.</summary>
    public IReadOnlyDictionary<string, int> Counts => _last;

    /// <summary>Starts over for this item (its slot now holds something else); what was used is kept.</summary>
    public void Forget(string item)
    {
        _last.Remove(item);
        _pending.Remove(item);
    }

    public void Feed(string item, int count)
    {
        if (count < 0) return;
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
            return;
        }
        if (count == last)
        {
            _pending.Remove(item);
            return;
        }
        if (!_pending.TryGetValue(item, out var pending) || pending != count)
        {
            _pending[item] = count;
            return;
        }
        _pending.Remove(item);
        if (count < last) _used[item] = _used.GetValueOrDefault(item) + (last - count);
        _last[item] = count;
    }
}
