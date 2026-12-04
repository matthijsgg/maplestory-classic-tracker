using MapleTracker.Core.GameData;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Readers;

/// <summary>
/// The potions' and food's icons from the game data, decoded for <see cref="QuickSlotIconMatcher"/>. The first time,
/// each one's details are asked for (in the background, one request a second, about 80 in all; cached for good per
/// build); icons are added as they arrive. Empty without game data.
/// </summary>
public sealed class SlotIconSource(Func<GameDataStore?> data)
{
    private readonly Dictionary<int, SlotIcon?> _decoded = new();
    private GameDataStore? _store;
    private List<SlotIcon> _icons = [];

    /// <summary>Whether every consumable's icon is in (or known to have none).</summary>
    public bool Complete { get; private set; }

    public async Task<IReadOnlyList<SlotIcon>> GetAsync()
    {
        if (data() is not { } store) return [];
        if (!ReferenceEquals(store, _store))
        {
            _store = store;
            _decoded.Clear();
            _icons = [];
            Complete = false;
        }
        if (Complete) return _icons;
        var added = false;
        var waiting = false;
        foreach (var item in store.Items.Where(i => i.IsConsumable))
        {
            if (_decoded.ContainsKey(item.Id)) continue;
            if (store.ItemDetail(item.Id) is not { } detail)
            {
                waiting = true;
                continue;
            }
            _decoded[item.Id] = detail.Icon is { } png && await Frame.FromPngAsync(png) is { } image ? new SlotIcon(item.Name, image) : null;
            added = true;
        }
        if (added) _icons = _decoded.Values.OfType<SlotIcon>().ToList();
        Complete = !waiting;
        return _icons;
    }
}
