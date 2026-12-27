using MapleTracker.Core.Parsing;
using MapleTracker.Core.Party;

namespace MapleTracker.Core.Tracking;

/// <summary>A monster that lives on a map, with the EXP it gives a solo player (from the game data).</summary>
public sealed record MobInfo(string Name, long Exp)
{
    /// <summary>
    /// The ids of the maps it lives on, of those a minimap reading may be. A reading can fit several maps of one name;
    /// the kills then tell which (<see cref="KillTracker"/>). Empty when not known. Not part of equality.
    /// </summary>
    public IReadOnlyList<int> Maps { get; init; } = [];

    public bool Equals(MobInfo? other) => other is not null && Name == other.Name && Exp == other.Exp;

    public override int GetHashCode() => HashCode.Combine(Name, Exp);
}

/// <summary>
/// Whether a kill's EXP was shared with the party (docs/PARTY-EXP-PLAN.md, 3.1). It never changes whether a kill
/// counts, only how it is named, grouped and used to estimate missed kills.
/// </summary>
public enum KillRegime
{
    /// <summary>Can't tell (yet).</summary>
    Unknown,

    /// <summary>No other party member could share: the mob's full EXP (× an event multiplier).</summary>
    Solo,

    /// <summary>Shared with at least one other party member: share + party bonus, different for every kill.</summary>
    Shared,
}

/// <summary>The party panel under the minimap as read: its rows, and how many have a lit (red) HP bar.</summary>
/// <remarks>Your own row is always lit, so the other members on your map and channel are <see cref="LitOthers"/>.</remarks>
public sealed record PartyPanelState(int Members, int LitMembers)
{
    public int LitOthers => Math.Max(0, LitMembers - 1);

    /// <summary>Who the other rows are; null when that wasn't looked at. Without it, or without levels, only the counts are used.</summary>
    public IReadOnlyList<PartyMemberState>? Others { get; init; }

    /// <summary>Your level; null when not known for sure.</summary>
    public int? YourLevel { get; init; }

    /// <summary>Every lit row is recognised, so it is certain who is on the map.</summary>
    internal bool Recognised => Others is null || Others.Count(m => m.Lit) == LitOthers && Others.All(m => !m.Lit || m.Id is not null);
}

/// <summary>Another party member as the panel shows them now.</summary>
/// <param name="Id">The roster's id (<see cref="PartyRoster"/>); null when the row wasn't recognised this time.</param>
/// <param name="Lit">On your map and channel.</param>
/// <param name="Level">Null when not known.</param>
public sealed record PartyMemberState(string? Id, bool Lit, int? Level);

/// <summary>
/// For the "solo / party" indicator. <see cref="Regime"/>: of the latest kills. <see cref="Members"/> and
/// <see cref="LitOthers"/>: the party panel now, null when it isn't readable.
/// </summary>
public sealed record PartyStatus(KillRegime Regime, int? Members, int? LitOthers);

/// <summary>
/// One stretch of shared kills on a map with the same party (docs/PARTY-EXP-PLAN.md, 3.4), for sessions.jsonl.
/// <see cref="BonusPercent"/>: the party bonus read from the yellow lines, null when none was read.
/// <see cref="Floors"/>: share amounts that repeat exactly (kills where you did no damage).
/// </summary>
public sealed record PartyEpisode(string Map, int Kills, double? BonusPercent, IReadOnlyList<long> Floors, int? Members);

/// <summary>A counted kill as the tracker sees it now (for diagnostics).</summary>
public sealed record KillInfo(DateTimeOffset At, long Amount, long? Bonus, bool BonusInferred, KillRegime Regime, bool Partner = false)
{
    /// <summary>"Exp 40+4 shared", "Exp 15+2 shared partner" (a party member's kill), "Exp 19 solo", "Exp 12 unknown".</summary>
    public string Describe() =>
        $"Exp {Amount}{(Bonus is > 0 ? $"+{Bonus}{(BonusInferred ? "?" : "")}" : "")} {Regime.ToString().ToLowerInvariant()}" +
        (Partner ? " partner" : "");
}

/// <summary>
/// One line of the kill list, over all maps (never split by map): one per mob when the mob is known, solo and party
/// kills together, otherwise one per EXP amount (so "5× 10 EXP" and "4× 4 EXP" become "5× Mob X" and "4× Mob Y" once
/// mob data is available). Unnamed party kills are one line per amount too ("40× 23 EXP · party": in practice a mob
/// gives the same share kill after kill, while you or a party member kill it alone); amounts seen fewer than
/// <see cref="KillTracker.MinPartyRepeats"/> times (damage split between members) share one line
/// ("5× party kills, avg 7.4 EXP (5–11)").
/// <para><see cref="Mob"/> is null when the mob can't be told (no mob data yet, or a share that fits several
/// mobs); "X or Y" when it is one of two. <see cref="ExpEach"/>: the EXP per kill (the share, without the bonus),
/// null when the line covers several amounts. <see cref="Probable"/>: some of its kills were named from a party
/// share or a lowered amount, not from an exact solo amount. <see cref="Estimated"/>: kills whose message was
/// missed, worked out from the status bar.</para>
/// <para><see cref="Exp"/>, <see cref="Min"/> and <see cref="Max"/> include the party bonus: what the bar gained.
/// <see cref="Min"/> and <see cref="Max"/> are set on lines with party kills.</para>
/// </summary>
public sealed record KillLine(string? Mob, long? ExpEach, long Kills, long Exp, bool Probable, bool Estimated = false)
{
    public KillRegime Regime { get; init; }
    public long? Min { get; init; }
    public long? Max { get; init; }
    public double Average => Kills == 0 ? 0 : Exp / (double)Kills;
}

