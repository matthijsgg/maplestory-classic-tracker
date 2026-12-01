namespace MapleTracker.Core.Tracking;

public sealed record DropEntry(string Item, long Count, string? Tab, DateTimeOffset LastSeen);

/// <summary>Counts items from pickup messages (best effort: a line can be missed while looting heavily).</summary>
public sealed class DropTracker(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, DropEntry> _drops = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string item, long count, string? tab)
    {
        var name = item.Trim();
        if (name.Length == 0 || count <= 0) return;
        _drops[name] = _drops.TryGetValue(name, out var e)
            ? e with { Count = e.Count + count, LastSeen = _time.GetUtcNow(), Tab = tab ?? e.Tab }
            : new DropEntry(name, count, tab, _time.GetUtcNow());
    }

    public IReadOnlyList<DropEntry> Entries =>
        _drops.Values.OrderByDescending(e => e.LastSeen).ToList();
}
