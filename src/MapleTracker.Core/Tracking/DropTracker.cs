using MapleTracker.Core.Parsing;

namespace MapleTracker.Core.Tracking;

/// <param name="Known">The name is a real item name (snapped to the known names, <see cref="ItemNameMatcher"/>), not just as read.</param>
public sealed record DropEntry(string Item, long Count, string? Tab, DateTimeOffset LastSeen, bool Known = false)
{
    /// <summary>How many pickup messages <see cref="Count"/> came from: one message can be several of an item.</summary>
    public long Pickups { get; init; } = 1;
}

/// <summary>
/// Counts items from pickup messages (best effort: a line can be missed while looting heavily).
/// Names are read imperfectly, so a reading counts towards an item it can be a reading of
/// (<see cref="FuzzyText.SameName"/>): '?' for characters that weren't recognised ("Tree Bran?", "??en Mushroo"),
/// or the start of the line hidden behind scenery ("Bran??", or inside a word: "iece" when only one item of the session
/// ends like that). The most complete spelling is shown, unless the line has a known name: that one stays.
/// </summary>
public sealed class DropTracker(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly List<DropEntry> _drops = [];

    /// <param name="known">Whether <paramref name="item"/> is a real item name rather than a reading.</param>
    public void Add(string item, long count, string? tab, bool known = false)
    {
        var name = item.Trim();
        if (name.Length == 0 || count <= 0) return;
        // An exact match first; else the item with the most pickups that this can be a reading of.
        var i = _drops.FindIndex(e => string.Equals(e.Item, name, StringComparison.OrdinalIgnoreCase));
        // A known name doesn't join another known item that it merely looks like ("Snail Shell" isn't "Red Snail Shell").
        if (i < 0)
            i = _drops.Select((e, index) => (e, index))
                .Where(x => !(known && x.e.Known) && FuzzyText.SameName(x.e.Item, name, allowCutStart: true))
                .OrderByDescending(x => x.e.Count).Select(x => x.index).DefaultIfEmpty(-1).First();
        // A reading cut inside a word ("iece", "s Leg") joins the one item of this session it can be the end of.
        if (i < 0 && !known && _drops.Select((e, index) => (e, index)).Where(x => FuzzyText.EndOf(name, x.e.Item)).ToList() is [var only])
            i = only.index;
        // A reading with a letter or two wrong ("Oranqe Potiorr", "Blate"): the one item of this session it is closest to
        // (2026-12-06: such readings were listed as items of their own).
        if (i < 0 && !known && ItemNameMatcher.SnapAmong(name, _drops.Select(e => e.Item)) is { } close)
            i = _drops.FindIndex(e => string.Equals(e.Item, close, StringComparison.OrdinalIgnoreCase));
        if (i < 0)
        {
            _drops.Add(new DropEntry(name, count, tab, _time.GetUtcNow(), known));
            return;
        }
        var e = _drops[i];
        _drops[i] = e with
        {
            Item = e.Known ? e.Item : known || FuzzyText.Quality(name) > FuzzyText.Quality(e.Item) ? name : e.Item,
            Known = e.Known || known,
            Count = e.Count + count,
            Pickups = e.Pickups + 1,
            LastSeen = _time.GetUtcNow(),
            Tab = tab is not null && FuzzyText.Unknown(tab) <= FuzzyText.Unknown(e.Tab) ? tab : e.Tab ?? tab,
        };
    }

    /// <summary>
    /// Gives items still listed as read (not <see cref="DropEntry.Known"/>) the real name <paramref name="realName"/>
    /// finds for them, joining the item of that name if there is one. Returns what was renamed: reading → real name.
    /// </summary>
    public IReadOnlyDictionary<string, string> Resolve(Func<string, string?> realName)
    {
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = _drops.Count - 1; i >= 0; i--)
        {
            var e = _drops[i];
            if (e.Known || realName(e.Item) is not { } real) continue;
            renamed[e.Item] = real;
            _drops.RemoveAt(i);
            var j = _drops.FindIndex(x => string.Equals(x.Item, real, StringComparison.OrdinalIgnoreCase));
            if (j < 0)
            {
                _drops.Add(e with { Item = real, Known = true });
                continue;
            }
            var into = _drops[j];
            _drops[j] = into with
            {
                Known = true, Count = into.Count + e.Count, Pickups = into.Pickups + e.Pickups, LastSeen = into.LastSeen > e.LastSeen ? into.LastSeen : e.LastSeen,
                Tab = into.Tab ?? e.Tab,
            };
        }
        return renamed;
    }

    public IReadOnlyList<DropEntry> Entries =>
        _drops.OrderByDescending(e => e.LastSeen).ToList();
}