/// <param name="KillsPerHour">Your own kills per hour (<see cref="OwnKills"/>); party members' kills: <see cref="PartyKillsPerHour"/>.</param>
public sealed record KillStats(
    long Seen,
    long EstimatedMissed,
    long Exp,
    long OtherExp,
    double KillsPerHour,
    double? Multiplier,
    bool MobDataAvailable,
    IReadOnlyList<KillLine> Lines,
    IReadOnlyDictionary<string, IReadOnlyDictionary<long, long>> AmountsByMap,
    long OverCountedExp = 0)
{
    public long Total => Seen + EstimatedMissed;

    /// <summary>Of <see cref="AmountsByMap"/>: the kills known to be solo, and those known to be shared.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<long, long>>? SoloAmountsByMap { get; init; }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<long, long>>? PartyAmountsByMap { get; init; }
    public IReadOnlyList<PartyEpisode>? Episodes { get; init; }
    public PartyStatus? Party { get; init; }

    /// <summary>
    /// Maps whose mobs (by the game data) give none of the solo kills' EXP there: most likely misread. Their kills
    /// aren't named.
    /// </summary>
    public IReadOnlyList<string> MobsDoNotFit { get; init; } = [];

    /// <summary>Party bonus EXP the bar showed without a bonus line read for it (reader gaps).</summary>
    public long BonusUnread { get; init; }

    /// <summary>
    /// For some of the kills the bar showed only a percentage. What was missed then isn't known:
    /// <see cref="EstimatedMissed"/>, <see cref="OtherExp"/> and <see cref="BonusUnread"/> are only of the rest.
    /// </summary>
    public bool MissedUnknown { get; init; }

    /// <summary>How many times the bar showed a party bonus whose line wasn't read.</summary>
    public long BonusUnreadCount { get; init; }

    /// <summary>
    /// All party bonus EXP this session ("Bonus EXP for PARTY" lines, plus bonus EXP the bar showed for a kill whose
    /// bonus line wasn't read). Part of <see cref="Exp"/>.
    /// </summary>
    public long PartyBonusExp { get; init; }

    /// <summary>Of <see cref="Seen"/>: kills by party members (yellow EXP lines).</summary>
    public long PartnerKills { get; init; }

    /// <summary>
    /// Your own kills (white EXP lines), with your share of <see cref="EstimatedMissed"/>: what the kill count and
    /// <see cref="KillsPerHour"/> show. A party member's kill gives you EXP too, but isn't yours (2026-12-06).
    /// </summary>
    public long OwnKills { get; init; } = -1;

    /// <summary>Kills by party members that gave you EXP, with their share of the missed ones: <see cref="Total"/> − <see cref="OwnKills"/>.</summary>
    public long PartyKills => Math.Max(0, Total - Own);

    public double PartyKillsPerHour { get; init; }

    /// <summary>
    /// Your own kills. Missed kills can't be told apart: they are split between you and the party as the kills read were.
    /// </summary>
    public static long OwnOf(long seen, long missed, long partnerKills) =>
        seen - partnerKills + (seen > 0 ? (long)Math.Round(missed * (double)(seen - partnerKills) / seen) : missed);

    /// <summary><see cref="OwnKills"/>, or all kills for stats made without it.</summary>
    public long Own => OwnKills >= 0 ? OwnKills : Total;

    /// <summary>
    /// How many of each monster were killed, yours and the party's, most first: what the Kills panel lists. A named
    /// monster is one line; without names, a solo EXP amount seen at least <see cref="KillTracker.MinPartyRepeats"/>
    /// times stands for one monster. Everything else (party shares that can't be named, rare amounts, kills whose
    /// message was missed, lines past <paramref name="maxLines"/>) is one last "other" line (<see cref="MonsterCount.Other"/>),
    /// so the lines add up to <see cref="Total"/>.
    /// </summary>
    public IReadOnlyList<MonsterCount> ByMonster(int maxLines)
    {
        var shown = new List<MonsterCount>();
        long other = 0;
        foreach (var l in Lines)
        {
            if (l is { Estimated: false, Mob: { } mob })
                shown.Add(new MonsterCount(mob, null, l.Kills, l.Probable));
            else if (l is { Estimated: false, Mob: null, ExpEach: { } exp } && l.Regime != KillRegime.Shared && l.Kills >= KillTracker.MinPartyRepeats)
                shown.Add(new MonsterCount(null, exp, l.Kills, false));
            else
                other += l.Kills;
        }
        shown = shown.OrderByDescending(m => m.Kills).ToList();
        // Never more than maxLines lines, "other" included.
        var room = Math.Max(2, maxLines);
        if (shown.Count + (other > 0 ? 1 : 0) > room)
        {
            other += shown.Skip(room - 1).Sum(m => m.Kills);
            shown = shown.Take(room - 1).ToList();
        }
        if (other > 0) shown.Add(new MonsterCount(null, null, other, false));
        return shown;
    }
}

/// <summary>
/// One line of <see cref="KillStats.ByMonster"/>: a monster by name, or by the EXP it gives when the game data doesn't
/// name it, or (both null) the kills that can't be told apart.
/// </summary>
/// <param name="Probable">Some of its kills were named from a party share, not an exact amount.</param>
public sealed record MonsterCount(string? Mob, long? ExpEach, long Kills, bool Probable)
{
    public bool Other => Mob is null && ExpEach is null;
}

/// <summary>
/// Counts kills from the "You received EXP (+N)" messages: Classic shows one per kill that gave you EXP
/// (in a party also kills by party members on the same map).
/// <list type="bullet">
/// <item>Messages fade quickly and some are missed. The status bar is exact, so EXP on the bar that no
/// message explains (after a few seconds' grace) is turned into estimated kills, using the typical amount
/// per kill of the recent kills on that map. Large unexplained jumps are not kills (quests, events) and are kept apart.</item>
/// <item>In a party each kill also gets a yellow bonus line under it, and the bar gains share + bonus. A bonus line
/// that is read is added to its kill; bar EXP the size of a bonus right after a kill is a bonus line that wasn't read.
/// A party member's kill gives you EXP too, in a yellow line: it is a kill like yours, always shared.</item>
/// <item>Each kill gets a regime (<see cref="KillRegime"/>) from, strongest first: the party panel (no other lit
/// member: solo), the bonus line (shared), and whether its amount repeats the map's solo amounts.</item>
/// <item>The amounts per map are kept, so mobs can be named whenever mob data becomes available, also for
/// kills made before. The list itself is not split by map: without mob data it has one line per EXP amount,
/// with it one line per mob (<see cref="KillLine"/>).</item>
/// <item>Solo, a mob always gives the same EXP, so an exact match names it. A shared multiplier (an EXP event)
/// is detected. Shared kills are named from bands (<see cref="PartyNaming"/>).</item>
/// </list>
/// </summary>
public sealed class KillTracker(TimeProvider? time = null)
{
    public const string UnknownMap = "Unknown map";

    /// <summary>How long bar EXP may wait for its message before it counts as a missed kill.</summary>
    public static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(5);

