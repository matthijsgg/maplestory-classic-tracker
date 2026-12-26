using MapleTracker.Core.GameData;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>EXP from about level 57, where the bar shows only a percentage ("EXP.[58.47%]").</summary>
public sealed class PercentOnlyExpTests : IDisposable
{
    private const string Map = "Ossyria: Somewhere";
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mt-percent-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static long Need(int level) => ExpTable.ToNext(level)!.Value;

    /// <summary>A character playing, and what its status bar shows of it.</summary>
    private sealed class Game
    {
        private readonly FakeTimeProvider _time;
        private int _lines;

        public Game(FakeTimeProvider time, int level, double percent, int? typed = null, bool boxes = true, bool rounded = false)
        {
            (_time, Level, Exp, Boxes, Rounded) = (time, level, (long)(percent / 100 * Need(level)), boxes, rounded);
            Known = new CharacterLevel(Settings, time);
            if (typed is not null) Known.Set(typed);
            Session = new TrackerSession(new PriceBook(), time: time, level: Known);
            Session.FeedMapName(Map);
            Show(3);
        }

        public CharacterSettings Settings { get; } = new();
        public CharacterLevel Known { get; }
        public TrackerSession Session { get; }
        public int Level { get; private set; }
        public long Exp { get; private set; }
        public long Gained { get; private set; }
        public bool Boxes { get; set; }

        /// <summary>What the level boxes are (mis)read as; null: right.</summary>
        public int? BoxesRead { get; set; }
        public bool Rounded { get; }
        public bool Messages { get; set; } = true;

        public ExpStats Stats => Session.Snapshot().Exp;
        public decimal Percent => Rounded ? Math.Round(Exp * 100m / Need(Level), 2) : Math.Floor(Exp * 10_000m / Need(Level)) / 100m;

        /// <summary>The status bar read this often, every half second.</summary>
        public void Show(int times)
        {
            for (var i = 0; i < times; i++)
            {
                _time.Advance(TimeSpan.FromMilliseconds(500));
                var exact = Need(Level) < 1_000_000;
                Session.FeedStatus(exact ? Exp : null, Percent, null, null, null, null);
                if (Boxes) Session.FeedLevel(BoxesRead ?? Level);
            }
        }

        public void Gain(long exp, bool message = true, int reads = 6)
        {
            Exp += exp;
            Gained += exp;
            while (Exp >= Need(Level))
            {
                Exp -= Need(Level);
                Level++;
            }
            if (message && Messages)
            {
                Session.FeedPartyPanel(null);
                // A line of its own each time: the row moves on.
                Session.FeedPickupLog([new PickupLogLine(_lines += 40, $"You received EXP (+{exp})")]);
            }
            Show(reads);
        }

