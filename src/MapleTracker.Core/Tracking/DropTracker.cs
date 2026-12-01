using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Tracking;

public sealed record DropEntry(string Item, long Count, string? Tab, DateTimeOffset LastSeen);

/// <summary>
/// Counts items from pickup messages (best effort: a line can be missed while looting heavily).
/// Names are read imperfectly, so a reading counts towards an item it can be a reading of
/// (<see cref="FuzzyText.SameName"/>): '?' for characters that weren't recognised ("Tree Bran?", "??en Mushroo"),
/// or the start of the line hidden behind scenery ("Bran??"). The most complete spelling is shown.
/// </summary>
public sealed class DropTracker(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly List<DropEntry> _drops = [];

    public void Add(string item, long count, string? tab)
    {
        var name = item.Trim();
        if (name.Length == 0 || count <= 0) return;
        // An exact match first; else the item with the most pickups that this can be a reading of.
        var i = _drops.FindIndex(e => string.Equals(e.Item, name, StringComparison.OrdinalIgnoreCase));
        if (i < 0)
            i = _drops.Select((e, index) => (e, index))
                .Where(x => FuzzyText.SameName(x.e.Item, name, allowCutStart: true))
                .OrderByDescending(x => x.e.Count).Select(x => x.index).DefaultIfEmpty(-1).First();
        if (i < 0)
        {
            _drops.Add(new DropEntry(name, count, tab, _time.GetUtcNow()));
            return;
        }
        var e = _drops[i];
        _drops[i] = e with
        {
            Item = FuzzyText.Quality(name) > FuzzyText.Quality(e.Item) ? name : e.Item,
            Count = e.Count + count,
            LastSeen = _time.GetUtcNow(),
            Tab = tab is not null && FuzzyText.Unknown(tab) <= FuzzyText.Unknown(e.Tab) ? tab : e.Tab ?? tab,
        };
    }

    public IReadOnlyList<DropEntry> Entries =>
        _drops.OrderByDescending(e => e.LastSeen).ToList();
}