    /// <summary>How long message EXP may wait for the bar to catch up.</summary>
    public static readonly TimeSpan CreditExpiry = TimeSpan.FromSeconds(20);

    /// <summary>How long after the bar moved its message may still be read.</summary>
    private static readonly TimeSpan MessageLag = TimeSpan.FromSeconds(2);

    /// <summary>A bonus line belongs to a kill read at most this long before it.</summary>
    private static readonly TimeSpan BonusPairWindow = TimeSpan.FromSeconds(5);

    /// <summary>Unexplained bar EXP this close to a kill may be its unread bonus line.</summary>
    private static readonly TimeSpan BonusInferWindow = TimeSpan.FromSeconds(6);

    /// <summary>A party panel reading older than this says nothing about now.</summary>
    private static readonly TimeSpan PanelStale = TimeSpan.FromSeconds(5);

    /// <summary>The kills a missed kill is converted with: the last few on the map, within a few minutes.</summary>
    private static readonly TimeSpan RecentSpan = TimeSpan.FromMinutes(3);

    private const int RecentKills = 15;

    /// <summary>Unexplained bar EXP bigger than this many kills' worth is not from kills.</summary>
    private const int MaxMissedInOneChunk = 4;

    /// <summary>The party bonus is at most +55% of the share (one EXP more for rounding).</summary>
    internal const double MaxBonusRatio = 0.6;

    /// <summary>An unpaired bonus line's share is estimated with this bonus when none was read before (duo: +10%).</summary>
    private const double DefaultBonusRatio = 0.1;

    /// <summary>An unnamed party share seen at least this often gets a line of its own in the kill list.</summary>
    public const int MinPartyRepeats = 3;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    // Keyed so that readings of one map name ("Ground I", "Groundl") are one map.
    private readonly Dictionary<string, MapKills> _maps = new(MapNames.Comparer);
    private readonly LinkedList<(DateTimeOffset At, long Exp, string Map)> _barUnexplained = new();
    private readonly LinkedList<(DateTimeOffset At, long Exp)> _messageCredit = new();
    private readonly LinkedList<KillRecord> _recent = new(); // the last kills on any map, newest last, for pairing
    private readonly LinkedList<DateTimeOffset> _barTimes = new(), _chunkTimes = new(); // bar gains; unexplained ones

    private PartyPanelState? _panel;
    private PartyLevels? _levels; // of the lit members in _panel, when known
    private DateTimeOffset _panelAt = DateTimeOffset.MinValue;
    private bool _panelSeen;
    private bool _partySeen; // a panel with someone else in it
    private long _bonusLinesRead;
    private long _orphanBonusExp; // bonus lines whose EXP line was missed

    public long Seen { get; private set; }
    public long EstimatedMissed { get; private set; }
    public long OtherExp { get; private set; }

    /// <summary>
    /// EXP from messages that the status bar never showed (credit expired after <see cref="CreditExpiry"/>):
    /// messages counted more often than they appeared, or misread amounts. Should stay near zero.
    /// </summary>
    public long OverCountedExp { get; private set; }

    /// <summary>How often the bar showed a party bonus whose yellow line wasn't read (see <see cref="Diagnostics.ScreenshotPolicy"/>).</summary>
    public long BonusUnreadCount { get; private set; }

    private long _bonusUnreadExp;

    private bool _barIsExact = true;

    /// <summary>
    /// The status bar shows the exact EXP. While it shows only a percentage (from about level 57) messages wait for nothing:
    /// what the bar doesn't confirm is then no misread, and missed kills and unread bonuses aren't known.
    /// </summary>
    public bool BarIsExact
    {
        get => _barIsExact;
        set
        {
            if (_barIsExact == value) return;
            Settle(_time.GetUtcNow());
            _barIsExact = value;
            _messageCredit.Clear();
        }
    }

    /// <summary>One EXP message read from the pickup log: one kill.</summary>
    /// <param name="bonus">The party bonus line read with it; 0 when known to have none; null when not known (yet).</param>
    /// <param name="partner">A party member's kill: its EXP line was yellow. Always shared.</param>
    public void Kill(long exp, string? map, long? bonus = null, bool partner = false)
    {
        if (exp <= 0) return;
        var now = _time.GetUtcNow();
        Settle(now);
        var m = Map(map);
        var kill = new KillRecord(m, now, exp)
        {
            Bonus = bonus, Partner = partner,
            BarExact = _barIsExact, LitOthers = PanelLitOthers(now), Members = PanelMembers(now), NoPanel = PanelAbsent(now),
        };
        kill.LevelsUnread = kill.LitOthers is null || _panel is { Recognised: false };
        if (!kill.LevelsUnread) kill.Levels = _levels;
        kill.LevelGap = kill.LitOthers is null ? PartyProblem.NamesNotRead : PartySummary.Gap(_panel);
        if (bonus is > 0 || partner) PartyProven(now);
        m.Kills.Add(kill);
        m.Amounts[exp] = m.Amounts.GetValueOrDefault(exp) + 1;
        m.Dirty = true;
        _recent.AddLast(kill);
        if (_recent.Count > 32) _recent.RemoveFirst();
        Seen++;
        Explain(exp + (bonus ?? 0), now);
    }

    /// <summary>
    /// A yellow party bonus line read from the pickup log. It belongs to the kill read just before it; when that
    /// kill's EXP line was missed it is still one kill (estimated, shared).
    /// </summary>
    public void Bonus(long bonus, string? map)
    {
        if (bonus <= 0) return;
        var now = _time.GetUtcNow();
        Settle(now);
        for (var node = _recent.Last; node is not null && now - node.Value.At <= BonusPairWindow; node = node.Previous)
        {
            var k = node.Value;
            if (k.Bonus is 0 || k is { Bonus: > 0, BonusInferred: false } || k.NoBonusLine || bonus > k.Amount * MaxBonusRatio + 1) continue;
            var wasInferred = k.BonusInferred;
            k.Bonus = bonus;
            k.BonusInferred = false;
            k.Owner.Dirty = true;
            PartyProven(now);
            // An inferred bonus already accounted for the bar's EXP.
            if (!wasInferred) Explain(bonus, now);
            return;
        }

        // Its EXP line was missed: one more kill. Its EXP is the bar's that came with it (just before or soon after).
        var m = Map(map);
        m.Miss(now, 1);
        EstimatedMissed++;
        _orphanBonusExp += bonus;
        PartyProven(now);
        for (var node = _barUnexplained.Last; node is not null && now - node.Value.At <= MessageLag; node = node.Previous)
        {
            if (node.Value.Exp <= bonus) continue;
            m.MissedExp += node.Value.Exp;
            _barUnexplained.Remove(node);
            return;
        }
        _orphans.AddLast(new Orphan(now, m, bonus));
    }