        public void Die(double percent)
        {
            Exp -= (long)(percent / 100 * Need(Level));
            Show(6);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void An_hour_at_level_60_gives_exp_per_hour_within_one_percent(bool rounded, bool messages)
    {
        var g = new Game(_time, 60, 41.3, rounded: rounded) { Messages = messages };
        var random = new Random(3);
        var from = _time.GetUtcNow();
        for (var i = 0; i < 1200; i++) g.Gain(random.Next(3) switch { 0 => 95, 1 => 130, _ => 180 }); // one every 3 s
        var hours = (_time.GetUtcNow() - from).TotalHours;

        var s = g.Stats;
        Assert.Equal(1, hours, 2);
        Assert.InRange(s.PerHourSession, g.Gained / hours * 0.99, g.Gained / hours * 1.01);
        Assert.InRange(s.GainedSession, g.Gained - 250, g.Gained + 250); // rounding never piles up: two steps at most
        Assert.InRange(s.PerHourRecent, g.Gained / hours * 0.9, g.Gained / hours * 1.1);
        Assert.InRange(s.ExpToLevel!.Value, Need(60) - g.Exp - 250, Need(60) - g.Exp + 250);
        Assert.NotNull(s.TimeToLevel);
        Assert.True(s.Approximate);
        Assert.False(s.NeedsLevel);
        Assert.Equal((0, 0), (s.LevelUps, s.Deaths));
    }

    [Fact]
    public void Five_hundred_kills_smaller_than_a_step_add_up()
    {
        var g = new Game(_time, 70, 10, rounded: true) { Messages = false }; // a step is 206 EXP
        for (var i = 0; i < 500; i++) g.Gain(37);
        Assert.InRange(g.Stats.GainedSession, 500 * 37 - 420, 500 * 37 + 420);
    }

    [Fact]
    public void Messages_refine_the_figure_between_steps_but_never_beyond_one()
    {
        var g = new Game(_time, 70, 10.001);
        var step = Need(70) / 10_000;
        g.Gain(50);
        Assert.Equal(50, g.Stats.GainedSession);
        // Messages the bar never moves for (misread, or read twice): one step at most.
        for (var i = 0; i < 20; i++) g.Session.Exp.Message(50);
        Assert.InRange(g.Stats.GainedSession, step - 1, step + 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Crossing_from_the_exact_number_to_a_percentage_loses_and_doubles_nothing(bool boxes)
    {
        var g = new Game(_time, 56, 99.0, typed: 56, boxes: boxes);
        for (var i = 0; i < 120; i++) g.Gain(150); // 18,000: past level 57
        Assert.Equal(57, g.Level);
        var s = g.Stats;
        Assert.Equal(1, s.LevelUps);
        Assert.Equal(0, s.Deaths);
        Assert.Equal(57, g.Known.Level);
        Assert.False(g.Known.NeedsCheck);
        Assert.InRange(s.GainedSession, g.Gained - 250, g.Gained + 250);

        var maps = g.Session.Snapshot().ByMap!;
        Assert.Equal(s.GainedSession, maps.Sum(m => m.Exp));
        Assert.Equal([56, 57], maps.Select(m => m.Level!.Value).Order());
        Assert.True(maps.Single(m => m.Level == 57).ExpApproximate);
        Assert.Equal(Need(57), maps.Single(m => m.Level == 57).ExpRequirement);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Level_57_to_58_counts_once(bool boxes)
    {
        var g = new Game(_time, 57, 99.5, typed: 57, boxes: boxes);
        for (var i = 0; i < 100; i++) g.Gain(150);
        Assert.Equal(58, g.Level);
        var s = g.Stats;
        Assert.Equal((1, 0), (s.LevelUps, s.Deaths));
        Assert.Equal(58, g.Known.Level);
        Assert.InRange(s.GainedSession, g.Gained - 250, g.Gained + 250);
        Assert.InRange(s.CurrentExp!.Value, g.Exp - 250, g.Exp + 250);
    }

    [Fact]
    public void A_bar_that_goes_from_the_number_to_a_percentage_within_a_level_goes_on_from_the_number()
    {
        var level = new CharacterLevel(new CharacterSettings(), _time);
        level.Set(57);
        var s = new TrackerSession(new PriceBook(), time: _time, level: level);
        void Feed(long? exp, decimal pct)
        {
            for (var i = 0; i < 3; i++)
            {
                _time.Advance(TimeSpan.FromMilliseconds(500));
                s.FeedStatus(exp, pct, null, null, null, null);
            }
        }
        long At(decimal pct) => (long)(pct / 100 * Need(57));
        Feed(At(96.90m), 96.90m);
        Feed(At(96.95m), 96.95m);
        Feed(null, 97.00m);
        Feed(null, 97.10m);
        Assert.InRange(s.Exp.GainedSession, At(97.10m) - At(96.90m) - 5, At(97.10m) - At(96.90m) + 5);
        // And back.
        Feed(At(97.20m), 97.20m);
        Assert.InRange(s.Exp.GainedSession, At(97.20m) - At(96.90m) - 5, At(97.20m) - At(96.90m) + 5);
        Assert.False(s.Exp.PercentOnly);
    }

    [Fact]
    public void A_death_is_a_loss_and_no_level_up()
    {
        var g = new Game(_time, 60, 50);
        for (var i = 0; i < 10; i++) g.Gain(200);
        g.Die(5);
        for (var i = 0; i < 10; i++) g.Gain(200);
        var s = g.Stats;
        Assert.Equal((0, 1), (s.LevelUps, s.Deaths));
        Assert.InRange(s.LostSession, 0.05 * Need(60) - 300, 0.05 * Need(60) + 300);
        Assert.InRange(s.GainedSession, g.Gained - 400, g.Gained + 400);
    }

    [Fact]
    public void A_quest_reward_counts_with_the_next_gain()
    {
        var g = new Game(_time, 60, 50);
        g.Gain(200);
        g.Gain(60_000, message: false); // almost 5%, no message
        g.Gain(200);
        Assert.InRange(g.Stats.GainedSession, g.Gained - 250, g.Gained + 250);
    }

    [Theory]
    [InlineData(53.47)] // looks like a death
    [InlineData(5.84)]  // looks like a level-up
    [InlineData(68.47)] // looks like a quest
    [InlineData(58.97)] // looks like a few kills
    public void A_percentage_misread_for_a_while_counts_nothing(double misread)
    {
        var level = new CharacterLevel(new CharacterSettings(), _time);
        level.Set(60);
        var s = new TrackerSession(new PriceBook(), time: _time, level: level);
        void Feed(decimal pct, int times = 3)
        {
            for (var i = 0; i < times; i++)
            {
                _time.Advance(TimeSpan.FromMilliseconds(500));
                s.FeedStatus(null, pct, null, null, null, null);
            }
        }
        Feed(58.45m);
        Feed(58.46m);
        Feed((decimal)misread, 60); // the same picture misreads the same way every time
        Feed(58.47m);
        for (var p = 58.48m; p <= 59.50m; p += 0.01m) Feed(p);
        var exp = s.Snapshot().Exp;
        Assert.Equal((0, 0, 0L), (exp.LevelUps, exp.Deaths, exp.LostSession));
        Assert.InRange(exp.GainedSession, 0.0105 * Need(60) - 200, 0.0105 * Need(60) + 200);
    }

    [Theory]
    [InlineData(98.47)]
    [InlineData(8.47)]
    [InlineData(63.47)]
    public void A_first_percentage_that_was_misread_counts_nothing(double misread)
    {
        var level = new CharacterLevel(new CharacterSettings(), _time);
        level.Set(60);
        var s = new TrackerSession(new PriceBook(), time: _time, level: level);
        void Feed(decimal pct, int times = 3)
        {
            for (var i = 0; i < times; i++)
            {
                _time.Advance(TimeSpan.FromMilliseconds(500));
                s.FeedStatus(null, pct, null, null, null, null);
                s.FeedLevel(60);
            }
        }
        Feed((decimal)misread, 60);
        for (var p = 58.47m; p <= 59.50m; p += 0.01m) Feed(p);
        var exp = s.Snapshot().Exp;
        Assert.Equal((0, 0, 0L), (exp.LevelUps, exp.Deaths, exp.LostSession));
        Assert.InRange(exp.GainedSession, 0.0095 * Need(60), 0.0105 * Need(60));
        Assert.False(level.NeedsCheck);
    }

    [Fact]
    public void Percentages_alone_must_be_read_twice_in_a_row()
    {
        var level = new CharacterLevel(new CharacterSettings(), _time);
        level.Set(60);
        var s = new TrackerSession(new PriceBook(), time: _time, level: level);
        s.FeedStatus(null, 58.47m, null, null, null, null);
        s.FeedStatus(null, null, null, null, null, null);
        s.FeedStatus(null, 58.47m, null, null, null, null);
        Assert.False(s.Exp.PercentOnly);
        s.FeedStatus(null, 58.47m, null, null, null, null);
        Assert.True(s.Exp.PercentOnly);
    }

    [Fact]
    public void A_low_level_bar_without_its_number_is_no_percentage_bar()
    {
        var g = new Game(_time, 30, 20);
        g.Gain(500);
        g.Gain(500);
        var before = g.Stats;
        for (var i = 0; i < 10; i++) g.Session.FeedStatus(null, 25m, null, null, null, null);
        Assert.False(g.Session.Exp.PercentOnly);
        Assert.Equal(before.GainedSession, g.Stats.GainedSession);
        Assert.False(g.Stats.Approximate);
    }

    // ── The level ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Without_a_level_only_percent_per_hour_is_shown_until_it_is_given()
    {
        var g = new Game(_time, 60, 10, boxes: false);
        for (var i = 0; i < 200; i++) g.Gain(250);
        var s = g.Stats;
        Assert.True(s.NeedsLevel);
        Assert.Equal((0L, null, null), (s.GainedSession, s.CurrentExp, s.ExpToLevel));
        Assert.Equal(g.Percent, s.CurrentPercent);
        var percentPerHour = 250.0 * 1200 * 100 / Need(60);
        Assert.InRange(s.PercentPerHour!.Value, percentPerHour * 0.95, percentPerHour * 1.05);
        var eta = LevelEtas.Compute(g.Session.Snapshot(), LevelEtaBasis.Recent, []);
        Assert.InRange(eta.Time!.Value.TotalHours, (double)(100 - g.Percent) / percentPerHour * 0.95, (double)(100 - g.Percent) / percentPerHour * 1.05);
        Assert.False(g.Session.Snapshot().Idle!.IsIdle);

        // Given: EXP counts from here on, at the true rate from the start.
        g.Known.Set(60);
        g.Show(1);
        var before = g.Gained;
        for (var i = 0; i < 200; i++) g.Gain(250);
        s = g.Stats;
        Assert.False(s.NeedsLevel);
        Assert.InRange(s.GainedSession, g.Gained - before - 300, g.Gained - before + 300);
        Assert.InRange(s.PerHourSession, 300_000 * 0.98, 300_000 * 1.02);
        Assert.InRange(s.PerHourRecent, 300_000 * 0.98, 300_000 * 1.02);
    }

    [Fact]
    public void Boxes_that_disagree_with_the_level_known_are_asked_about_and_the_answer_holds()
    {
        var g = new Game(_time, 60, 10, typed: 60) { BoxesRead = 80 };
        g.Show(4);
        Assert.True(g.Known.NeedsCheck);
        Assert.Equal(60, g.Known.Level); // not followed silently
        Assert.Equal(80, g.Known.ScreenDisagrees);
        Assert.True(g.Stats.NeedsLevel);

        g.Known.Set(60); // "my level is right"
        for (var i = 0; i < 20; i++) g.Gain(250);
        Assert.False(g.Known.NeedsCheck);
        Assert.Equal(60, g.Known.Level);
        Assert.InRange(g.Stats.GainedSession, g.Gained - 250, g.Gained + 250);
        // Also after a restart.
        var again = new CharacterLevel(g.Settings, _time);
        again.Read(80);
        Assert.False(again.NeedsCheck);
    }

    [Fact]
    public void A_box_misread_for_a_moment_loses_nothing()
    {
        var g = new Game(_time, 60, 10);
        for (var i = 0; i < 10; i++) g.Gain(250);
        g.BoxesRead = 68;
        for (var i = 0; i < 3; i++) g.Gain(250);
        Assert.True(g.Stats.NeedsLevel);
        g.BoxesRead = null;
        for (var i = 0; i < 10; i++) g.Gain(250);
        Assert.False(g.Known.NeedsCheck);
        Assert.InRange(g.Stats.GainedSession, g.Gained - 250, g.Gained + 250);
    }

    [Fact]
    public void Boxes_one_ahead_while_the_bar_goes_on_are_no_level_up()
    {
        var g = new Game(_time, 68, 30);
        g.BoxesRead = 69;
        for (var i = 0; i < 10; i++) g.Gain(250);
        Assert.Equal(68, g.Known.Level);
        Assert.True(g.Known.NeedsCheck);
        Assert.Equal(0, g.Stats.LevelUps);
        g.Known.Set(68);
        g.Show(4);
        Assert.False(g.Known.NeedsCheck);
        for (var i = 0; i < 10; i++) g.Gain(250);
        Assert.False(g.Known.NeedsCheck);
    }

    [Fact]
    public void A_big_drop_while_the_boxes_keep_their_level_asks_and_counts_nothing()
    {
        var g = new Game(_time, 60, 90) { BoxesRead = 60 };
        g.Gain(200);
        var before = g.Stats.GainedSession;
        g.Die(60);
        for (var i = 0; i < 20; i++) g.Gain(200);
        Assert.Equal(before, g.Stats.GainedSession);
        Assert.Equal(0, g.Stats.LevelUps);
        Assert.True(g.Known.NeedsCheck);
    }

    [Fact]
    public void Boxes_and_the_exact_bar_together_settle_a_disagreement()
    {
        // Another character than the last one.
        var g = new Game(_time, 30, 20, typed: 60);
        g.Gain(1000);
        g.Gain(1000);
        Assert.Equal(30, g.Known.Level);
        Assert.False(g.Known.NeedsCheck);
    }

    // ── Kills ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Kills_count_without_a_bar_to_confirm_them_and_missed_ones_are_unknown()
    {
        var g = new Game(_time, 60, 10);
        for (var i = 0; i < 40; i++) g.Gain(150, message: i % 4 != 0); // one in four missed
        _time.Advance(TimeSpan.FromSeconds(30));
        var k = g.Session.Snapshot().Kills!;
        Assert.Equal(30, k.Seen);
        Assert.Equal((0L, 0L, 0L, 0L), (k.EstimatedMissed, k.OverCountedExp, k.OtherExp, k.BonusUnread));
        Assert.True(k.MissedUnknown);
    }

    [Fact]
    public void Drop_stretches_say_missed_kills_are_unknown_and_still_give_rates()
    {
        var g = new Game(_time, 60, 10);
        g.Session.MobsForMap = _ => [new MobInfo("Tauromacis", 150)];
        for (var i = 0; i < 20; i++)
        {
            g.Gain(150);
            if (i % 5 == 0) g.Session.FeedPickupLog([new PickupLogLine(100_000 + i * 40, "You have gained an item (Leather)")]);
        }
        var d = Assert.Single(g.Session.DropStretches());
        Assert.Null(d.MissedKills);
        Assert.Equal(20, d.Kills["Tauromacis"]);
        Assert.Equal(60, d.Level);
        var rates = Assert.Single(DropRates.Build([d], null, new DropTable(new Dictionary<string, IReadOnlyList<string>>())).Monsters);
        Assert.Equal(20, rates.Kills);
        Assert.Equal(0.2, Assert.Single(rates.Drops).Rate, 6);

        // With the exact number they are known.
        var low = new Game(_time, 40, 10);
        low.Session.MobsForMap = g.Session.MobsForMap;
        for (var i = 0; i < 5; i++) low.Gain(150);
        Assert.Equal(0, Assert.Single(low.Session.DropStretches()).MissedKills);
    }

    // ── Saving ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_session_log_says_the_exp_is_approximate_and_only_then()
    {
        var log = new SessionLog(Path.Combine(_dir, "sessions.jsonl"));
        foreach (var level in new[] { 40, 60 })
        {
            var g = new Game(_time, level, 10);
            for (var i = 0; i < 40; i++) g.Gain(200);
            log.Append(g.Session.StartedAt, g.Session.Snapshot(), g.Session.DropStretches());
        }
        var lines = File.ReadAllLines(log.FilePath);
        Assert.DoesNotContain("expApproximate", lines[0]);
        Assert.DoesNotContain("missedUnknown", lines[0]);

        var saved = new SessionHistory(log.FilePath).Read();
        Assert.Equal(0, saved.SkippedLines);
        Assert.Equal([false, true], saved.Sessions.Select(s => s.ExpApproximate));
        Assert.Equal([false, true], saved.Sessions.Select(s => s.ByMap![0].ExpApproximate));
        Assert.Equal([false, true], saved.Sessions.Select(s => s.Kills!.MissedUnknown));
        Assert.True(MapTierList.Build(saved.Sessions, null, new MapTierQuery(), _time.GetUtcNow()).NotEnoughData.Single().ExpApproximate);
    }

    [Fact]
    public void Timers_and_goals_remember_that_their_exp_is_approximate()
    {
        var g = new Game(_time, 60, 10);
        var book = new GoalBook();
        var context = new GoalContext(g.Session.StartedAt, 60, 0, true);
        var goal = book.Add(new Goal { Kind = GoalKind.GainExp, Target = 1_000_000 }, g.Session.Snapshot(), context);
        var timers = new StatTimers(["Spot"]);
        timers.Observe(g.Session.Snapshot());
        timers.Timers[0].Start(_time.GetUtcNow());
        Assert.False(goal.Approximate);
        g.Gain(500);
        timers.Observe(g.Session.Snapshot());
        book.Update(g.Session.Snapshot(), context);
        Assert.True(goal.Approximate);
        Assert.True(timers.Timers[0].Snapshot(_time.GetUtcNow()).ExpApproximate);
    }
}
