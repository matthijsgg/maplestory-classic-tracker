using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Party;

/// <summary>
/// Your level and every lit member's at a kill. Only when all are known: with one unknown, the known ones rule nothing out
/// (each may be AFK, and the unknown one can have any level), so the estimate of <see cref="PartyNaming"/> stays.
/// Immutable, and the same object for as long as nothing changes. Kept in memory with the kills only: never saved, logged or part of a snapshot.
/// </summary>
internal sealed class PartyLevels
{
    /// <summary>
    /// How many kills in a row are looked at together to see which sets can have been eligible over a stretch. Someone AFK
    /// (or back) for fewer kills than this may go unnoticed there.
    /// </summary>
    public const int Window = 20;

    /// <summary>Kills of a window that may not fit: a misread amount mustn't rule out the right set.</summary>
    private const int WindowMisfits = (int)(PartyShare.MaxMisfits * Window);

    /// <summary>
    /// Someone AFK for at least this many kills in a row is allowed for in the damage figures. Being idle for 10 s is enough to
    /// get no share, so short breaks are common; for the first few kills of one the figures can be a little off.
    /// </summary>
    public const int ShortestBreak = 5;

    private readonly string _key;

    // Per set of members (bit i: Lit[i]) your level ÷ all levels, and the same if every one of them has gained a level
    // since. Set 0 (nobody) is never used: the kills are shared.
    private readonly double[] _r, _rLevelled;

    private PartyLevels(int you, IReadOnlyList<PartyMemberState> lit, string key)
    {
        You = you;
        Lit = lit;
        _key = key;
        _r = Rs(0);
        _rLevelled = Rs(1);

        double[] Rs(int gained) => Enumerable.Range(0, 1 << lit.Count)
            .Select(set => PartyShare.R(you, lit.Where((_, i) => (set & (1 << i)) != 0).Select(m => m.Level!.Value + gained))).ToArray();
    }

    public int You { get; }

    /// <summary>The other members on your map, by id.</summary>
    public IReadOnlyList<PartyMemberState> Lit { get; }

    /// <summary>The levels as the panel shows them now: <paramref name="previous"/> itself when nothing changed, null when a level isn't known.</summary>
    public static PartyLevels? From(PartyPanelState panel, PartyLevels? previous)
    {
        if (panel is not { YourLevel: { } you and > 0, Others: { } others }) return null;
        var lit = others.Where(m => m.Lit).OrderBy(m => m.Id, StringComparer.Ordinal).ToList();
        if (lit.Count is 0 or > 5 || lit.Any(m => m.Level is null)) return null;
        var key = you + ";" + string.Join(";", lit.Select(m => $"{m.Id}:{m.Level}"));
        return previous?._key == key ? previous : new PartyLevels(you, lit, key);
    }

    public static bool Same(PartyLevels? a, PartyLevels? b) => ReferenceEquals(a, b) || a is not null && a._key == b?._key;

    /// <summary>
    /// Whether a mob can give this share with these members eligible. <paramref name="levelled"/>: also when any of them
    /// gained a level since theirs was typed, which nobody sees at once; without that, one level more gave wrong names.
    /// </summary>
    private bool Gives(long amount, double mobExp, int set, bool levelled) =>
        amount >= PartyShare.Band(mobExp, levelled ? _rLevelled[set] : _r[set]).Low && amount <= PartyShare.Band(mobExp, _r[set]).High;

    /// <summary>The different r of these sets (bits as in <see cref="Eligible(IReadOnlyList{long}, IReadOnlyList{double}, bool)"/>).</summary>
    public IReadOnlyList<double> Rs(uint sets) =>
        Enumerable.Range(1, _r.Length - 1).Where(set => (sets & (1u << set)) != 0).Select(set => _r[set]).Distinct().ToList();

    /// <summary>
    /// Whether a mob can give this share, whoever of the members was eligible. All sets count, also those the kills around
    /// speak against: someone AFK for a kill or two leaves no trace, and ruling sets out gave wrong names then.
    /// </summary>
    public bool CanGive(long amount, double mobExp) => Enumerable.Range(1, _r.Length - 1).Any(set => Gives(amount, mobExp, set, levelled: true));

    /// <summary>
    /// Per kill (all of one stretch, in order), every set of members that can have been eligible, as bits (bit s: set s, whose
    /// bit i is <see cref="Lit"/>[i]). 0: none can, so a level is wrong.
    /// <para>
    /// Who is eligible changes when someone goes AFK, which the panel doesn't show. So a set stays possible for a kill when
    /// it fits any <see cref="Window"/> kills in a row around it: also next to a change, one of those lies on the kill's own side.
    /// </para>
    /// </summary>
    /// <param name="levelled">Allow for a level gained since: see <see cref="Gives"/>.</param>
    public uint[] Eligible(IReadOnlyList<long> amounts, IReadOnlyList<double> mobExp, bool levelled) =>
        Eligible(Fits(amounts, mobExp, levelled), Window, WindowMisfits);

    /// <summary>
    /// The same for the damage figures: also the sets that fit only <see cref="ShortestBreak"/> kills in a row, all of them. A kill
    /// that fits no set (misread) rules nothing out for those around it.
    /// </summary>
    public uint[] EligibleBriefly(IReadOnlyList<long> amounts, IReadOnlyList<double> mobExp) =>
        Eligible(Fits(amounts, mobExp, levelled: false).Select(f => f == 0 ? uint.MaxValue : f).ToArray(), ShortestBreak, 0);

    /// <summary>Per kill, the sets with which some mob gives its amount.</summary>
    private uint[] Fits(IReadOnlyList<long> amounts, IReadOnlyList<double> mobExp, bool levelled)
    {
        var known = new Dictionary<long, uint>();
        foreach (var amount in amounts.Distinct())
        {
            var sets = 0u;
            for (var set = 1; set < _r.Length; set++)
                if (mobExp.Any(e => Gives(amount, e, set, levelled))) sets |= 1u << set;
            known[amount] = sets;
        }
        return amounts.Select(a => known[a]).ToArray();
    }

    private uint[] Eligible(uint[] fits, int window, int allowed)
    {
        var n = fits.Length;
        window = Math.Min(window, n);
        var misfits = new int[_r.Length];
        var next = new int[_r.Length]; // the first kill the set isn't marked for yet
        var possible = new uint[n];
        for (var i = 0; i < n; i++)
        for (var set = 1; set < _r.Length; set++)
        {
            if ((fits[i] & (1u << set)) == 0) misfits[set]++;
            if (i >= window && (fits[i - window] & (1u << set)) == 0) misfits[set]--;
            if (i < window - 1 || misfits[set] > allowed) continue;
            for (var k = Math.Max(next[set], i - window + 1); k <= i; k++) possible[k] |= 1u << set;
            next[set] = i + 1;
        }
        return possible;
    }
}