    /// <summary>A bonus line read without its EXP line, waiting for the bar EXP of that kill.</summary>
    private sealed record Orphan(DateTimeOffset At, MapKills Map, long Bonus);

    private readonly LinkedList<Orphan> _orphans = new();

    /// <summary>The line under an EXP line of this amount was read and is another message: that kill had no party bonus.</summary>
    public void NoBonus(long exp, string? map)
    {
        var now = _time.GetUtcNow();
        for (var node = _recent.Last; node is not null && now - node.Value.At <= CreditExpiry; node = node.Previous)
        {
            var k = node.Value;
            if (k.Amount != exp || k.NoBonusLine || k.Bonus is > 0) continue;
            k.NoBonusLine = true;
            k.Owner.Dirty = true;
            return;
        }
    }

    /// <summary>The party panel as read now; null when looked for and not found, which means no party.</summary>
    public void PartyPanel(PartyPanelState? state)
    {
        _panel = state;
        if (state is null) _levels = null;
        else if (state.Recognised) _levels = PartyLevels.From(state, _levels);
        _panelAt = _time.GetUtcNow();
        if (state is not null)
        {
            _panelSeen = true;
            _partySeen |= state.Members > 1;
            _panelHidden = false;
        }
    }

    /// <summary>
    /// A bonus line or a party member's kill was read: there is a party. If no panel is found now, something covers it (a window the engine
    /// doesn't know about), so "no panel" says nothing until the panel is seen again, also for the kills since it went.
    /// </summary>
    private void PartyProven(DateTimeOffset now)
    {
        _bonusLinesRead++;
        if (!PanelAbsent(now) || _panelHidden) return;
        _panelHidden = true;
        for (var node = _recent.Last; node is not null && node.Value.NoPanel; node = node.Previous)
        {
            node.Value.LitOthers = null;
            node.Value.Members = null;
            node.Value.NoPanel = false;
            node.Value.LevelsUnread = true;
            node.Value.Owner.Dirty = true;
        }
    }

    private bool _panelHidden;

    /// <summary>The panel was looked for just now and not found.</summary>
    private bool PanelAbsent(DateTimeOffset now) => now - _panelAt <= PanelStale && _panel is null && !_panelHidden;

    /// <summary>EXP the status bar went up by since the last accepted reading.</summary>
    public void BarGain(long exp, string? map)
    {
        if (exp <= 0) return;
        var now = _time.GetUtcNow();
        Settle(now);
        Remember(_barTimes, now);
        var rest = exp;
        while (rest > 0 && _messageCredit.First is { } node)
        {
            var take = Math.Min(rest, node.Value.Exp);
            rest -= take;
            if (take == node.Value.Exp) _messageCredit.RemoveFirst();
            else node.Value = node.Value with { Exp = node.Value.Exp - take };
        }
        if (rest > 0 && _orphans.First is { } orphan && rest > orphan.Value.Bonus)
        {
            orphan.Value.Map.MissedExp += rest;
            _orphans.RemoveFirst();
            rest = 0;
        }
        if (rest > 0) _barUnexplained.AddLast((now, rest, MapKey(map)));
    }

    /// <summary>The last <paramref name="count"/> kills read, oldest first, as classified now.</summary>
    public IReadOnlyList<KillInfo> Recent(int count)
    {
        foreach (var m in _maps.Values) Classify(m);
        return _recent.Skip(Math.Max(0, _recent.Count - count))
            .Select(k => new KillInfo(k.At, k.Amount, k.Bonus, k.BonusInferred, k.Regime, k.Partner)).ToList();
    }

    /// <summary>Every kill read, in order, as classified and named now (tests).</summary>
    internal IReadOnlyList<(KillInfo Kill, string? Mob, bool Probable)> All(Func<string, IReadOnlyList<MobInfo>?>? mobsForMap = null)
    {
        Settle(_time.GetUtcNow());
        var all = new List<(KillInfo, string?, bool)>();
        foreach (var m in _maps.Values)
        {
            Classify(m);
            var mobs = MobsFor(m, mobsForMap?.Invoke(m.Name), out _);
            var names = mobs is not null ? PartyNaming.Identify(m.Kills, mobs).Names : null;
            for (var i = 0; i < m.Kills.Count; i++)
            {
                var k = m.Kills[i];
                all.Add((new KillInfo(k.At, k.Amount, k.Bonus, k.BonusInferred, k.Regime, k.Partner), names?[i].Mob,
                    names?[i].Probable ?? false));
            }
        }
        return all.OrderBy(x => x.Item1.At).ToList();
    }

    /// <summary>Every kill with its time and monster as named now, by map (<see cref="DropLog"/>).</summary>
    internal IReadOnlyList<MapKillLog> ByMap(Func<string, IReadOnlyList<MobInfo>?>? mobsForMap)
    {
        Settle(_time.GetUtcNow());
        var maps = new List<MapKillLog>();
        foreach (var m in _maps.Values)
        {
            Classify(m);
            var mobs = MobsFor(m, m.Name == UnknownMap ? null : mobsForMap?.Invoke(m.Name), out _);
            if (mobs is null) continue; // nothing to name its kills by
            var (names, multiplier) = PartyNaming.Identify(m.Kills, mobs);
            // A guess between two ("X or Y", probable) names no monster. Two that give the same EXP do count, under both names.
            var one = mobs.Select(x => x.Name).ToHashSet();
            maps.Add(new MapKillLog(m.Name, multiplier,
                m.Kills.Select((k, i) => new NamedKill(k.At, names[i].Mob is { } mob && (!names[i].Probable || one.Contains(mob)) ? mob : null, k.Regime, k.BarExact)).ToList(),
                m.Misses.ToList()));
        }
        return maps;
    }

