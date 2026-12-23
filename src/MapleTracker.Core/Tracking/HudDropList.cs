namespace MapleTracker.Core.Tracking;

/// <summary>One row of the HUD's drop list: an item, how many were picked up, and how many were just added (lit).</summary>
public sealed record HudDropRow(string Item, long Count, long Added);

/// <param name="Rows">The rows to show, the most picked up first.</param>
/// <param name="MoreItems">Named items left out of <paramref name="Rows"/>.</param>
/// <param name="Total">Named items picked up, every row included.</param>
/// <param name="Unidentified">Picked up, but no name was read for certain (<see cref="DropLine.Known"/> false).</param>
public sealed record HudDrops(IReadOnlyList<HudDropRow> Rows, int MoreItems, long Total, long Unidentified);

/// <summary>
/// The HUD's drop list, the most picked up first and at most a few rows. An item whose count just went up is lit for
/// <see cref="LitFor"/> with how many were added, and is shown even when it isn't among the most picked up, so a
/// missed or double-counted drop shows while playing. Remembers the last counts: use one per HUD.
/// </summary>
public sealed class HudDropList
{
    public static readonly TimeSpan LitFor = TimeSpan.FromSeconds(4);

    private Dictionary<string, long> _counts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTimeOffset Since, long From)> _lit = new(StringComparer.OrdinalIgnoreCase);
    private long _total = -1;

    public HudDrops Update(IReadOnlyList<DropLine> drops, DateTimeOffset now, int maxRows)
    {
        var named = drops.Where(d => d.Known).ToList();
        var total = named.Sum(d => d.Count);
        var counts = named.GroupBy(d => d.Item, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(d => d.Count), StringComparer.OrdinalIgnoreCase);

        // The first look (at start, a recovered session's drops) and a new session light nothing.
        if (_total < 0 || total < _total)
        {
            _lit.Clear();
        }
        else
        {
            foreach (var (item, count) in counts)
            {
                var before = _counts.GetValueOrDefault(item);
                if (count <= before) continue;
                // Still lit: keep counting from where it was, so two quick pickups show +2.
                var from = _lit.TryGetValue(item, out var lit) && now - lit.Since < LitFor ? lit.From : before;
                _lit[item] = (now, from);
            }
        }
        foreach (var item in _lit.Where(l => now - l.Value.Since >= LitFor).Select(l => l.Key).ToList()) _lit.Remove(item);
        _counts = counts;
        _total = total;

        var ordered = counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var shown = ordered.Where(c => _lit.ContainsKey(c.Key)).Concat(ordered.Where(c => !_lit.ContainsKey(c.Key)))
            .Take(Math.Max(0, maxRows)).ToHashSet();
        var rows = ordered.Where(shown.Contains)
            .Select(c => new HudDropRow(c.Key, c.Value, _lit.TryGetValue(c.Key, out var lit) ? c.Value - lit.From : 0))
            .ToList();
        var unidentified = drops.Where(d => !d.Known).Sum(d => d.Count);
        return new HudDrops(rows, ordered.Count - rows.Count, total, unidentified);
    }
}
