using MapleTracker.Core.Diagnostics;
using MapleTracker.Core.Parsing;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>Kills in a party (docs/PARTY-EXP-PLAN.md): counts, regimes, missed kills, naming and saved data.</summary>
public class PartyKillTests
{
    private const string Rain = "Victoria Road: The Rain-Forest East of Henesys";
    private const string AntTunnel = "Dungeon: Ant Tunnel I";
    private static readonly IReadOnlyList<MobInfo> RainMobs = [new("Slime", 10), new("Orange Mushroom", 15), new("Ribbon Pig", 19)];

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 2, 13, 0, 0, TimeSpan.Zero));

    /// <summary>Solo, a duo, the partner AFK, away, and back: the stretches the plan's Step 2 asks for.</summary>
    private static readonly (PartyPhase Phase, int Kills)[] Session =
    [
        (PartyPhase.NoParty, 25), (PartyPhase.Shared, 40), (PartyPhase.Afk, 25), (PartyPhase.Away, 20), (PartyPhase.Shared, 30),
    ];

    private PartySimulator Simulate(KillTracker k, BonusLines lines, int seed = 1, double drop = 0)
    {
        var sim = new PartySimulator(_time, k, RainMobs, seed, Rain) { DropMessages = drop };
        foreach (var (phase, kills) in Session)
        {
            sim.Run(phase, kills, lines);
            sim.Pause();
        }
        return sim;
    }

    [Theory]
    [InlineData(BonusLines.Read)]
    [InlineData(BonusLines.SometimesMissed)]
    [InlineData(BonusLines.NeverRead)]
    public void Every_message_is_one_kill_and_party_bonus_leaves_no_phantom_kills(BonusLines lines)
    {
        var k = new KillTracker(_time);
        var sim = Simulate(k, lines);

        var s = k.Stats(TimeSpan.FromHours(1));
        Assert.Equal(sim.Kills.Count, s.Seen);
        Assert.Equal(0, s.EstimatedMissed);
        Assert.Equal(0, s.OtherExp);
        Assert.Equal(sim.Kills.Sum(x => x.Share + x.Bonus), s.Exp);
    }

    [Theory]
    [InlineData(BonusLines.Read, 1)]
    [InlineData(BonusLines.SometimesMissed, 2)]
    [InlineData(BonusLines.NeverRead, 3)]
    public void Each_kill_gets_the_regime_of_its_stretch(BonusLines lines, int seed)
    {
        var k = new KillTracker(_time);
        var sim = Simulate(k, lines, seed);

        var all = k.All();
        Assert.Equal(sim.Kills.Count, all.Count);
        // Allow a few kills' lag at each switch; after that every kill must be right.
        foreach (var stretch in sim.Kills.Select((x, i) => (x, i)).GroupBy(x => x.x.Stretch))
        foreach (var (truth, i) in stretch.Skip(KillRegimes.SwitchAfter))
            Assert.True(all[i].Kill.Regime == truth.Expected,
                $"kill {i} ({truth.Phase}, {truth.Share}+{truth.Bonus}): {all[i].Kill.Regime}, expected {truth.Expected}");
    }

    [Theory]
    [InlineData(BonusLines.Read)]
    [InlineData(BonusLines.NeverRead)]
    public void Solo_stretches_name_mobs_exactly(BonusLines lines)
    {
        var k = new KillTracker(_time);
        var sim = Simulate(k, lines);

        var all = k.All(_ => RainMobs);
        foreach (var stretch in sim.Kills.Select((x, i) => (x, i)).Where(x => x.x.Expected == KillRegime.Solo).GroupBy(x => x.x.Stretch))
        foreach (var (truth, i) in stretch.Skip(KillRegimes.SwitchAfter))
        {
            Assert.Equal(truth.Mob.Name, all[i].Mob);
            Assert.False(all[i].Probable);
        }
    }

    public static TheoryData<string, int, int, double> Parties => new()
    {
        { "duo, same level", 25, 25, 0.1 },
        { "duo, you higher", 30, 20, 0.1 },
        { "you lower, bigger bonus", 20, 40, 0.2 },
    };

    [Theory]
    [MemberData(nameof(Parties))]
    public void Shared_kills_are_named_from_floors_and_bands_and_never_wrongly(string party, int me, int partner, double bonus)
    {
        IReadOnlyList<MobInfo> mobs = [new("Slime", 10), new("Orange Mushroom", 15), new("Ribbon Pig", 19), new("Stump", 42)];
        int count = 0, named = 0, single = 0;
        for (var seed = 1; seed <= 20; seed++)
        {
            var k = new KillTracker(_time);
            var sim = new PartySimulator(_time, k, mobs, seed, Rain) { MyLevel = me, PartnerLevel = partner, BonusRatio = bonus };
            sim.Run(PartyPhase.NoParty, 20, BonusLines.Read);
            sim.Run(PartyPhase.Shared, 60, BonusLines.Read);
            sim.Pause();

            var all = k.All(_ => mobs);
            var shared = sim.Kills.Select((x, i) => (Truth: x, Read: all[i])).Where(x => x.Truth.Phase == PartyPhase.Shared).ToList();
            Assert.All(shared, x => Assert.Equal(KillRegime.Shared, x.Read.Kill.Regime));
            // Named kills name the right mob ("X or Y" holds it): never a wrong one.
            Assert.All(shared.Where(x => x.Read.Mob is not null), x =>
            {
                Assert.True(x.Read.Mob!.Split(" or ").Contains(x.Truth.Mob.Name),
                    $"{party}, seed {seed}: {x.Truth.Share} from a {x.Truth.Mob.Name} named {x.Read.Mob}");
                Assert.True(x.Read.Probable);
            });
            count += shared.Count;
            named += shared.Count(x => x.Read.Mob is not null);
            single += shared.Count(x => x.Read.Mob is { } m && !m.Contains(" or "));
        }
        // Most kills get a name (one mob, or one of two), a fair part of them one mob only.
        Assert.True(named >= count * 0.6, $"{party}: {named} of {count} named");
        Assert.True(single >= count * 0.15, $"{party}: {single} of {count} named as one mob");
    }

    [Fact]
    public void A_party_episode_keeps_its_floors_and_the_list_has_one_line_per_mob()
    {
        var k = new KillTracker(_time);
        var sim = new PartySimulator(_time, k, RainMobs, 7, Rain);
        sim.Run(PartyPhase.NoParty, 20, BonusLines.Read);
        sim.Run(PartyPhase.Shared, 80, BonusLines.Read);
        sim.Pause();

        var s = k.Stats(TimeSpan.FromHours(1), _ => RainMobs);
        var episode = Assert.Single(s.Episodes!);
        Assert.Equal(80, episode.Kills);
        Assert.Contains(4L, episode.Floors); // Slime: 10 × 0.8 × ½
        // Per mob, solo and party kills together: no mob twice.
        var named = s.Lines.Where(l => l.Mob is not null).Select(l => l.Mob).ToList();
        Assert.Equal(named.Distinct().Count(), named.Count);
        var pig = Assert.Single(s.Lines, l => l.Mob == "Ribbon Pig");
        Assert.True(pig.Kills > sim.Kills.Count(x => x is { Phase: PartyPhase.NoParty, Mob.Name: "Ribbon Pig" }));
        Assert.True(pig.Probable); // with party kills named from their share
    }

    [Fact]
    public void Without_mob_data_party_kills_are_listed_by_amount_and_never_by_map()
    {
        const string Ant = "Dungeon: Ant Tunnel I", Ant2 = "Dungeon: Ant Tunnel II";
        var k = new KillTracker(_time);
        k.PartyPanel(new PartyPanelState(2, 2));
        foreach (var map in new[] { Ant, Ant2 })
        for (var i = 0; i < 4; i++)
        {
            k.Kill(23, map, bonus: 2);               // yours
            k.Kill(15, map, bonus: 2, partner: true); // your partner's
        }
        k.Kill(9, Ant, bonus: 1);  // damage split: amounts seen once
        k.Kill(11, Ant, bonus: 1);

        var s = k.Stats(TimeSpan.FromHours(1));
        Assert.Equal(3, s.Lines.Count);
        Assert.Contains(new KillLine(null, 23, 8, 200, false) { Regime = KillRegime.Shared, Min = 25, Max = 25 }, s.Lines);
        Assert.Contains(new KillLine(null, 15, 8, 136, false) { Regime = KillRegime.Shared, Min = 17, Max = 17 }, s.Lines);
        var rest = Assert.Single(s.Lines, l => l.ExpEach is null);
        Assert.Equal((2L, 10L, 12L), (rest.Kills, rest.Min!.Value, rest.Max!.Value));
        Assert.Equal(8, s.PartnerKills);
        Assert.Equal(34, s.PartyBonusExp);
    }

    /// <summary>
    /// 2026-12-06: a party member's kill (a yellow EXP line) gives you EXP, but it is not your kill. The kill count and
    /// kills per hour are yours only; the party's kills are a count of their own. Missed kills (bar EXP without a line
    /// read) can't be told apart, so they are shared out as the kills read were.
    /// </summary>
    [Fact]
    public void Only_your_own_kills_count_as_yours()
    {
        var k = new KillTracker(_time);
        k.PartyPanel(new PartyPanelState(3, 3));
        for (var i = 0; i < 3; i++)
        {
            k.Kill(23, AntTunnel, bonus: 2);                 // yours
            k.BarGain(25, AntTunnel);
            _time.Advance(TimeSpan.FromSeconds(1));
            for (var j = 0; j < 2; j++)
            {
                k.Kill(15, AntTunnel, bonus: 2, partner: true); // a partner's
                k.BarGain(17, AntTunnel);
                _time.Advance(TimeSpan.FromSeconds(1));
            }
        }
        k.BarGain(17 * 3, AntTunnel); // three kills whose lines weren't read
        _time.Advance(TimeSpan.FromSeconds(30));

        var s = k.Stats(TimeSpan.FromHours(1));
        Assert.Equal(9, s.Seen);
        Assert.Equal(6, s.PartnerKills);
        Assert.Equal(3, s.EstimatedMissed);
        Assert.Equal(12, s.Total);
        Assert.Equal(4, s.OwnKills);  // 3 read, and a third of the 3 missed
        Assert.Equal(8, s.PartyKills);
        Assert.Equal(4, s.KillsPerHour, 3);
        Assert.Equal(8, s.PartyKillsPerHour, 3);
    }

    [Fact]
    public void Solo_every_kill_is_yours()
    {
        var k = new KillTracker(_time);
        k.Kill(41, AntTunnel);
        k.BarGain(41, AntTunnel);
        _time.Advance(TimeSpan.FromSeconds(30));
        var s = k.Stats(TimeSpan.FromHours(1));
        Assert.Equal((1L, 0L, 1.0), (s.OwnKills, s.PartyKills, s.KillsPerHour));
    }

    /// <summary>
    /// The Ant Tunnel on 2026-12-04: a Horny Mushroom gives 41 solo; in the duo 23 for yours (+2 bonus) and 15 for your
    /// partner's (+2), and now and then a Zombie Mushroom (its EXP here is made up). The list has one line per monster
    /// over all maps; where the EXP fits two monsters the line says so ("X or Y"), never a wrong name.
    /// </summary>
    /// <remarks>
    /// Your 23 and 15 also fit a Zombie Mushroom with a partner of about level 88 (r = 0.23: 15 its floor): the amounts
    /// alone can't rule that out, so those stay "Horny Mushroom or Zombie Mushroom". Its own floor (29) fits only it.
    /// </remarks>
    [Fact]
    public void With_a_monster_list_kills_are_one_line_per_monster_your_partners_too()
    {
        const string Ant = "Dungeon: Ant Tunnel I", Ant2 = "Dungeon: Ant Tunnel II";
        IReadOnlyList<MobInfo> mobs = [new("Horny Mushroom", 41), new("Zombie Mushroom", 80)];
        var k = new KillTracker(_time);
        k.PartyPanel(new PartyPanelState(2, 1));
        k.Kill(41, Ant);
        k.Kill(41, Ant2);
        k.PartyPanel(new PartyPanelState(2, 2));
        foreach (var map in new[] { Ant, Ant2 })
        for (var i = 0; i < 20; i++)
        {
            k.Kill(23, map, bonus: 2);
            k.Kill(15, map, bonus: 2, partner: true);
            if (i % 5 == 0) k.Kill(29, map, bonus: 3, partner: true); // a Zombie Mushroom's floor
        }

        var s = k.Stats(TimeSpan.FromHours(1), _ => mobs);
        var lines = string.Join("; ", s.Lines.Select(l => $"{l.Kills}× {l.Mob ?? "?"}"));
        Assert.True(s.Lines.Count == 3, lines); // one per name, both maps together
        Assert.True(s.Lines.Single(l => l.Mob == "Horny Mushroom").Kills == 2, lines);
        Assert.True(s.Lines.Single(l => l.Mob == "Zombie Mushroom").Kills == 8, lines);
        Assert.True(s.Lines.Single(l => l.Mob == "Horny Mushroom or Zombie Mushroom").Kills == 80, lines);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    public void With_partner_kills_read_a_named_kill_is_never_the_wrong_mob(int members)
    {
        IReadOnlyList<MobInfo> mobs = [new("Slime", 10), new("Orange Mushroom", 15), new("Ribbon Pig", 19), new("Stump", 42)];
        int count = 0, named = 0;
        for (var seed = 1; seed <= 20; seed++)
        {
            var k = new KillTracker(_time);
            var sim = new PartySimulator(_time, k, mobs, seed, Rain) { Members = members, PartnerKills = true, MyLevel = 25, PartnerLevel = 28 };
            sim.Run(PartyPhase.NoParty, 20, BonusLines.Read);
            sim.Run(PartyPhase.Shared, 60, BonusLines.Read);
            sim.Pause();

            var all = k.All(_ => mobs);
            foreach (var (truth, read) in sim.Kills.Zip(all).Where(x => x.First.Phase == PartyPhase.Shared && x.Second.Mob is not null))
                Assert.True(read.Mob!.Split(" or ").Contains(truth.Mob.Name),
                    $"{members} members, seed {seed}: {truth.Share}{(truth.Partner ? " (partner)" : "")} from a {truth.Mob.Name} named {read.Mob}");
            count += sim.Kills.Count(x => x.Phase == PartyPhase.Shared);
            named += sim.Kills.Zip(all).Count(x => x.First.Phase == PartyPhase.Shared && x.Second.Mob is not null);
        }
        // A duo's shares are big enough to name most kills; bigger parties' shares get small, and fewer are named.
        if (members == 2) Assert.True(named >= count * 0.3, $"{members} members: {named} of {count} named");
    }

    public static TheoryData<int, BonusLines> Sizes => new()
    {
        { 2, BonusLines.Read }, { 3, BonusLines.Read }, { 4, BonusLines.Read }, { 5, BonusLines.Read }, { 6, BonusLines.Read },
        { 2, BonusLines.SometimesMissed }, { 4, BonusLines.SometimesMissed }, { 6, BonusLines.SometimesMissed },
        { 2, BonusLines.NeverRead }, { 3, BonusLines.NeverRead }, { 6, BonusLines.NeverRead },
    };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Every_party_size_counts_each_kill_once_with_partner_kills_and_the_bonus(int members, BonusLines lines)
    {
        IReadOnlyList<MobInfo> ants = [new("Horny Mushroom", 40), new("Zombie Mushroom", 70)];
        for (var seed = 1; seed <= 5; seed++)
        {
            var k = new KillTracker(_time);
            var sim = new PartySimulator(_time, k, ants, seed, Rain) { Members = members, PartnerKills = true, PartnerLevel = 30, MyLevel = 27 };
            sim.Run(PartyPhase.Away, 10, lines);
            sim.Pause();
            sim.Run(PartyPhase.Shared, 60, lines);
            sim.Pause();

            var s = k.Stats(TimeSpan.FromHours(1));
            var label = $"{members} members, {lines}, seed {seed}";
            Assert.True(sim.Kills.Count == s.Seen, $"{label}: {s.Seen} kills counted of {sim.Kills.Count}");
            Assert.True(s.EstimatedMissed == 0 && s.OtherExp == 0, $"{label}: {s.EstimatedMissed} missed, {s.OtherExp} other EXP");
            Assert.Equal(sim.Kills.Sum(x => x.Share + x.Bonus), s.Exp);
            Assert.Equal(sim.Kills.Count(x => x.Partner), s.PartnerKills);
            Assert.True(sim.Kills.Sum(x => x.Bonus) == s.PartyBonusExp, $"{label}: bonus {s.PartyBonusExp}, really {sim.Kills.Sum(x => x.Bonus)}");
            // Every kill of the party stretch is shared (yours after a few kills' lag; your partners' at once).
            var all = k.All();
            foreach (var (truth, i) in sim.Kills.Select((x, i) => (x, i)).Where(x => x.x.Phase == PartyPhase.Shared))
                if (truth.Partner || i >= 10 + KillRegimes.SwitchAfter)
                    Assert.True(all[i].Kill.Regime == KillRegime.Shared, $"{label}: kill {i} {all[i].Kill.Describe()}");
        }
    }

    [Theory]
    [InlineData(BonusLines.NeverRead, 11)]
    [InlineData(BonusLines.NeverRead, 12)]
    [InlineData(BonusLines.Read, 13)]
    [InlineData(BonusLines.SometimesMissed, 14)]
    public void Missed_kills_are_estimated_from_the_recent_kills_of_the_same_regime(BonusLines lines, int seed)
    {
        var k = new KillTracker(_time);
        var sim = new PartySimulator(_time, k, RainMobs, seed, Rain) { DropMessages = 0.05 };
        long before = 0;
        foreach (var phase in new[] { PartyPhase.Away, PartyPhase.Shared, PartyPhase.Away })
        {
            sim.Run(phase, 80, lines);
            sim.Pause();
            var estimated = k.Stats(TimeSpan.FromHours(1)).EstimatedMissed - before;
            before += estimated;
            var truth = sim.Kills.Count(x => x.Stretch == sim.Stretch && !x.MessageSeen);
            Assert.True(Math.Abs(estimated - truth) <= 1, $"{phase}: estimated {estimated} missed kills, really {truth}");
        }
    }

    [Fact]
    public void A_party_panel_without_a_lit_partner_means_solo_even_without_bar_or_bonus_lines()
    {
        var k = new KillTracker(_time);
        k.PartyPanel(new PartyPanelState(2, 1)); // partner grey: away
        k.Kill(12, Rain);
        k.PartyPanel(new PartyPanelState(2, 2)); // partner lit: can't tell from the panel
        k.Kill(7, Rain);

        var all = k.All();
        Assert.Equal(KillRegime.Solo, all[0].Kill.Regime);
        Assert.Equal(KillRegime.Unknown, all[1].Kill.Regime);
        var party = k.Stats(TimeSpan.FromMinutes(5)).Party!;
        Assert.Equal((2, 1), (party.Members!.Value, party.LitOthers!.Value));
    }

    [Fact]
    public void No_party_panel_means_no_party_also_after_leaving_one()
    {
        var k = new KillTracker(_time);
        k.PartyPanel(new PartyPanelState(2, 2));
        k.Kill(7, Rain);
        k.PartyPanel(null); // left the party: the panel is gone
        k.Kill(19, Rain);
        _time.Advance(TimeSpan.FromSeconds(10)); // not read since (inventory open): stale, so can't tell
        k.Kill(15, Rain);

        Assert.Equal([KillRegime.Unknown, KillRegime.Solo, KillRegime.Solo], k.All().Select(x => x.Kill.Regime));
        Assert.Null(k.Stats(TimeSpan.FromMinutes(5)).Party!.Members);
    }

    [Fact]
    public void A_bonus_line_proves_a_party_when_the_panel_is_covered()
    {
        var k = new KillTracker(_time);
        k.PartyPanel(new PartyPanelState(2, 2));
        k.Kill(9, Rain);
        k.PartyPanel(null); // a window over the panel the engine doesn't know about
        k.Kill(7, Rain);    // looked like no party ...
        k.Kill(40, Rain);
        k.Bonus(4, Rain);   // ... but a bonus line means there is one
        k.Kill(6, Rain);    // panel still not found: not solo; nothing else says otherwise, so still shared
        k.PartyPanel(null);
        k.Kill(5, Rain);

        Assert.Equal([KillRegime.Unknown, KillRegime.Unknown, KillRegime.Shared, KillRegime.Shared, KillRegime.Shared],
            k.All().Select(x => x.Kill.Regime));

        k.PartyPanel(new PartyPanelState(2, 1)); // seen again: partner away
        k.PartyPanel(null);                      // and then gone: left the party
        k.Kill(19, Rain);
        Assert.Equal(KillRegime.Solo, k.All()[^1].Kill.Regime);
    }

    [Fact]
    public void A_bonus_line_whose_exp_line_was_missed_is_one_estimated_shared_kill()
    {
        var k = new KillTracker(_time);
        k.PartyPanel(new PartyPanelState(2, 2));
        k.Kill(40, Rain);
        k.Bonus(4, Rain);
        k.BarGain(44, Rain);
        _time.Advance(TimeSpan.FromSeconds(3));
        k.Bonus(5, Rain); // its "You received EXP (+50)" faded unread
        k.BarGain(55, Rain);
        _time.Advance(TimeSpan.FromSeconds(30));

        var s = k.Stats(TimeSpan.FromMinutes(5));
        Assert.Equal(1, s.Seen);
        Assert.Equal(1, s.EstimatedMissed);
        Assert.Equal(0, s.OtherExp);
        Assert.Equal(0, s.OverCountedExp);
        Assert.Equal(99, s.Exp);
    }

    [Fact]
    public void Bonus_exp_on_the_bar_without_its_line_is_counted_as_unread_for_diagnostics()
    {
        var k = new KillTracker(_time);
        k.PartyPanel(new PartyPanelState(2, 2));
        k.Kill(40, Rain);
        k.BarGain(44, Rain); // the yellow "+4" line wasn't read
        _time.Advance(TimeSpan.FromSeconds(30));

        var s = k.Stats(TimeSpan.FromMinutes(5));
        Assert.Equal(1, k.BonusUnreadCount);
        Assert.Equal(4, s.BonusUnread);
        Assert.Equal(0, s.EstimatedMissed);
        Assert.Equal(0, s.OtherExp);
        Assert.Equal("Exp 40+4? shared", k.Recent(1).Single().Describe());
    }

    [Fact]
    public void Small_unexplained_exp_is_no_bonus_when_nobody_could_share()
    {
        var k = new KillTracker(_time);
        k.PartyPanel(null); // no party panel: not in a party
        k.Kill(40, Rain);
        k.BarGain(44, Rain);
        _time.Advance(TimeSpan.FromSeconds(30));

        var s = k.Stats(TimeSpan.FromMinutes(5));
        Assert.Equal(0, k.BonusUnreadCount);
        Assert.Equal(4, s.OtherExp);
    }

    [Fact]
    public void The_session_pairs_a_bonus_line_with_the_exp_line_above_it()
    {
        var s = new TrackerSession(new PriceBook(), time: _time);
        s.FeedMapName(Rain);
        s.FeedPartyPanel(2, 2);
        s.FeedStatus(1000, 10.00m, null, null, null, null);
        _time.Advance(TimeSpan.FromSeconds(1));
        s.FeedStatus(1000, 10.00m, null, null, null, null);
        _time.Advance(TimeSpan.FromSeconds(1));

        // The bonus line is read before its EXP line is sure (the EXP line has an unknown character).
        var counted = s.FeedPickupLog([new PickupLogLine(-2, "You received EX? (+40)"), new PickupLogLine(-1, "Bonus EXP (+4)")]);
        Assert.Equal([PickupKind.Exp, PickupKind.ExpBonus], counted.Select(e => e.Kind));
        s.FeedStatus(1044, 10.44m, null, null, null, null);
        _time.Advance(TimeSpan.FromSeconds(1));
        s.FeedStatus(1044, 10.44m, null, null, null, null);
        _time.Advance(TimeSpan.FromSeconds(30));

        var kills = s.Snapshot().Kills!;
        Assert.Equal(1, kills.Seen);
        Assert.Equal(0, kills.EstimatedMissed);
        Assert.Equal(0, kills.OtherExp);
        Assert.Equal(44, kills.Exp);
        Assert.Equal(KillRegime.Shared, kills.Party!.Regime);
        Assert.Equal(40, kills.PartyAmountsByMap![Rain].Single().Key);
    }

    [Fact]
    public void A_yellow_exp_line_is_a_party_members_kill_and_both_kinds_of_kill_get_their_bonus()
    {
        // As in the Ant Tunnel on 2026-12-04: your kill (white) and your partner's (yellow), each with its bonus line.
        var log = new PickupLogTracker(new PickupLogParser(), _time);
        var counted = log.Feed([
            new PickupLogLine(-4, "You received EXP (+23)"), new PickupLogLine(-3, "Bonus EXP for PARTY (+2)", Yellow: true),
            new PickupLogLine(-2, "You received EXP (+15)", Yellow: true), new PickupLogLine(-1, "Bonus EXP for PAR? (+2)", Yellow: true),
        ]);
        _time.Advance(TimeSpan.FromSeconds(0.5));
        counted = counted.Concat(log.Feed([
            new PickupLogLine(-4, "You received EXP (+23)"), new PickupLogLine(-3, "Bonus EXP for PARTY (+2)", Yellow: true),
            new PickupLogLine(-2, "You received EXP (+15)", Yellow: true), new PickupLogLine(-1, "Bonus EXP for PAR? (+2)", Yellow: true),
        ])).ToList();
        Assert.Equal(
            [new PickupEvent(PickupKind.Exp, 23), new PickupEvent(PickupKind.ExpBonus, 2),
             new PickupEvent(PickupKind.ExpPartner, 15), new PickupEvent(PickupKind.ExpBonus, 2)],
            counted);
    }

    [Fact]
    public void The_session_counts_a_partners_kill_and_its_bonus_and_adds_up_the_bonus()
    {
        var s = new TrackerSession(new PriceBook(), time: _time);
        s.FeedMapName("Dungeon: Ant Tunnel I");
        s.FeedPartyPanel(3, 2);
        s.FeedStatus(6802, 10.68m, null, null, null, null);
        _time.Advance(TimeSpan.FromSeconds(1));
        s.FeedStatus(6802, 10.68m, null, null, null, null);
        _time.Advance(TimeSpan.FromSeconds(1));

        s.FeedPickupLog([new PickupLogLine(-2, "You received EXP (+15)", Yellow: true),
            new PickupLogLine(-1, "Bonus EXP for PARTY (+2)", Yellow: true)]);
        s.FeedStatus(6819, 10.71m, null, null, null, null);
        _time.Advance(TimeSpan.FromSeconds(1));
        s.FeedStatus(6819, 10.71m, null, null, null, null);
        _time.Advance(TimeSpan.FromSeconds(30));

        var kills = s.Snapshot().Kills!;
        Assert.Equal((1L, 0L, 0L, 17L), (kills.Seen, kills.EstimatedMissed, kills.OtherExp, kills.Exp));
        Assert.Equal((1L, 2L), (kills.PartnerKills, kills.PartyBonusExp));
        Assert.Equal(0, s.Snapshot().ByMap!.Sum(m => m.Kills)); // the map tier list's kills/h is of your own kills
        Assert.Equal("Exp 15+2 shared partner", s.DescribeRecentKills(1).Single());
    }

    [Fact]
    public void An_exp_line_with_another_message_under_it_had_no_bonus()
    {
        var log = new PickupLogTracker(new PickupLogParser(), _time);
        log.Feed([new PickupLogLine(-1, "You received EXP (+19)")]);
        Assert.Empty(log.ExpWithoutBonus);
        log.Feed([new PickupLogLine(-2, "You received EXP (+19)"), new PickupLogLine(-1, "You gained mesos (+12)")]);
        Assert.Equal([19L], log.ExpWithoutBonus);
        log.Feed([new PickupLogLine(-3, "You received EXP (+19)"), new PickupLogLine(-2, "You gained mesos (+12)"),
            new PickupLogLine(-1, "You received EXP (+7)")]);
        Assert.Empty(log.ExpWithoutBonus); // reported once
    }

    [Theory]
    [InlineData("Bonus EXP for PARTY (+2)", 2)] // Classic, 2026-12-04
    [InlineData("Bonus EXP for PAR? (+2)", 2)]  // "TY" touch: the glyph reader doesn't know them together
    [InlineData("Bonus E?P fo? PAR? (+2)", 2)]
    [InlineData("Bonus EXP (+4)", 4)]
    [InlineData("Party Bonus (+12)", 12)]
    [InlineData("You received bonus EXP (+1,204)", 1204)]
    [InlineData("(+7) Party Bonus", 7)]
    [InlineData("Bo?us EXP (+4)", 4)]
    [InlineData("Bonus EXP for PAR? ('1)", 1)]          // 2026-12-05: the plus read as a quote
    [InlineData("Bonu? E'?P for ?AR?' ?+1)", 1)]        // the bracket read as '?'
    // 2026-12-06, a party of three: "Bonus" lost or garbled, "for PARTY" and the amount read.
    [InlineData("?or PAR? (+2)", 2)]
    [InlineData("for PAR?? (+2)", 2)]                   // "PAR??" is no "earned"
    [InlineData("Bonu ? EXP for PAR? (+2)", 2)]
    [InlineData("??us EXP fo? PARTY (+2)", 2)]
    [InlineData("P??r PAR? (+4)", 4)]
    [InlineData("P for P?? (+2)", 2)]
    public void Bonus_lines_parse(string line, long amount)
    {
        Assert.Equal(new PickupEvent(PickupKind.ExpBonus, amount), new PickupLogParser().Parse(line));
    }

    [Theory]
    [InlineData("Bonus Box (+1) earned (Etc)")]
    [InlineData("You received EXP (+40)")]
    [InlineData("You received E?P (+12)")]
    [InlineData("Bonus EXP for PAR? (+2?")]  // the amount itself unread: never guessed
    [InlineData("Bonus ?P for P?? (?2)")]
    public void Other_lines_are_no_bonus_lines(string line)
    {
        Assert.NotEqual(PickupKind.ExpBonus, new PickupLogParser().Parse(line)?.Kind);
    }

    [Fact]
    public void Unread_bonus_lines_get_a_diagnostics_screenshot()
    {
        var policy = new ScreenshotPolicy();
        var now = _time.GetUtcNow();
        var signals = new ScreenshotSignals(StatusReadable: true, PickupLineUnread: false, PickupRecognized: true,
            InventoryOpen: false, HpOrMpJumped: false, MapChanged: false, LevelUp: false, Death: false, ExpBonusUnread: true);
        Assert.Equal("exp-bonus-unread", policy.Decide(now, signals));
    }

    [Fact]
    public void Sessions_keep_solo_and_party_amounts_apart()
    {
        var s = new TrackerSession(new PriceBook(), time: _time);
        var sim = new PartySimulator(_time, s.Kills, [new MobInfo("Stump", 100)], 5, Rain); // shares big enough to read the bonus % from
        sim.Run(PartyPhase.Away, 15, BonusLines.Read);
        sim.Run(PartyPhase.Shared, 30, BonusLines.Read);
        sim.Pause();

        var record = SessionRecord.From(s.StartedAt, s.Snapshot());
        var kills = record.Kills!;
        Assert.Equal(45, kills.ExpAmountsByMap![Rain].Values.Sum());
        Assert.Equal(15, kills.SoloAmountsByMap![Rain].Values.Sum());
        Assert.Equal(30, kills.PartyAmountsByMap![Rain].Values.Sum());
        var episode = Assert.Single(kills.PartyEpisodes!);
        Assert.Equal(30, episode.Kills);
        Assert.Equal(10, episode.BonusPercent);
        Assert.Contains(kills.ByMob!, l => l.Party == true);

        // Older lines have only the amounts: they read back as unknown.
        var json = System.Text.Json.JsonSerializer.Serialize(record, SessionLog.Json);
        var back = System.Text.Json.JsonSerializer.Deserialize<SessionRecord>(json, SessionLog.Json)!;
        Assert.Equal(30, back.Kills!.PartyAmountsByMap![Rain].Values.Sum());
    }
}