    /// <param name="mobsForMap">The mobs on a map, or null when not known (no game data for it yet).</param>
    public KillStats Stats(TimeSpan playTime, Func<string, IReadOnlyList<MobInfo>?>? mobsForMap = null)
    {
        var now = _time.GetUtcNow();
        Settle(now);
        var lines = new List<KillLine>();
        double? multiplier = null;
        var anyData = false;
        long missed = 0, missedExp = 0;
        var episodes = new List<PartyEpisode>();
        var misfits = new List<string>();
        foreach (var m in _maps.Values)
        {
            Classify(m);
            var mobs = MobsFor(m, m.Name == UnknownMap ? null : mobsForMap?.Invoke(m.Name), out var misfit);
            if (misfit) misfits.Add(m.Name);
            if (mobs is not null)
            {
                anyData = true;
                var (names, k) = PartyNaming.Identify(m.Kills, mobs);
                if (k != 1) multiplier = k;
                for (var i = 0; i < m.Kills.Count; i++)
                {
                    var kill = m.Kills[i];
                    var (mob, probable) = names[i];
                    lines.Add(LineFor(kill, mob, probable));
                }
            }
            else
            {
                lines.AddRange(m.Kills.Select(kill => LineFor(kill, null, false)));
            }
            missed += m.Missed;
            missedExp += m.MissedExp;
            episodes.AddRange(Episodes(m));
        }

        var total = Seen + EstimatedMissed;
        var partnerKills = _maps.Values.Sum(m => m.Kills.Count(k => k.Partner));
        var own = KillStats.OwnOf(Seen, EstimatedMissed, partnerKills);
        var hours = playTime.TotalHours;
        double PerHour(long n) => hours >= 1.0 / 60 ? n / hours : 0;
        var merged = MergeLines(lines);
        if (missed > 0) merged.Add(new KillLine(null, null, missed, missedExp, false, Estimated: true));
        var latest = _recent.Last?.Value.Regime ?? KillRegime.Unknown;
        var fresh = now - _panelAt <= PanelStale;
        return new KillStats(Seen, EstimatedMissed,
            _maps.Values.Sum(m => m.Kills.Sum(k => k.Total) + m.MissedExp), OtherExp,
            PerHour(own), multiplier, anyData,
            merged,
            _maps.Values.ToDictionary(m => m.Name, m => (IReadOnlyDictionary<long, long>)new SortedDictionary<long, long>(m.Amounts)),
            OverCountedExp)
        {
            SoloAmountsByMap = AmountsWhere(KillRegime.Solo),
            PartyAmountsByMap = AmountsWhere(KillRegime.Shared),
            Episodes = episodes,
            Party = new PartyStatus(latest, fresh ? _panel?.Members : null, fresh ? _panel?.LitOthers : null),
            BonusUnread = _bonusUnreadExp,
            BonusUnreadCount = BonusUnreadCount,
            PartyBonusExp = _maps.Values.Sum(m => m.Kills.Sum(k => k.Bonus ?? 0)) + _orphanBonusExp,
            PartnerKills = partnerKills,
            MissedUnknown = _maps.Values.Any(m => m.Kills.Any(k => !k.BarExact)),
            OwnKills = own,
            PartyKillsPerHour = PerHour(total - own),
            MobsDoNotFit = misfits,
        };
    }

    /// <summary>
    /// The mobs to name a map's kills by, of those the game data gives for its name (<paramref name="mobs"/>).
    /// <list type="bullet">
    /// <item>A name that fits several maps: the map whose mobs give the most solo kills' amounts exactly, once it
    /// clearly does (<see cref="MinExactToPickMap"/> kills, more than any other map); until then all their mobs.</item>
    /// <item>Solo, a mob always gives the same EXP. When <see cref="MisfitAfter"/> solo kills gave none of the mobs'
    /// EXP (under any multiplier), the map was misread: null, and <paramref name="misfit"/>, so kills aren't named from
    /// the wrong map's mobs.</item>
    /// </list>
    /// </summary>
    private static IReadOnlyList<MobInfo>? MobsFor(MapKills m, IReadOnlyList<MobInfo>? mobs, out bool misfit)
    {
        misfit = false;
        if (mobs is not { Count: > 0 }) return null;
        var solo = m.Kills.Where(k => k.Regime == KillRegime.Solo).GroupBy(k => k.Amount)
            .ToDictionary(g => g.Key, g => g.Count());
        var maps = mobs.SelectMany(x => x.Maps).Distinct().ToList();
        if (maps.Count > 1)
        {
            var scored = maps
                .Select(id => mobs.Where(x => x.Maps.Contains(id)).ToList())
                .Select(onMap => (Mobs: onMap, PartyNaming.BestMultiplier(solo, onMap).Exact))
                .OrderByDescending(x => x.Exact).ToList();
            if (scored[0].Exact >= MinExactToPickMap && scored[0].Exact > scored[1].Exact) mobs = scored[0].Mobs;
        }
        if (solo.Values.Sum() >= MisfitAfter && PartyNaming.BestMultiplier(solo, mobs).Exact == 0)
        {
            misfit = true;
            return null;
        }
        return mobs;
    }

    /// <summary>Solo kills that give a mob's EXP exactly needed to pick one map of several with the same name.</summary>
    public const int MinExactToPickMap = 3;

    /// <summary>After this many solo kills, none of which gives a map's mobs' EXP, the map was misread.</summary>
    public const int MisfitAfter = 6;

    private static KillLine LineFor(KillRecord kill, string? mob, bool probable) =>
        new(mob, kill.Amount, 1, kill.Total, probable) { Regime = kill.Regime, Min = kill.Total, Max = kill.Total };

    private IReadOnlyDictionary<string, IReadOnlyDictionary<long, long>> AmountsWhere(KillRegime regime) =>
        _maps.Values
            .Select(m => (m.Name, Amounts: m.Kills.Where(k => k.Regime == regime).GroupBy(k => k.Amount)
                .ToDictionary(g => g.Key, g => (long)g.Count())))
            .Where(x => x.Amounts.Count > 0)
            .ToDictionary(x => x.Name, x => (IReadOnlyDictionary<long, long>)new SortedDictionary<long, long>(x.Amounts));

