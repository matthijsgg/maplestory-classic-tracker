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
    public void A_party_episode_keeps_its_floors_and_the_list_has_one_party_line_per_mob()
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
        Assert.All(s.Lines.Where(l => l.Regime == KillRegime.Shared), l => Assert.Null(l.ExpEach));
        Assert.True(s.Lines.Count(l => l.Regime == KillRegime.Shared) <= 6); // 3 mobs, their "X or Y" pairs, unnamed
        Assert.Contains(s.Lines, l => l is { Regime: KillRegime.Solo, Mob: "Ribbon Pig", Probable: false });
    }

    [Fact]
    public void Without_mob_data_shared_kills_are_one_line_per_map_with_average_and_range()
    {
        var k = new KillTracker(_time);
        var sim = new PartySimulator(_time, k, RainMobs, 3, Rain);
        sim.Run(PartyPhase.Shared, 30, BonusLines.Read);
        sim.Pause();

        var s = k.Stats(TimeSpan.FromHours(1));
        var party = Assert.Single(s.Lines, l => l.Regime == KillRegime.Shared);
        Assert.Equal(30, party.Kills);
        Assert.Null(party.Mob);
        Assert.Equal(Rain, party.Map);
        var totals = sim.Kills.Select(x => x.Share + x.Bonus).ToList();
        Assert.Equal(totals.Min(), party.Min);
        Assert.Equal(totals.Max(), party.Max);
        Assert.Equal(totals.Average(), party.Average, 6);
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
    [InlineData("Bonus EXP (+4)", 4)]
    [InlineData("Party Bonus (+12)", 12)]
    [InlineData("You received bonus EXP (+1,204)", 1204)]
    [InlineData("(+7) Party Bonus", 7)]
    [InlineData("Bo?us EXP (+4)", 4)]
    public void Bonus_lines_parse(string line, long amount)
    {
        Assert.Equal(new PickupEvent(PickupKind.ExpBonus, amount), new PickupLogParser().Parse(line));
    }

    [Theory]
    [InlineData("Bonus Box (+1) earned (Etc)")]
    [InlineData("You received EXP (+40)")]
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
