namespace MapleTracker.Core.Tracking;

/// <summary>One row of the HUD's drop list: an item, how many were picked up, and how many were just added (lit).</summary>
public sealed record HudDropRow(string Item, long Count, long Added);

/// <param name="Rows">The rows to show, the most valuable first.</param>
/// <param name="MoreItems">Named items left out of <paramref name="Rows"/>.</param>
/// <param name="Total">Named items picked up, every row included.</param>
/// <param name="Unidentified">Picked up, but no name was read for certain (<see cref="DropLine.Known"/> false).</param>
/// <param name="Last">The item whose count last went up; null until one does this session.</param>
public sealed record HudDrops(IReadOnlyList<HudDropRow> Rows, int MoreItems, long Total, long Unidentified, string? Last = null);

/// <summary>
/// The HUD's drop list, the most valuable stack first (count × price, <see cref="DropLine.Value"/>; unpriced items last,
/// the most picked up first), as in the Drops section, and at most a few rows. An item whose count just went up is lit for
/// <see cref="LitFor"/> with how many were added, and is shown even when it isn't among the most valuable, so a
/// missed or double-counted drop shows while playing. Unidentified drops take one of the rows when there are any.
/// Remembers the last counts: use one per HUD.
/// </summary>
public sealed class HudDropList
{
    public static readonly TimeSpan LitFor = TimeSpan.FromSeconds(4);

    private Dictionary<string, long> _counts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTimeOffset Since, long From)> _lit = new(StringComparer.OrdinalIgnoreCase);
    private long _total = -1;
    private string? _last;

    public HudDrops Update(IReadOnlyList<DropLine> drops, DateTimeOffset now, int maxRows)
    {
        var named = drops.Where(d => d.Known).ToList();
        var total = named.Sum(d => d.Count);
        var counts = named.GroupBy(d => d.Item, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(d => d.Count), StringComparer.OrdinalIgnoreCase);

        // Null when no line of the item has a price.
        var values = named.GroupBy(d => d.Item, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Any(d => d.Value is not null) ? g.Sum(d => d.Value) : null, StringComparer.OrdinalIgnoreCase);

        // The first look (at start, a recovered session's drops) and a new session light nothing.
        if (_total < 0 || total < _total)
        {
            _lit.Clear();
            _last = null;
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
                _last = item;
            }
        }
        foreach (var item in _lit.Where(l => now - l.Value.Since >= LitFor).Select(l => l.Key).ToList()) _lit.Remove(item);
        _counts = counts;
        _total = total;

        var unidentified = drops.Where(d => !d.Known).Sum(d => d.Count);
        var slots = Math.Max(0, maxRows - (unidentified > 0 ? 1 : 0));
        var ordered = counts.OrderByDescending(c => values[c.Key] ?? -1).ThenByDescending(c => c.Value)
            .ThenBy(c => c.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var shown = ordered.Where(c => _lit.ContainsKey(c.Key)).Concat(ordered.Where(c => !_lit.ContainsKey(c.Key)))
            .Take(slots).ToHashSet();
        var rows = ordered.Where(shown.Contains)
            .Select(c => new HudDropRow(c.Key, c.Value, _lit.TryGetValue(c.Key, out var lit) ? c.Value - lit.From : 0))
            .ToList();
        return new HudDrops(rows, ordered.Count - rows.Count, total, unidentified, _last);
    }
}
