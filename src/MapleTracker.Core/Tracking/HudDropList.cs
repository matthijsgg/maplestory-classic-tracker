namespace MapleTracker.Core.Tracking;

/// <summary>One row of the HUD's drop list: an item with its count and prices, and how many were just added (lit).</summary>
/// <param name="Line">Everything picked up under this name (<see cref="HudDropList.Combine"/>): what hovering the row shows.</param>
public sealed record HudDropRow(DropLine Line, long Added)
{
    public string Item => Line.Item;
    public long Count => Line.Count;
}

/// <param name="Rows">The rows to show, the most valuable first.</param>
/// <param name="Hidden">Named items left out of <paramref name="Rows"/>, the most valuable first.</param>
/// <param name="Total">Named items picked up, every row included.</param>
/// <param name="Unidentified">Picked up, but no name was read for certain (<see cref="DropLine.Known"/> false).</param>
/// <param name="Readings">What the unidentified drops were read as, the most picked up first.</param>
/// <param name="Last">The item whose count last went up; null until one does this session.</param>
public sealed record HudDrops(IReadOnlyList<HudDropRow> Rows, IReadOnlyList<DropLine> Hidden, long Total, long Unidentified,
    IReadOnlyList<DropLine> Readings, string? Last = null)
{
    public int MoreItems => Hidden.Count;
}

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
        var items = named.GroupBy(d => d.Item, StringComparer.OrdinalIgnoreCase).Select(g => Combine(g.ToList())).ToList();
        var counts = items.ToDictionary(d => d.Item, d => d.Count, StringComparer.OrdinalIgnoreCase);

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

        var readings = drops.Where(d => !d.Known).OrderByDescending(d => d.Count).ToList();
        var unidentified = readings.Sum(d => d.Count);
        var slots = Math.Max(0, maxRows - (unidentified > 0 ? 1 : 0));
        var ordered = items.OrderByDescending(d => d.Value ?? -1).ThenByDescending(d => d.Count)
            .ThenBy(d => d.Item, StringComparer.OrdinalIgnoreCase).ToList();
        var shown = ordered.Where(d => _lit.ContainsKey(d.Item)).Concat(ordered.Where(d => !_lit.ContainsKey(d.Item)))
            .Take(slots).Select(d => d.Item).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = ordered.Where(d => shown.Contains(d.Item))
            .Select(d => new HudDropRow(d, _lit.TryGetValue(d.Item, out var lit) ? d.Count - lit.From : 0))
            .ToList();
        return new HudDrops(rows, ordered.Where(d => !shown.Contains(d.Item)).ToList(), total, unidentified, readings, _last);
    }

    /// <summary>
    /// The lines of one item as one line: counts and values added up. A price known for only some of the lines counts
    /// for all of them (it is the same item), so a total divided by the count is always the price of one. No price on
    /// any line stays null.
    /// </summary>
    public static DropLine Combine(IReadOnlyList<DropLine> lines)
    {
        if (lines.Count == 1) return lines[0];
        var count = lines.Sum(d => d.Count);

        long? Total(Func<DropLine, long?> amount)
        {
            var priced = lines.Where(d => amount(d) is not null).ToList();
            var (sum, of) = (priced.Sum(amount), priced.Sum(d => d.Count));
            return priced.Count == 0 ? null : of == count || of == 0 ? sum : (long)Math.Round((double)sum!.Value / of * count);
        }

        return lines[0] with
        {
            Count = count,
            NpcValue = Total(d => d.NpcValue),
            FreeMarketValue = Total(d => d.FreeMarketValue),
            Value = Total(d => d.Value),
            IsConsumable = lines.Any(d => d.IsConsumable),
            Counted = lines.All(d => d.Counted),
            AtNpcForLackOfFm = lines.Any(d => d.AtNpcForLackOfFm),
            FreeMarketNote = lines.Select(d => d.FreeMarketNote).FirstOrDefault(n => n is not null),
        };
    }
}
