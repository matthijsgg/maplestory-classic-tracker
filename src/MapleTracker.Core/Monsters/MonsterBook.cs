using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using MapleTracker.Core.Parsing;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Monsters;

/// <summary>A monster from the user's list: the EXP it gives a solo player, and the items it drops.</summary>
public sealed record Monster(string Name, long Exp, IReadOnlyList<string> Drops);

/// <summary>One monster read from a CSV. Null Exp, or no drops: the file leaves them as they were.</summary>
/// <param name="Line">The first line it was on (1 is the header), for messages.</param>
public sealed record MonsterCsvRow(int Line, string Name, long? Exp, IReadOnlyList<string> Drops);

/// <param name="Problems">Lines that were skipped or cells that were ignored, as "line 5: …".</param>
public sealed record MonsterCsvResult(IReadOnlyList<MonsterCsvRow> Rows, IReadOnlyList<string> Problems);

/// <summary>
/// The monster list as a CSV file. Columns, in any order, with a header row:
/// <list type="bullet">
/// <item><c>Name</c> (required): the monster's name.</item>
/// <item><c>Exp</c>: the EXP one kill gives a solo player, without events (needed for a monster not known yet).</item>
/// <item><c>Drops</c>: item names separated by <c>|</c>. A monster may also take several lines, one drop each; its
/// drops are then added up.</item>
/// </list>
/// Other columns (level, HP, drop chances) are ignored. Separators and numbers as in <see cref="PriceCsv"/>.
/// </summary>
public static class MonsterCsv
{
    public const string NameColumn = "Name", ExpColumn = "Exp", DropsColumn = "Drops";

    private static readonly string[] NameKeys = ["name", "monster", "mob", "monstername"];
    private static readonly string[] ExpKeys = ["exp", "experience", "xp"];
    private static readonly string[] DropKeys = ["drops", "drop", "items", "item", "itemdrops"];

    /// <summary>Separates drops inside one cell.</summary>
    private static readonly char[] DropSeparators = ['|', ';'];