    private static IEnumerable<PartyEpisode> Episodes(MapKills m) =>
        m.Kills.Where(k => k.Regime == KillRegime.Shared).GroupBy(k => k.Episode).Select(g =>
        {
            var ratios = g.Where(k => k is { Bonus: > 0, BonusInferred: false } && k.Amount >= PartyNaming.MinShareForRatio)
                .Select(k => (double)k.Bonus!.Value / k.Amount).Order().ToList();
            double? bonus = ratios.Count > 0 ? Math.Round(ratios[ratios.Count / 2] * 20) * 5 : null;
            var floors = g.GroupBy(k => k.Amount).Where(a => a.Count() >= PartyNaming.FloorRepeats)
                .Select(a => a.Key).Order().ToList();
            return new PartyEpisode(m.Name, g.Count(), bonus, floors, g.Select(k => k.Members).LastOrDefault(x => x is not null));
        });

    /// <summary>
    /// Lines for the same mob on any map become one, solo and party kills together; unnamed, those for the same EXP
    /// amount, party kills apart from solo ones (the same amount is most likely another mob). Unnamed party amounts
    /// seen fewer than <see cref="MinPartyRepeats"/> times share one line. Most kills first.
    /// </summary>
    private static List<KillLine> MergeLines(List<KillLine> lines)
    {
        var merged = lines
            .GroupBy(l => (l.Mob, Amount: l.Mob is null ? l.ExpEach : null, Shared: l.Mob is null && l.Regime == KillRegime.Shared))
            .Select(g => Merge(g.Key.Mob, g.ToList()))
            .ToList();
        var rare = merged.Where(l => l is { Mob: null, Regime: KillRegime.Shared } && l.Kills < MinPartyRepeats).ToList();
        if (rare.Count > 1)
        {
            merged.RemoveAll(rare.Contains);
            merged.Add(Merge(null, rare));
        }
        return merged.OrderByDescending(l => l.Kills).ThenByDescending(l => l.ExpEach ?? 0).ToList();
    }

    private static KillLine Merge(string? mob, List<KillLine> lines)
    {
        var amounts = lines.Select(l => l.ExpEach).Distinct().ToList();
        var regimes = lines.Select(l => l.Regime).Distinct().ToList();
        var party = lines.Any(l => l.Regime == KillRegime.Shared);
        return new KillLine(mob, amounts.Count == 1 ? amounts[0] : null, lines.Sum(l => l.Kills), lines.Sum(l => l.Exp),
            lines.Any(l => l.Probable))
        {
            Regime = regimes.Count == 1 ? regimes[0] : KillRegime.Unknown,
            Min = party ? lines.Min(l => l.Min) : null,
            Max = party ? lines.Max(l => l.Max) : null,
        };
    }

    /// <summary>
    /// Message EXP explains unexplained bar EXP, or waits for the bar as credit. Only recent bar EXP
    /// (<see cref="MessageLag"/>) is taken, exactly this amount first, else bar EXP at least as much as the message
    /// (the bar moves by whole kills). Older bar EXP is more likely a kill whose message was missed, and less is a
    /// party bonus left over: a later message mustn't explain those away (that turned one missed kill into two).
    /// </summary>
    private void Explain(long exp, DateTimeOffset now)
    {
        var rest = exp;
        // Newest first: the bar EXP read just before the message is most likely its own.
        for (var node = _barUnexplained.Last; node is not null && now - node.Value.At <= MessageLag; node = node.Previous)
        {
            if (node.Value.Exp != rest) continue;
            _barUnexplained.Remove(node);
            return;
        }
        for (var node = _barUnexplained.Last; rest > 0 && node is not null && now - node.Value.At <= MessageLag;)
        {
            var previous = node.Previous;
            if (node.Value.Exp >= rest)
            {
                if (node.Value.Exp == rest) _barUnexplained.Remove(node);
                else node.Value = node.Value with { Exp = node.Value.Exp - rest };
                rest = 0;
            }
            node = previous;
        }
        if (rest > 0 && _barIsExact) _messageCredit.AddLast((now, rest));
    }

    private void Settle(DateTimeOffset now)
    {
        while (_messageCredit.First is { } c && now - c.Value.At > CreditExpiry)
        {
            OverCountedExp += c.Value.Exp;
            _messageCredit.RemoveFirst();
        }

        // A bonus line without its EXP line whose bar EXP never came: estimate it from the bonus.
        while (_orphans.First is { } o && now - o.Value.At > SettleDelay)
        {
            _orphans.RemoveFirst();
            var ratio = RecentBonusRatio(o.Value.Map, inferredToo: true) ?? DefaultBonusRatio;
            o.Value.Map.MissedExp += o.Value.Bonus + Math.Max(1, (long)Math.Round(o.Value.Bonus / ratio, MidpointRounding.AwayFromZero));
        }

        while (_barUnexplained.First is { } node && now - node.Value.At > SettleDelay)
        {
            _barUnexplained.RemoveFirst();
            var (at, exp, mapName) = node.Value;
            var m = _maps.GetValueOrDefault(mapName);
            if (m is null || m.Kills.Count == 0)
            {
                OtherExp += exp;
                continue;
            }
            Remember(_chunkTimes, at);
            Classify(m);
            if (InferBonus(m, at, exp)) continue;

            var recent = Recent(m, at);
            if (recent.Count == 0 || exp > recent.Max(k => k.Total) * MaxMissedInOneChunk ||
                exp * 2 < recent.Min(k => k.Total))
            {
                OtherExp += exp; // quest, event, or rounding at a level-up: not kills
                continue;
            }
            var missed = MissedKills(exp, recent);
            m.Miss(at, missed);
            m.MissedExp += exp;
            EstimatedMissed += missed;
        }

        CheckBar(now);
    }

    /// <summary>
    /// Kills old enough that any bar EXP of theirs has been settled: when the bar moved around the kill and left
    /// nothing unexplained near it, the kill had no party bonus (plan signal 2, the other way round).
    /// </summary>
    private void CheckBar(DateTimeOffset now)
    {
        foreach (var k in _recent)
        {
            if (k.BarChecked || now - k.At <= SettleDelay + BonusInferWindow) continue;
            k.BarChecked = true;
            if (k.Bonus is not null || k.NoBonusLine) continue;
            var barMoved = _barTimes.Any(t => (t - k.At).Duration() <= SettleDelay);
            var leftOver = _chunkTimes.Any(t => (t - k.At).Duration() <= BonusInferWindow);
            if (!barMoved || leftOver) continue;
            k.BarNoBonus = true;
            k.Owner.Dirty = true;
        }
    }

    private static void Remember(LinkedList<DateTimeOffset> times, DateTimeOffset at)
    {
        times.AddLast(at);
        if (times.Count > 64) times.RemoveFirst();
    }

