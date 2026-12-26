using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>Who could share your EXP during a stretch of a simulated session.</summary>
public enum PartyPhase
{
    /// <summary>Not in a party: no party panel.</summary>
    NoParty,

    /// <summary>Partner on the map and fighting: every kill shared.</summary>
    Shared,

    /// <summary>Partner on the map but AFK: lit in the panel, yet not eligible, so solo EXP.</summary>
    Afk,

    /// <summary>Partner on another map: grey in the panel, solo EXP.</summary>
    Away,
}

/// <summary>Whether the yellow party bonus lines are read.</summary>
public enum BonusLines
{
    Read,
    SometimesMissed,
    NeverRead,
}

/// <summary>One simulated kill: what really happened. <see cref="Partner"/>: made by another member (a yellow EXP line).
/// <see cref="Damage"/>: your part of the damage. <see cref="R"/>: your level ÷ the eligible members' levels.</summary>
internal sealed record SimKill(int Stretch, PartyPhase Phase, MobInfo Mob, long Share, long Bonus, bool MessageSeen, bool BonusRead = false,
    bool Partner = false, double Damage = 1, double R = 1)
{
    public KillRegime Expected => Phase == PartyPhase.Shared ? KillRegime.Shared : KillRegime.Solo;
}

/// <summary>
/// A party session built on the formula in docs/PARTY-EXP-PLAN.md, section 1: per kill a random damage split
/// (30% of the kills the partner does all the damage), share = max(1, round(E × (0.8 r + 0.2 d))) and
/// bonus = max(1, round(share × b)). Fed to a <see cref="KillTracker"/> as <see cref="TrackerSession"/> would:
/// the party panel, the EXP message (sometimes missed), its bonus line (read, sometimes missed, or never) and
/// the status bar half a second later, a kill every 2.6–4.6 s (a message read within 2 s of a missed kill can be
/// taken for that kill's, see KillTracker.Explain).
/// <para>
/// With <see cref="PartnerKills"/> (as seen in Classic, 2026-12-04): a party of <see cref="Members"/>, each kill made by
/// a random member. Another member's kill comes as a yellow EXP line, mostly without any damage of yours (the level
/// part only); the bonus follows meowdb's table, min(30%, 10% per other eligible member) + 5% per other member who hit it.
/// </para>
/// </summary>
internal sealed class PartySimulator(FakeTimeProvider time, KillTracker tracker, IReadOnlyList<MobInfo> mobs, int seed,
    string map)
{
    private readonly Random _rng = new(seed);

    public int MyLevel { get; set; } = 25;
    public int PartnerLevel { get; init; } = 25;
    public double BonusRatio { get; init; } = 0.1;

    /// <summary>Party size, you included (2–6).</summary>
    public int Members { get; init; } = 2;

    /// <summary>The other members' real levels; null: <see cref="Members"/> − 1 of <see cref="PartnerLevel"/>. Needs <see cref="PartnerKills"/>.</summary>
    public IReadOnlyList<int>? OtherLevels { get; set; }

    /// <summary>Which of <see cref="OtherLevels"/> are AFK (lit, but not eligible) in the next stretch. At least one must not be.</summary>
    public IReadOnlyCollection<int> AfkOthers { get; set; } = [];

    /// <summary>
    /// The others' levels as the roster has them (null: not known), which may be wrong; the panel then says who is who.
    /// Null: the panel gives only counts, as before the roster.
    /// </summary>
    public IReadOnlyList<int?>? KnownLevels { get; set; }

    /// <summary>Chance that you do all the damage on a kill of yours.</summary>
    public double OneShots { get; init; }

    /// <summary>Kills by the other members come as yellow EXP lines (see the class remarks).</summary>
    public bool PartnerKills { get; init; }

    /// <summary>Chance an EXP message fades before it is read.</summary>
    public double DropMessages { get; set; }

    /// <summary>With <see cref="BonusLines.SometimesMissed"/>: the chance a bonus line isn't read.</summary>
    public double MissBonusLines { get; set; } = 0.3;

    public List<SimKill> Kills { get; } = [];
    public int Stretch { get; private set; }

    public void Run(PartyPhase phase, int kills, BonusLines lines)
    {
        Stretch++;
        for (var i = 0; i < kills; i++)
        {
            var mob = mobs[_rng.Next(mobs.Count)];
            var party = OtherLevels?.Count + 1 ?? Members;
            var lit = phase == PartyPhase.Away ? 1 : party;
            tracker.PartyPanel(phase == PartyPhase.NoParty ? null : new PartyPanelState(party, lit)
            {
                YourLevel = MyLevel,
                Others = KnownLevels?.Select((level, m) => new PartyMemberState($"id{m}", lit > 1, level)).ToList(),
            });

            long share, bonus;
            var partner = false;
            var (r, d) = (1.0, 1.0);
            if (phase == PartyPhase.Shared && PartnerKills)
            {
                var others = OtherLevels?.Where((_, m) => !AfkOthers.Contains(m)).ToList()
                    ?? Enumerable.Repeat(PartnerLevel, Members - 1).ToList();
                var eligible = others.Count + 1;
                r = MyLevel / (double)(MyLevel + others.Sum());
                partner = _rng.NextDouble() >= 1.0 / eligible;
                // Your damage: most of it when you make the kill; usually none on another member's kill.
                d = !partner ? 0.4 + 0.6 * _rng.NextDouble() : _rng.NextDouble() < 0.7 ? 0 : 0.5 * _rng.NextDouble();
                if (OneShots > 0 && !partner && _rng.NextDouble() < OneShots) d = 1;
                var hitters = Math.Min(eligible, 1 + (partner && d > 0 ? 1 : 0) + _rng.Next(eligible - 1));
                var b = Math.Min(0.3, 0.1 * (eligible - 1)) + 0.05 * (hitters - 1);
                share = Math.Max(1, PartyNaming.RoundHalfUp(mob.Exp * (0.8 * r + 0.2 * d)));
                bonus = Math.Max(1, PartyNaming.RoundHalfUp(share * b));
            }
            else if (phase == PartyPhase.Shared)
            {
                r = MyLevel / (double)(MyLevel + PartnerLevel);
                d = _rng.NextDouble() < 0.3 ? 0 : _rng.NextDouble();
                share = Math.Max(1, PartyNaming.RoundHalfUp(mob.Exp * (0.8 * r + 0.2 * d)));
                bonus = Math.Max(1, PartyNaming.RoundHalfUp(share * BonusRatio));
            }
            else
            {
                share = mob.Exp;
                bonus = 0;
            }

            var seen = _rng.NextDouble() >= DropMessages;
            var bonusRead = bonus > 0 && lines switch
            {
                BonusLines.Read => true,
                BonusLines.SometimesMissed => _rng.NextDouble() >= MissBonusLines,
                _ => false,
            };
            if (seen)
            {
                tracker.Kill(share, map, partner: partner);
                if (bonusRead) tracker.Bonus(bonus, map);
                else if (bonus == 0 && lines != BonusLines.NeverRead) tracker.NoBonus(share, map);
            }
            else if (bonusRead)
            {
                tracker.Bonus(bonus, map);
            }
            time.Advance(TimeSpan.FromSeconds(0.5));
            tracker.BarGain(share + bonus, map);
            time.Advance(TimeSpan.FromSeconds(2.1 + _rng.NextDouble() * 2));
            Kills.Add(new SimKill(Stretch, phase, mob, share, bonus, seen, bonusRead, partner, d, r));
        }
    }

    /// <summary>Lets everything settle (the bar's grace periods), as at the end of a stretch.</summary>
    public void Pause() => time.Advance(TimeSpan.FromSeconds(30));
}