    public static MonsterCsvResult Parse(string text)
    {
        var problems = new List<string>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var headerIndex = Array.FindIndex(lines, l => l.Trim().Length > 0);
        if (headerIndex < 0) return new MonsterCsvResult([], ["the file is empty"]);

        var separator = PriceCsv.Separator(lines[headerIndex]);
        var header = PriceCsv.Split(lines[headerIndex], separator).Select(PriceCsv.Key).ToList();
        var name = header.FindIndex(h => NameKeys.Contains(h));
        var exp = header.FindIndex(h => ExpKeys.Contains(h));
        var drops = header.FindIndex(h => DropKeys.Contains(h));
        if (name < 0)
            return new MonsterCsvResult([],
                [$"line {headerIndex + 1}: no \"{NameColumn}\" column; the first line must name the columns ({NameColumn},{ExpColumn},{DropsColumn})"]);

        // Lines of one monster are joined, in the order the monsters first appear.
        var order = new List<string>();
        var byName = new Dictionary<string, (int Line, long? Exp, List<string> Drops)>(StringComparer.OrdinalIgnoreCase);
        for (var i = headerIndex + 1; i < lines.Length; i++)
        {
            if (lines[i].Trim().Length == 0) continue;
            var line = i + 1;
            var cells = PriceCsv.Split(lines[i], separator);
            var monster = PriceCsv.Cell(cells, name).Trim();
            if (monster.Length == 0)
            {
                problems.Add($"line {line}: no name, skipped");
                continue;
            }
            var value = PriceCsv.Number(PriceCsv.Cell(cells, exp), ExpColumn, "EXP", line, problems);
            var items = PriceCsv.Cell(cells, drops).Split(DropSeparators)
                .Select(d => d.Trim()).Where(d => d.Length > 0).ToList();

            if (!byName.TryGetValue(monster, out var known))
            {
                order.Add(monster);
                byName[monster] = (line, value, items.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
                continue;
            }
            if (value is { } v && known.Exp is { } k && v != k)
                problems.Add($"line {line}: {monster} has Exp {k} on line {known.Line}; {v} ignored");
            foreach (var item in items)
                if (!known.Drops.Contains(item, StringComparer.OrdinalIgnoreCase)) known.Drops.Add(item);
            byName[monster] = known with { Exp = known.Exp ?? value };
        }

        var rows = order.Select(n => (Name: n, Data: byName[n]))
            .Select(x => new MonsterCsvRow(x.Data.Line, x.Name, x.Data.Exp, x.Data.Drops)).ToList();
        return new MonsterCsvResult(rows, problems);
    }

    /// <summary>The CSV for these monsters: one line each, drops joined with " | ".</summary>
    public static string Write(IEnumerable<Monster> monsters, char separator = ',')
    {
        var sb = new StringBuilder();
        sb.Append(NameColumn).Append(separator).Append(ExpColumn).Append(separator).Append(DropsColumn).Append("\r\n");
        foreach (var m in monsters.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            sb.Append(PriceCsv.Quote(m.Name, separator)).Append(separator).Append(m.Exp).Append(separator)
                .Append(PriceCsv.Quote(string.Join(" | ", m.Drops), separator)).Append("\r\n");
        return sb.ToString();
    }
}

/// <summary>
/// The user's monster list (%APPDATA%\maplestory-classic-tracker\monsters.json, never uploaded), and which of its
/// monsters live on a map. The list has no maps, so that is worked out from what happened there this session:
/// <list type="bullet">
/// <item>items looted on the map that only a few monsters drop (at most <see cref="MaxDroppers"/>): those monsters;</item>
/// <item>EXP amounts seen at least <see cref="MinRepeats"/> times without a party: the monster giving exactly that
/// EXP. When several do, the ones a drop already pointed to; else all of them, and the kill stays unnamed.</item>
/// </list>
/// Read from the tracker's thread while the settings window imports: each change swaps in a new list.
/// </summary>
public sealed class MonsterBook
{
    /// <summary>An item dropped by more monsters than this (potions, ores) says nothing about which live on a map.</summary>
    public const int MaxDroppers = 3;

    /// <summary>An EXP amount seen this often on a map points to the monster that gives it.</summary>
    public const int MinRepeats = 2;

    private sealed class State(IReadOnlyList<Monster> monsters)
    {
        public readonly IReadOnlyList<Monster> Monsters = monsters;

        public readonly Dictionary<string, List<Monster>> ByDrop = monsters
            .SelectMany(m => m.Drops.Select(d => (Drop: d, Monster: m)))
            .GroupBy(x => x.Drop, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Monster).Distinct().ToList(), StringComparer.OrdinalIgnoreCase);

        public readonly Dictionary<long, List<Monster>> ByExp =
            monsters.GroupBy(m => m.Exp).ToDictionary(g => g.Key, g => g.ToList());

        /// <summary>Looted names (read imperfectly) → the monsters dropping that item. Names repeat every second.</summary>
        public readonly ConcurrentDictionary<string, IReadOnlyList<Monster>> Droppers = new(StringComparer.OrdinalIgnoreCase);
    }

    private volatile State _state = new([]);

    public event Action? Changed;

    public IReadOnlyList<Monster> All => _state.Monsters;

    public Monster? Get(string name) =>
        _state.Monsters.FirstOrDefault(m => string.Equals(m.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Adds the file's monsters, or updates those already known: the Exp it gives, and its drops when it lists any.
    /// A new monster without Exp is left out.
    /// </summary>
    public (int Added, int Updated, IReadOnlyList<string> Skipped) Import(IEnumerable<MonsterCsvRow> rows)
    {
        var list = _state.Monsters.ToList();
        int added = 0, updated = 0;
        var skipped = new List<string>();
        foreach (var r in rows)
        {
            var i = list.FindIndex(m => string.Equals(m.Name, r.Name, StringComparison.OrdinalIgnoreCase));
            if (i < 0)
            {
                if (r.Exp is not { } exp)
                {
                    skipped.Add($"line {r.Line}: {r.Name} has no Exp, skipped");
                    continue;
                }
                list.Add(new Monster(r.Name, exp, r.Drops));
                added++;
                continue;
            }
            var old = list[i];
            var now = old with
            {
                Exp = r.Exp ?? old.Exp,
                Drops = r.Drops.Count > 0 ? r.Drops : old.Drops,
            };
            if (now.Exp != old.Exp || !now.Drops.SequenceEqual(old.Drops, StringComparer.OrdinalIgnoreCase)) updated++;
            list[i] = now;
        }
        Replace(list);
        return (added, updated, skipped);
    }

    public void Clear() => Replace([]);

    private void Replace(IReadOnlyList<Monster> monsters)
    {
        _state = new State(monsters);
        Changed?.Invoke();
    }

    /// <summary>The monsters that live on a map, for naming its kills; null when nothing points to any.</summary>
    /// <param name="looted">The names of the items looted there (as read).</param>
    /// <param name="amounts">The EXP amounts of kills there not shared with a party, and how often each was seen.</param>
    public IReadOnlyList<MobInfo>? OnMap(IEnumerable<string> looted, IReadOnlyDictionary<long, long> amounts)
    {
        var s = _state;
        if (s.Monsters.Count == 0) return null;
        var found = new HashSet<Monster>();
        foreach (var item in looted)
        {
            var droppers = s.Droppers.GetOrAdd(item, name => Droppers(s, name));
            if (droppers.Count is > 0 and <= MaxDroppers) found.UnionWith(droppers);
        }
        var byDrops = found.ToList();
        foreach (var (amount, count) in amounts)
        {
            if (count < MinRepeats || !s.ByExp.TryGetValue(amount, out var giving)) continue;
            var pointed = giving.Where(byDrops.Contains).ToList();
            found.UnionWith(pointed.Count > 0 ? pointed : giving);
        }
        return found.Count == 0
            ? null
            : found.OrderBy(m => m.Exp).ThenBy(m => m.Name).Select(m => new MobInfo(m.Name, m.Exp)).ToList();
    }

    /// <summary>The monsters dropping an item read as <paramref name="name"/>: by its exact name, else every item it can be a reading of.</summary>
    private static IReadOnlyList<Monster> Droppers(State s, string name)
    {
        if (s.ByDrop.TryGetValue(name.Trim(), out var exact)) return exact;
        return s.ByDrop.Where(kv => FuzzyText.SameName(kv.Key, name, allowCutStart: true))
            .SelectMany(kv => kv.Value).Distinct().ToList();
    }

    public static MonsterBook Load(string path)
    {
        var book = new MonsterBook();
        if (!File.Exists(path)) return book;
        try
        {
            var monsters = JsonSerializer.Deserialize<List<Monster>>(File.ReadAllText(path)) ?? [];
            book._state = new State(monsters.Where(m => !string.IsNullOrWhiteSpace(m.Name))
                .Select(m => m with { Drops = m.Drops ?? [] }).ToList());
        }
        catch (JsonException)
        {
            // Corrupt file: start empty rather than crash.
        }
        return book;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_state.Monsters.OrderBy(m => m.Name).ToList(),
            new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
    }
}
