namespace MapleTracker.Core.Characters;

/// <summary>A job (class) as docs/shared-data/CONTRACT.md §7 lists it.</summary>
/// <param name="Key">What is stored and shared ("fighter").</param>
/// <param name="Name">As the status bar writes it ("Fighter").</param>
/// <param name="Spellings">Other ways the status bar may write it (first-job names still to be confirmed).</param>
/// <param name="Group">The job's branch ("warriors"); null for the beginner.</param>
/// <param name="Tier">0 beginner, 1 first job, 2 second, 3 third.</param>
public sealed record Job(string Key, string Name, IReadOnlyList<string> Spellings, string? Group, int Tier);

/// <summary>
/// The jobs (CONTRACT §7): the keys the tracker stores and shares, and the names the status bar writes. Used by the job reader to name
/// what it read, and by the sharing code to stamp and describe <c>job</c>. Text that matches none is no job: <see cref="Match"/> gives
/// null, never the nearest.
/// </summary>
public static class JobNames
{
    public static IReadOnlyList<Job> All { get; } =
    [
        new("beginner", "Beginner", [], null, 0),
        new("swordsman", "Swordsman", ["Swordman", "Warrior"], "warriors", 1),
        new("fighter", "Fighter", [], "warriors", 2),
        new("page", "Page", [], "warriors", 2),
        new("spearman", "Spearman", [], "warriors", 2),
        new("crusader", "Crusader", [], "warriors", 3),
        new("white-knight", "White Knight", [], "warriors", 3),
        new("dragon-knight", "Dragon Knight", [], "warriors", 3),
        new("magician", "Magician", [], "magicians", 1),
        new("fp-wizard", "Wizard (Fire,Poison)", ["Wizard (F/P)"], "magicians", 2),
        new("il-wizard", "Wizard (Ice,Lightning)", ["Wizard (I/L)"], "magicians", 2),
        new("cleric", "Cleric", [], "magicians", 2),
        new("fp-mage", "Mage (Fire,Poison)", ["Mage (F/P)"], "magicians", 3),
        new("il-mage", "Mage (Ice,Lightning)", ["Mage (I/L)"], "magicians", 3),
        new("priest", "Priest", [], "magicians", 3),
        new("archer", "Archer", ["Bowman"], "bowmen", 1),
        new("hunter", "Hunter", [], "bowmen", 2),
        new("crossbowman", "Crossbowman", [], "bowmen", 2),
        new("ranger", "Ranger", [], "bowmen", 3),
        new("sniper", "Sniper", [], "bowmen", 3),
        new("rogue", "Rogue", ["Thief"], "thieves", 1),
        new("assassin", "Assassin", [], "thieves", 2),
        new("bandit", "Bandit", [], "thieves", 2),
        new("hermit", "Hermit", [], "thieves", 3),
        new("chief-bandit", "Chief Bandit", [], "thieves", 3),
        new("pirate", "Pirate", [], "pirates", 1),
        new("brawler", "Brawler", [], "pirates", 2),
        new("gunslinger", "Gunslinger", [], "pirates", 2),
        new("marauder", "Marauder", [], "pirates", 3),
        new("outlaw", "Outlaw", [], "pirates", 3),
    ];

    /// <summary>The groups' keys and names, in the contract's order.</summary>
    public static IReadOnlyList<(string Key, string Name)> Groups { get; } =
        [("warriors", "Warriors"), ("magicians", "Magicians"), ("bowmen", "Bowmen"), ("thieves", "Thieves"), ("pirates", "Pirates")];

    private static readonly Dictionary<string, Job> ByKey = All.ToDictionary(j => j.Key, StringComparer.Ordinal);

    /// <summary>The job with this key; null for null or an unknown key (an old or newer file).</summary>
    public static Job? Get(string? key) => key is not null && ByKey.TryGetValue(key, out var job) ? job : null;

    /// <summary>The job's name as the game writes it ("Fighter"); null for an unknown key.</summary>
    public static string? NameOf(string? key) => Get(key)?.Name;

    /// <summary>
    /// The job that <paramref name="text"/> (OCR of the line above the character's name) is a reading of; null when it is none of them, or
    /// could be two. Compared on letters only (OCR may drop or add spaces, brackets and commas), ignoring case and the letters the OCR takes
    /// for one another (l, I, 1). One wrong letter is allowed in names of 6 letters or more ("Fightor", "Swordsrnan"), none in shorter
    /// ones ("Page", "Rogue": one letter off is too easily another word), and the closest must be nearer than the next.
    /// </summary>
    public static Job? Match(string? text)
    {
        var read = Letters(text);
        if (read.Length < 4 || read.Length > 30) return null;
        Job? best = null;
        int bestCost = int.MaxValue, second = int.MaxValue;
        foreach (var job in All)
            foreach (var spelling in job.Spellings.Prepend(job.Name))
            {
                var name = Letters(spelling);
                var cost = Cost(read, name);
                if (cost > Allowed(name)) continue;
                if (best?.Key == job.Key)
                {
                    bestCost = Math.Min(bestCost, cost);
                    continue;
                }
                if (cost < bestCost)
                    (second, bestCost, best) = (bestCost, cost, job);
                else if (cost < second)
                    second = cost;
            }
        return best is not null && second > bestCost ? best : null;
    }

    /// <summary>The wrong letters allowed: none in a short name, one in a longer one, two from 14 letters on ("wizardfirepoison").</summary>
    private static int Allowed(string name) => name.Length < 6 ? 0 : name.Length < 14 ? 1 : 2;

    /// <summary>The letters of the text, folded: lower case, and l, I, i, 1, | as one letter. Digits other than 1 are kept (they're wrong).</summary>
    internal static string Letters(string? text) =>
        new((text ?? "").Where(c => char.IsLetterOrDigit(c) || c == '|')
            .Select(c => c is 'l' or 'L' or 'I' or 'i' or '1' or '|' ? 'i' : c is '0' ? 'o' : char.ToLowerInvariant(c)).ToArray());

    /// <summary>Edit distance; "rn" read for "m" and "vv" for "w" cost one.</summary>
    private static int Cost(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        for (var j = 1; j <= b.Length; j++)
        {
            var v = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            if (i >= 2 && ((a[i - 2] == 'r' && a[i - 1] == 'n' && b[j - 1] == 'm') || (a[i - 2] == 'v' && a[i - 1] == 'v' && b[j - 1] == 'w')))
                v = Math.Min(v, d[i - 2, j - 1] + 1);
            d[i, j] = v;
        }
        return d[a.Length, b.Length];
    }
}