    /// <summary>
    /// Unexplained bar EXP the size of a party bonus right after a kill is that kill's bonus line, unread
    /// (plan signal 2); bar EXP of two kills read together can hold both their bonuses. Only when a party is
    /// possible: the panel shows another member on the map, or the panel or a bonus line was seen this session
    /// while the panel can't be read now. Once bonuses are known on the map, a bonus can't be much bigger than those;
    /// when the panel shows the party's size, it can be as big as the bonus for that size (<see cref="MaxBonusFor"/>).
    /// </summary>
    private bool InferBonus(MapKills m, DateTimeOffset at, long exp)
    {
        var recentRatio = Math.Min(MaxBonusRatio, (RecentBonusRatio(m, inferredToo: true) ?? MaxBonusRatio) + 0.1);
        var candidates = new List<KillRecord>();
        for (var i = m.Kills.Count - 1; i >= 0; i--)
        {
            var k = m.Kills[i];
            if (k.At < at - BonusInferWindow) break;
            if (k.At > at + BonusInferWindow || k.Bonus is not null || k.NoBonusLine) continue;
            var partyPossible = k.LitOthers > 0 || (k.LitOthers is null && (_panelSeen || _bonusLinesRead > 0));
            if (partyPossible) candidates.Add(k);
        }
        candidates = candidates.OrderBy(k => (k.At - at).Duration()).Take(2).ToList();
        if (candidates.Count == 0) return false;

        long Allowed(KillRecord k) => (long)Math.Floor(k.Amount * (k.Members is > 1 and var n ? MaxBonusFor(n) : recentRatio)) + 1;
        var takers = exp <= Allowed(candidates[0]) ? candidates.Take(1).ToList()
            : candidates.Count == 2 && exp <= Allowed(candidates[0]) + Allowed(candidates[1]) ? candidates
            : [];
        if (takers.Count == 0) return false;
        // A solo stretch with an amount it has seen before: more likely a kill whose message was missed.
        if (takers[0].Regime == KillRegime.Solo && Recent(m, at).Any(k => k.Amount == exp)) return false;

        var rest = exp;
        var amounts = takers.Sum(k => k.Amount);
        for (var i = 0; i < takers.Count; i++)
        {
            var share = i == takers.Count - 1 ? rest : Math.Max(1, (long)Math.Round(exp * (double)takers[i].Amount / amounts));
            share = Math.Min(share, rest);
            takers[i].Bonus = share;
            takers[i].BonusInferred = true;
            rest -= share;
        }
        m.Dirty = true;
        BonusUnreadCount++;
        _bonusUnreadExp += exp;
        return true;
    }

    /// <summary>
    /// The biggest party bonus for a party of this size (docs/PARTY-EXP-PLAN.md, section 1): +10% per other eligible
    /// member up to +30%, +5% per other member who hit the mob, and 5% to spare (meowdb's glossary gives a little more).
    /// </summary>
    internal static double MaxBonusFor(int members) =>
        Math.Min(MaxBonusRatio, Math.Min(0.3, 0.1 * (members - 1)) + 0.05 * (members - 1) + 0.05);

    /// <summary>
    /// The kills to convert missed bar EXP with: the last <see cref="RecentKills"/> on the map within
    /// <see cref="RecentSpan"/> of it, of the regime current then when there are enough of those.
    /// </summary>
    private static List<KillRecord> Recent(MapKills m, DateTimeOffset at)
    {
        var until = at + SettleDelay;
        var before = m.Kills.Where(k => k.At <= until).ToList();
        var window = before.Where(k => k.At >= at - RecentSpan).TakeLast(RecentKills).ToList();
        if (window.Count < 3) window = before.TakeLast(RecentKills).ToList();
        if (window.Count == 0) return window;
        var regime = window.LastOrDefault(k => k.Regime != KillRegime.Unknown)?.Regime;
        if (regime is { } r)
        {
            var same = window.Where(k => k.Regime == r).ToList();
            if (same.Count >= 3) return same;
        }
        return window;
    }

    /// <summary>
    /// How many kills unexplained bar EXP is: of the counts whose recent smallest and biggest kills can add up to it,
    /// the one closest to EXP ÷ the recent average. Shares spread too much for a median (a missed 9 against a
    /// median of 5 is one kill, not two).
    /// </summary>
    private static long MissedKills(long exp, List<KillRecord> recent)
    {
        var (min, max, mean) = (recent.Min(k => k.Total), recent.Max(k => k.Total), recent.Average(k => k.Total));
        var guess = exp / mean;
        long best = 0;
        for (long n = 1; n <= MaxMissedInOneChunk; n++)
            if (n * min <= exp && exp <= n * max && (best == 0 || Math.Abs(n - guess) < Math.Abs(best - guess))) best = n;
        return best > 0 ? best : Math.Max(1, (long)Math.Round(guess));
    }

    /// <summary>The bonus as a share of the EXP line, of the last bonuses read (or also inferred) on the map.</summary>
    private static double? RecentBonusRatio(MapKills m, bool inferredToo = false)
    {
        var ratios = m.Kills.Where(k => k.Bonus > 0 && (!k.BonusInferred || (inferredToo && k.Amount >= 10)))
            .TakeLast(RecentKills)
            .Select(k => (double)k.Bonus!.Value / k.Amount).Order().ToList();
        return ratios.Count > 0 ? ratios[ratios.Count / 2] : null;
    }

    private int? PanelLitOthers(DateTimeOffset now)
    {
        if (now - _panelAt > PanelStale) return null;
        // Looked for and not there: no party (the panel shows whenever you are in one). While something may cover
        // it, such as the inventory, it isn't looked for, and the last reading goes stale. A bonus line read while
        // it's missing proves it covered (PartyProven).
        if (_panel is null) return _panelHidden ? null : 0;
        return _panel.LitOthers;
    }

    private int? PanelMembers(DateTimeOffset now) =>
        now - _panelAt <= PanelStale ? _panel?.Members ?? (_panelHidden ? null : 1) : null;

    /// <summary>Gives every kill on the map its regime and party episode (see <see cref="KillRegimes"/>).</summary>
    private void Classify(MapKills m)
    {
        if (!m.Dirty) return;
        m.Dirty = false;
        KillRegimes.Classify(m.Kills, trustNoBonusLines: _bonusLinesRead > 0);
    }

