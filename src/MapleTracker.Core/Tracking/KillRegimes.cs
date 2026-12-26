using MapleTracker.Core.Party;

namespace MapleTracker.Core.Tracking;

/// <summary>
/// Gives each kill on a map its <see cref="KillRegime"/> (docs/PARTY-EXP-PLAN.md, 3.2) and numbers its party
/// episodes (3.4). Recomputed from the start of the map's kills whenever something changed, so a later signal
/// can still relabel earlier kills.
/// <list type="number">
/// <item>Definite, per kill: a party member's kill (its yellow EXP line) or a bonus line read (shared); the line under the EXP line read as another message, once
/// bonus lines are known to be readable (solo); the bar gaining just the message's EXP (solo); the party panel
/// showing no other lit member (solo); bonus EXP on the bar without its line (shared).</item>
/// <item>Otherwise the amounts: solo amounts on a map are a fixed set that repeats exactly, shares spread. Over
/// the last <see cref="Window"/> kills, ≥ 80% repeating the map's solo amounts ⇒ solo, ≤ 50% ⇒ shared. A switch
/// takes <see cref="SwitchAfter"/> kills that agree; the kills in between stay unknown until it happens.</item>
/// </list>
/// Kills keep the regime before them when nothing tells otherwise, except when the party panel changes (another
/// member lit or not), which makes it unknown again.
/// </summary>
internal static class KillRegimes
{
    public const int Window = 10;
    public const int SwitchAfter = 4;

    /// <summary>The solo amounts need this many solo kills behind them before the pattern is trusted.</summary>
    public const int MinSoloKills = 6;

    private const int MinWindow = 5;

    public static void Classify(IReadOnlyList<KillRecord> kills, bool trustNoBonusLines)
    {
        var state = KillRegime.Unknown;
        KillRegime? pending = null;
        var pendingFrom = 0;
        var soloAmounts = new HashSet<long>();
        var soloKills = 0;
        int? lastLit = null;

        void CountSolo(KillRecord k)
        {
            soloAmounts.Add(k.Amount);
            soloKills++;
        }

        for (var i = 0; i < kills.Count; i++)
        {
            var k = kills[i];
            if (Definite(k, trustNoBonusLines) is { } definite)
            {
                state = definite;
                pending = null;
                k.Regime = definite;
            }
            else
            {
                if (k.LitOthers is { } lit && lastLit is { } before && lit != before)
                {
                    state = KillRegime.Unknown; // someone came or went: start over
                    pending = null;
                }
                var candidate = Pattern(kills, i, soloAmounts, soloKills);
                if (candidate is null || candidate == state)
                {
                    k.Regime = state;
                    pending = null;
                }
                else
                {
                    if (pending != candidate)
                    {
                        pending = candidate;
                        pendingFrom = i;
                    }
                    k.Regime = KillRegime.Unknown;
                    if (i - pendingFrom + 1 >= SwitchAfter)
                    {
                        state = candidate.Value;
                        for (var j = pendingFrom; j < i; j++)
                        {
                            if (kills[j].Regime != KillRegime.Unknown) continue;
                            kills[j].Regime = state;
                            if (state == KillRegime.Solo) CountSolo(kills[j]);
                        }
                        k.Regime = state;
                        pending = null;
                    }
                }
            }
            if (k.LitOthers is not null) lastLit = k.LitOthers;
            if (k.Regime == KillRegime.Solo) CountSolo(k);
        }
        NumberEpisodes(kills);
    }

    private static KillRegime? Definite(KillRecord k, bool trustNoBonusLines)
    {
        if (k.Partner || k is { Bonus: > 0, BonusInferred: false }) return KillRegime.Shared;
        if (k.Bonus == 0 || (k.NoBonusLine && trustNoBonusLines) || k.BarNoBonus) return KillRegime.Solo;
        if (k.LitOthers == 0) return KillRegime.Solo;
        if (k is { Bonus: > 0, BonusInferred: true }) return KillRegime.Shared;
        return null;
    }

    private static KillRegime? Pattern(IReadOnlyList<KillRecord> kills, int i, HashSet<long> soloAmounts, int soloKills)
    {
        if (soloKills < MinSoloKills) return null;
        var from = Math.Max(0, i - Window + 1);
        var n = i - from + 1;
        if (n < MinWindow) return null;
        var repeats = 0;
        for (var j = from; j <= i; j++)
            if (soloAmounts.Contains(kills[j].Amount)) repeats++;
        if (repeats >= 0.8 * n) return KillRegime.Solo;
        if (repeats <= 0.5 * n) return KillRegime.Shared;
        return null;
    }

    /// <summary>
    /// A new episode starts at the first shared kill after a non-shared one, when the party's size changes, and when
    /// the bonus read from the yellow lines changes by a step (+5%). With all levels known it starts when any level changes or
    /// someone comes or goes instead: the bonus also changes with who hit the monster, which says nothing about the levels.
    /// </summary>
    private static void NumberEpisodes(IReadOnlyList<KillRecord> kills)
    {
        var episode = 0;
        var inShared = false;
        int? members = null;
        double? ratio = null;
        FillUnreadLevels(kills);
        PartyLevels? levels = null;
        foreach (var k in kills)
        {
            if (k.Regime != KillRegime.Shared)
            {
                inShared = false;
                k.Episode = 0;
                continue;
            }
            var next = !inShared || !PartyLevels.Same(levels, k.Levels);
            levels = k.Levels;
            if (k.Members is { } mem)
            {
                if (members is { } before && mem != before) next = true;
                members = mem;
            }
            if (k is { Bonus: > 0, BonusInferred: false } && k.Amount >= PartyNaming.MinShareForRatio)
            {
                var step = Math.Round(k.Bonus.Value / (double)k.Amount * 20) / 20;
                if (levels is null && ratio is { } r && Math.Abs(step - r) >= 0.05 - 1e-9) next = true;
                ratio = step;
            }
            if (next)
            {
                episode++;
                if (!inShared) ratio = k is { Bonus: > 0, BonusInferred: false } && k.Amount >= PartyNaming.MinShareForRatio
                    ? Math.Round(k.Bonus!.Value / (double)k.Amount * 20) / 20
                    : null;
            }
            inShared = true;
            k.Episode = episode;
        }
    }

    /// <summary>
    /// Kills made while the panel couldn't be read (the inventory over it) get the levels known before and after, when those
    /// are the same. Otherwise somebody came, went or levelled at an unknown kill: their levels stay unknown.
    /// </summary>
    private static void FillUnreadLevels(IReadOnlyList<KillRecord> kills)
    {
        PartyLevels? before = null;
        for (var i = 0; i < kills.Count; i++)
        {
            if (!kills[i].LevelsUnread)
            {
                before = kills[i].Levels;
                continue;
            }
            var end = i;
            while (end < kills.Count && kills[end].LevelsUnread) end++;
            var levels = end < kills.Count && PartyLevels.Same(before, kills[end].Levels) ? before : null;
            for (; i < end; i++) kills[i].Levels = levels;
            i--;
        }
    }
}
