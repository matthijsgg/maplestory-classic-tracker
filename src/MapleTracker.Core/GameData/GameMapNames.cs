using MapleTracker.Core.Parsing;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.GameData;

/// <summary>
/// One build's map names, to turn a saved minimap reading ("Dunoeon: Ant Tunnel I", "Victoria Road: The Rain-Forest East of He")
/// into the build's own name for the map ("Ant Tunnel I"): the name shared totals know maps by (docs/shared-data/CONTRACT.md,
/// section 0). The street is never part of the result; maps of one name in several streets are one name.
/// </summary>
public sealed class GameMapNames
{
    /// <summary>Known letters a cut-off reading needs before it may be taken for the one name it starts.</summary>
    public const int MinCutOffKey = 8;

    private readonly List<(string Name, string Key, string[] StreetKeys)> _names;
    private readonly Dictionary<string, List<int>> _byKey = new(StringComparer.Ordinal);
    private readonly List<string> _streetKeys;

    public GameMapNames(string build, IEnumerable<GameMapInfo> maps)
    {
        Build = build;
        _names = maps.Where(m => m.Name.Trim().Length > 0)
            .GroupBy(m => m.Name.Trim(), StringComparer.Ordinal)
            .Select(g => (g.Key, MapNames.Key(g.Key), g.Select(m => MapNames.Key(m.StreetName)).Where(k => k.Length > 0).Distinct().ToArray()))
            .Where(n => n.Item2.Length > 0)
            .OrderBy(n => n.Item1, StringComparer.Ordinal).ToList();
        for (var i = 0; i < _names.Count; i++)
        {
            if (!_byKey.TryGetValue(_names[i].Key, out var list)) _byKey[_names[i].Key] = list = [];
            list.Add(i);
        }
        _streetKeys = _names.SelectMany(n => n.StreetKeys).Distinct().ToList();
    }

    /// <summary>The game data build these names are from (<see cref="GameDataStore.Version"/>).</summary>
    public string Build { get; }

    /// <summary>
    /// The build's name for a saved reading, or null when it can't be told for sure (then the record isn't shared).
    /// <list type="number">
    /// <item>The street is split off at the first ':' (or ';'); without one, the reading is tried whole and after its first
    /// one to three words when they read as a street ("Victoria Road Henesys").</item>
    /// <item>A name equal but for spaces, case and l/I/1 (<see cref="MapNames.Key"/>) is it.</item>
    /// <item>Else the closest name within about one letter in six. Another name only one letter further makes it too close to
    /// call ("Ant Tunnel": I or II), unless the closest is one name as long as the reading ("Henesys Huntino Ground I": only
    /// letters misread); names equally close are told apart by the street, if it fits only one.</item>
    /// <item>Else, only for a reading of <see cref="MinCutOffKey"/> letters or more: the one name it is the start of (the minimap
    /// cuts long names off: "The Rain-Forest East of He"). The start of two names is left out.</item>
    /// </list>
    /// "Unknown map" is never a map. When the ways of splitting give different names, none is taken.
    /// </summary>
    public string? Canonical(string reading)
    {
        reading = reading.Trim();
        if (reading.Length == 0 || reading == KillTracker.UnknownMap) return null;
        if (reading.IndexOfAny([':', ';']) < 0 && _byKey.ContainsKey(MapNames.Key(reading))) return Match(null, reading); // a bare name as it is
        var found = Splits(reading).Select(s => Match(s.Street, s.Name)).Where(n => n is not null).Distinct().ToList();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>
    /// Only the sure part of <see cref="Canonical"/>, for names written by other clients: a name of this build as it is, or
    /// "Street: Name" with a name equal to one but for spaces, case and l/I/1. No OCR guessing.
    /// </summary>
    public string? Exact(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == KillTracker.UnknownMap) return null;
        var colon = name.IndexOf(':');
        var (street, bare) = colon > 0 ? (name[..colon], name[(colon + 1)..]) : ((string?)null, name);
        return ByKey(MapNames.Key(bare), street is null ? null : MapNames.Key(street));
    }

    private IEnumerable<(string? Street, string Name)> Splits(string reading)
    {
        var colon = reading.IndexOfAny([':', ';']);
        if (colon >= 0)
        {
            yield return (colon > 0 ? reading[..colon] : null, reading[(colon + 1)..]);
            yield break;
        }
        yield return (null, reading);
        var words = reading.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var k = 1; k <= 3 && k < words.Length; k++)
        {
            var street = string.Join(' ', words[..k]);
            if (StreetFits(MapNames.Key(street))) yield return (street, string.Join(' ', words[k..]));
        }
    }

    private bool StreetFits(string streetKey) =>
        streetKey.Length >= 4 && _streetKeys.Any(s => FuzzyText.Distance(streetKey, s) <= streetKey.Length / 4);

    private string? Match(string? street, string name)
    {
        var key = MapNames.Key(name);
        if (key.Length < 3 || _names.Count == 0) return null;
        var streetKey = street is null ? null : MapNames.Key(street);
        if (_byKey.ContainsKey(key)) return ByKey(key, streetKey);

        // Close: within about one letter in six.
        var tolerance = key.Length / 6;
        var distances = _names.Select(n => FuzzyText.Distance(key, n.Key)).ToList();
        var best = distances.Min();
        if (best <= tolerance)
        {
            var closest = Enumerable.Range(0, _names.Count).Where(i => distances[i] == best).ToList();
            // Another name only one letter further (within the tolerance or not) is too close to call, unless the closest has
            // as many letters as the reading (letters misread, none lost): "Ant Tunnel" may be I or II, "Huntino Ground I" is I.
            if (distances.Contains(best + 1) && !(closest is [var one] && _names[one].Key.Length == key.Length)) return null;
            return OneOf(closest, streetKey);
        }

        // Cut off: the start of exactly one name.
        if (key.Length < MinCutOffKey) return null;
        var starts = new List<int>();
        for (var i = 0; i < _names.Count; i++)
            if (_names[i].Key.Length > key.Length && StartDistance(key, _names[i].Key) <= tolerance) starts.Add(i);
        return starts.Count == 1 ? _names[starts[0]].Name : null;
    }

    /// <summary>How far a reading is from the start of a longer name, cut where it fits best (a letter more or less).</summary>
    private static int StartDistance(string key, string name)
    {
        var best = int.MaxValue;
        for (var j = Math.Max(1, key.Length - 1); j <= Math.Min(name.Length - 1, key.Length + 1); j++)
            best = Math.Min(best, FuzzyText.Distance(key, name[..j]));
        return best;
    }

    private string? ByKey(string key, string? streetKey) =>
        _byKey.TryGetValue(key, out var same) ? OneOf(same, streetKey) : null;

    /// <summary>The one name of these; several are told apart by the street, when it fits the streets of exactly one.</summary>
    private string? OneOf(List<int> names, string? streetKey)
    {
        if (names.Count == 1) return _names[names[0]].Name;
        if (string.IsNullOrEmpty(streetKey)) return null;
        var scored = names.Select(i => (Index: i, Street: _names[i].StreetKeys.Select(s => FuzzyText.Distance(streetKey, s)).DefaultIfEmpty(int.MaxValue).Min()))
            .Where(x => x.Street <= streetKey.Length / 4).ToList();
        if (scored.Count == 0) return null;
        var best = scored.Min(x => x.Street);
        return scored.Where(x => x.Street == best).ToList() is [var one] ? _names[one.Index].Name : null;
    }
}