    /// <summary>
    /// The stretches of party kills with every level known, oldest first (<see cref="PartyStretch"/>). Works through all
    /// kills: for showing and saving, not for every reading.
    /// </summary>
    public IReadOnlyList<PartyStretch> PartyStretches(Func<string, IReadOnlyList<MobInfo>?>? mobsForMap)
    {
        Settle(_time.GetUtcNow());
        var stretches = new List<PartyStretch>();
        foreach (var m in _maps.Values)
        {
            Classify(m);
            if (m.Kills.All(k => k.Levels is null)) continue;
            if (MobsFor(m, m.Name == UnknownMap ? null : mobsForMap?.Invoke(m.Name), out _) is { } mobs)
                stretches.AddRange(PartyStretch.Of(m.Name, m.Kills, mobs));
        }
        return stretches.OrderBy(s => s.From).ToList();
    }

    /// <summary>The party panel as last seen; null when it was looked for and not found.</summary>
    internal PartyPanelState? Panel => _panel;

    /// <summary>
    /// The party kills counted, with their figures (<see cref="PartySummary"/>). Works through all kills, so it is kept for a
    /// few seconds (<see cref="TrackerSession.PartySummary"/>); without a party it costs nothing.
    /// </summary>
    internal PartyTally TallyParty(Func<string, IReadOnlyList<MobInfo>?>? mobsForMap)
    {
        // Without a sign of a party, amounts that merely look shared (KillRegimes) are no reason to speak of one.
        if (!_partySeen && _bonusLinesRead == 0) return PartyTally.Empty;
        var stretches = PartyStretches(mobsForMap);
        int kills = 0, members = 0, withLevels = 0;
        long missed = 0;
        var missedKnown = true;
        var reasons = new Dictionary<PartyProblem, int>();
        void Because(PartyProblem why, int n) => reasons[why] = reasons.GetValueOrDefault(why) + n;
        foreach (var m in _maps.Values)
        {
            foreach (var k in m.Kills)
            {
                if (k.Regime != KillRegime.Shared) continue;
                kills++;
                missedKnown &= k.BarExact;
                if (k.LitOthers is { } lit) members = Math.Max(members, lit + 1);
                if (k.Levels is not null) withLevels++;
                else Because(k.LevelGap == PartyProblem.None ? PartyProblem.NamesNotRead : k.LevelGap, 1);
            }
            // A missed kill is taken to be like the one read before it.
            var i = 0;
            foreach (var (at, count) in m.Misses.OrderBy(x => x.At))
            {
                while (i + 1 < m.Kills.Count && m.Kills[i + 1].At <= at) i++;
                if (m.Kills.Count > 0 && m.Kills[i].Regime == KillRegime.Shared) missed += count;
            }
        }
        if (kills == 0) return PartyTally.Empty;
        var figures = PartySummary.Combine(stretches, out var unnamed, out var unfit);
        Because(PartyProblem.NoMonsters, withLevels - stretches.Sum(s => s.Kills.Count));
        Because(PartyProblem.LevelDoesNotFit, unfit);
        var most = reasons.MaxBy(r => r.Value);
        return new PartyTally(kills, unnamed, members, missedKnown ? kills / (double)(kills + missed) : null, figures,
            most.Value > 0 ? most.Key : unnamed > 0 ? PartyProblem.NoMonsters : PartyProblem.None);
    }

    private static string MapKey(string? map) => string.IsNullOrWhiteSpace(map) ? UnknownMap : map.Trim();

    private MapKills Map(string? map)
    {
        var key = MapKey(map);
        if (!_maps.TryGetValue(key, out var m)) _maps[key] = m = new MapKills { Name = key };
        else m.Name = MapNames.Better(m.Name, key);
        return m;
    }

    internal sealed class MapKills
    {
        public required string Name;
        public readonly List<KillRecord> Kills = [];
        public readonly Dictionary<long, long> Amounts = new();
        public readonly List<(DateTimeOffset At, long Count)> Misses = [];
        public long Missed, MissedExp;
        public bool Dirty;

        public void Miss(DateTimeOffset at, long count)
        {
            Missed += count;
            Misses.Add((at, count));
        }
    }
}

/// <summary>One kill: an EXP message read, with what is known about its party bonus and the party at that moment.</summary>
internal sealed class KillRecord(KillTracker.MapKills owner, DateTimeOffset at, long amount)
{
    public KillTracker.MapKills Owner { get; } = owner;
    public DateTimeOffset At { get; } = at;

    /// <summary>The EXP line's amount: your share (the whole mob's EXP when solo).</summary>
    public long Amount { get; } = amount;

    /// <summary>A party member's kill: its EXP line was yellow.</summary>
    public bool Partner { get; init; }

    /// <summary>The status bar showed the exact EXP at the kill, so a missed one around it would have been noticed.</summary>
    public bool BarExact { get; init; } = true;

    /// <summary>The party bonus; 0 when known to have none; null when not known.</summary>
    public long? Bonus { get; set; }

    /// <summary>The bonus came from the status bar, not from a yellow line read.</summary>
    public bool BonusInferred { get; set; }

    /// <summary>The line under this EXP line was another message (no bonus line), trusted once bonus lines have been seen.</summary>
    public bool NoBonusLine { get; set; }

    /// <summary>The bar moved around this kill and left no EXP unexplained: no party bonus.</summary>
    public bool BarNoBonus { get; set; }

    public bool BarChecked { get; set; }

    /// <summary>Other party members on the map (lit in the party panel) at the kill; null when the panel wasn't read.</summary>
    public int? LitOthers { get; set; }

    public int? Members { get; set; }

    /// <summary>The panel was looked for at the kill and not found: no party, unless a bonus line proves otherwise.</summary>
    public bool NoPanel { get; set; }

    /// <summary>The levels on the map at the kill; null when not all were known. Filled in by <see cref="KillRegimes"/> for unread ones.</summary>
    public PartyLevels? Levels { get; set; }

    /// <summary>The panel wasn't read, or a row wasn't recognised: who was there isn't known.</summary>
    public bool LevelsUnread { get; set; }

    /// <summary>Why the levels weren't known at the kill, by the panel then.</summary>
    public PartyProblem LevelGap { get; set; }

    public KillRegime Regime { get; set; }
    public int Episode { get; set; }
    public long Total => Amount + (Bonus ?? 0);
}
