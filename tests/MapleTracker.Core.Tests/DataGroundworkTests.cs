using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

public class CharacterLevelTests
{
    private readonly CharacterSettings _settings = new();
    private readonly CharacterLevel _level;
    private int _changes;

    public CharacterLevelTests()
    {
        _level = new CharacterLevel(_settings);
        _level.Changed += () => _changes++;
    }

    [Fact]
    public void Counts_up_on_level_ups_once_set()
    {
        _level.LevelUp();
        Assert.Null(_level.Level); // not set: nothing to count from

        _level.Set(41);
        _level.LevelUp();
        Assert.Equal(42, _level.Level);
        Assert.Equal(42, _settings.Level);
        Assert.False(_level.NeedsCheck);
        Assert.Equal(2, _changes);
    }

    [Fact]
    public void The_same_requirement_again_is_fine()
    {
        _level.Set(30);
        _level.Learned(100_000);
        _level.Learned(101_000); // within the 1% each learning may be off
        Assert.False(_level.NeedsCheck);
        Assert.Equal(100_000, _settings.Requirement);
    }

    [Fact]
    public void Another_requirement_at_the_same_level_means_a_missed_level_up()
    {
        _level.Set(30);
        _level.Learned(100_000);
        // Restarted later: the tracker was off while levelling, so our count is still 30.
        var again = new CharacterLevel(_settings);
        again.Learned(115_000);
        Assert.True(again.NeedsCheck);
        Assert.Equal(30, again.Level); // kept, but marked
    }

    [Fact]
    public void After_a_level_up_the_requirement_must_grow_a_believable_amount()
    {
        _level.Set(30);
        _level.Learned(100_000);
        _level.LevelUp();
        _level.Learned(112_000);
        Assert.False(_level.NeedsCheck);

        _level.LevelUp();
        _level.Learned(90_000); // lower than the level before: wrong
        Assert.True(_level.NeedsCheck);

        _level.Set(5);
        _level.Learned(135);
        _level.LevelUp();
        _level.Learned(372); // level 5 → 6 nearly triples, and is fine
        Assert.False(_level.NeedsCheck);
        _level.LevelUp();
        _level.Learned(2_000); // far more than one level's growth
        Assert.True(_level.NeedsCheck);
    }

    [Fact]
    public void Setting_the_level_clears_the_check()
    {
        _level.Set(30);
        _level.Learned(100_000);
        _level.Learned(150_000);
        Assert.True(_level.NeedsCheck);
        _level.Set(33);
        Assert.False(_level.NeedsCheck);
        Assert.Null(_settings.Requirement);
        Assert.Throws<ArgumentOutOfRangeException>(() => _level.Set(0));
    }
}

public class MapStatsTests
{
    private readonly FakeTimeProvider _time = new();

    private static void Status(TrackerSession s, long exp, decimal pct)
    {
        s.FeedStatus(exp, pct, null, null, null, null);
    }

    private void Step(TrackerSession s, long exp, decimal pct)
    {
        _time.Advance(TimeSpan.FromSeconds(10));
        Status(s, exp, pct);
        Status(s, exp, pct); // changed values must be read twice
    }

    [Fact]
    public void Gains_go_to_the_map_they_were_made_on()
    {
        var prices = new PriceBook();
        prices.Set(new ItemPrice("Tree Branch", 10, null, 25, PriceSource.Manual));
        var s = new TrackerSession(prices, time: _time);

        Step(s, 1000, 10.00m); // requirement 10,000; map not read yet
        Step(s, 1100, 11.00m);
        s.FeedMapName("Hunting Ground I");
        Step(s, 1300, 13.00m);
        s.FeedPickupLog(["You have gained mesos (+20)", "Tree Branch (+2) earned (Etc)"]);
        s.FeedPickupLog(["You have gained mesos (+20)", "Tree Branch (+2) earned (Etc)", "You received EXP (+200)"]);
        s.FeedMapName("Hunting Groundl"); // another reading of the same map
        Step(s, 1400, 14.00m);
        s.FeedMapName("Ant Tunnel I");
        Step(s, 1700, 17.00m);

        var byMap = s.Snapshot().ByMap!;
        Assert.Equal(3, byMap.Count);
        var unknown = byMap.Single(m => m.Map == KillTracker.UnknownMap);
        Assert.Equal(100, unknown.Exp);
        var ground = byMap.Single(m => m.Map == "Hunting Ground I");
        Assert.Equal(300, ground.Exp);
        Assert.Equal(TimeSpan.FromSeconds(20), ground.PlayTime);
        Assert.Equal(20, ground.Mesos);
        Assert.Equal(1, ground.Kills);
        Assert.Equal(20, ground.ItemsNpcValue);
        Assert.Equal(50, ground.ItemsFreeMarketValue);
        Assert.Equal(10_000, ground.ExpRequirement);
        Assert.Null(ground.Level);
        var ant = byMap.Single(m => m.Map == "Ant Tunnel I");
        Assert.Equal(300, ant.Exp);
        Assert.Equal(0, ant.Mesos);
        Assert.Null(ant.ItemsFreeMarketValue);
    }

    [Fact]
    public void A_level_up_splits_the_map_by_level_and_counts_the_level()
    {
        var level = new CharacterLevel(new CharacterSettings());
        level.Set(10);
        var s = new TrackerSession(new PriceBook(), time: _time, level: level);
        s.FeedMapName("Hunting Ground I");

        Step(s, 9000, 90.00m); // requirement 10,000
        Step(s, 9900, 99.00m);
        Step(s, 50, 0.25m);    // level-up: 100 to finish the level + 50 into level 11 (requirement 20,000)
        Step(s, 2000, 10.00m);

        Assert.Equal(11, level.Level);
        Assert.Equal(20_000, level.Settings.Requirement);
        Assert.Equal(10_000, level.Settings.PreviousRequirement);
        Assert.False(level.NeedsCheck);

        var snap = s.Snapshot();
        Assert.Equal(11, snap.Level);
        var at10 = snap.ByMap!.Single(m => m.Level == 10);
        var at11 = snap.ByMap!.Single(m => m.Level == 11);
        Assert.Equal(900 + 150, at10.Exp);
        Assert.Equal(10_000, at10.ExpRequirement);
        Assert.Equal(1950, at11.Exp);
        Assert.Equal(20_000, at11.ExpRequirement);
        Assert.Equal(TimeSpan.FromSeconds(10), at11.PlayTime);
    }

    [Fact]
    public void Not_split_by_level_a_map_keeps_one_line_at_its_first_level()
    {
        var level = new CharacterLevel(new CharacterSettings { SplitMapsByLevel = false });
        level.Set(10);
        var s = new TrackerSession(new PriceBook(), time: _time, level: level);
        s.FeedMapName("Hunting Ground I");

        Step(s, 9000, 90.00m); // requirement 10,000
        Step(s, 9900, 99.00m);
        Step(s, 50, 0.25m);    // level-up to 11 (requirement 20,000)
        Step(s, 2000, 10.00m);
        s.FeedMapName("Ant Tunnel I");
        Step(s, 2400, 12.00m);

        Assert.Equal(11, level.Level);
        var byMap = s.Snapshot().ByMap!;
        Assert.Equal(2, byMap.Count);
        var ground = byMap.Single(m => m.Map == "Hunting Ground I");
        Assert.Equal(10, ground.Level);
        Assert.Equal(10_000, ground.ExpRequirement); // of the level it started at
        Assert.Equal(900 + 150 + 1950, ground.Exp);
        var ant = byMap.Single(m => m.Map == "Ant Tunnel I");
        Assert.Equal(11, ant.Level);
        Assert.Equal(400, ant.Exp);
    }

    [Fact]
    public void Potions_used_are_counted_where_they_were_used()
    {
        var prices = new PriceBook();
        prices.Set(new ItemPrice("Red Potion", 25, 50, null, PriceSource.Manual));
        var s = new TrackerSession(prices, time: _time);
        s.FeedMapName("Ant Tunnel I");
        foreach (var c in new[] { 100, 100, 97, 97 }) s.FeedPotionCount("Red Potion", c);
        s.FeedMapName("Hunting Ground I");
        foreach (var c in new[] { 96, 96 }) s.FeedPotionCount("Red Potion", c);

        var byMap = s.Snapshot().ByMap!;
        Assert.Equal(150, byMap.Single(m => m.Map == "Ant Tunnel I").PotionCost);
        Assert.Equal(50, byMap.Single(m => m.Map == "Hunting Ground I").PotionCost);
    }
}

public sealed class SessionFilesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mct-tests", Guid.NewGuid().ToString());
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero));

    private string LogPath => Path.Combine(_dir, "sessions.jsonl");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>A session with two minutes of play on one map.</summary>
    private TrackerSession PlayedSession()
    {
        var level = new CharacterLevel(new CharacterSettings());
        level.Set(20);
        var s = new TrackerSession(new PriceBook(), time: _time, level: level);
        s.FeedMapName("Ant Tunnel I");
        for (var i = 0; i <= 12; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(10));
            s.FeedStatus(1000 + i * 10, 10.00m + i * 0.10m, null, null, null, null);
            s.FeedStatus(1000 + i * 10, 10.00m + i * 0.10m, null, null, null, null);
        }
        return s;
    }

    [Fact]
    public void A_session_line_has_its_maps_and_level_and_reads_back()
    {
        var s = PlayedSession();
        var log = new SessionLog(LogPath);
        log.Append(s.StartedAt, s.Snapshot());

        var json = File.ReadAllText(LogPath);
        Assert.Contains("\"byMap\":[{\"map\":\"Ant Tunnel I\",\"level\":20,", json);
        Assert.DoesNotContain("recovered", json);

        var history = new SessionHistory(LogPath).Read();
        var r = Assert.Single(history.Sessions);
        Assert.Equal(0, history.SkippedLines);
        Assert.Equal(20, r.Level);
        Assert.Equal(120, r.ExpGained);
        var map = Assert.Single(r.ByMap!);
        Assert.Equal("Ant Tunnel I", map.Map);
        Assert.Equal(120, map.ExpGained);
        Assert.Equal(10_000, map.ExpRequirement);
        Assert.False(map.Approximate);
        Assert.False(r.Recovered);
    }

    [Fact]
    public void Short_sessions_are_not_written()
    {
        var s = new TrackerSession(new PriceBook(), time: _time);
        new SessionLog(LogPath).Append(s.StartedAt, s.Snapshot());
        Assert.False(File.Exists(LogPath));
    }

    [Fact]
    public void An_autosaved_session_is_recovered_once_after_a_crash()
    {
        var s = PlayedSession();
        var log = new SessionLog(LogPath);
        log.SaveCurrent(s.StartedAt, s.Snapshot());
        Assert.True(File.Exists(log.CurrentPath));
        Assert.False(File.Exists(LogPath));

        // Next start: the app never got to append it.
        var recovered = new SessionLog(LogPath).RecoverCurrent();
        Assert.NotNull(recovered);
        Assert.False(File.Exists(log.CurrentPath));
        var r = Assert.Single(new SessionHistory(LogPath).Read().Sessions);
        Assert.True(r.Recovered);
        Assert.Equal(120, r.ExpGained);

        Assert.Null(new SessionLog(LogPath).RecoverCurrent()); // nothing left
        Assert.Single(new SessionHistory(LogPath).Read().Sessions);
    }

    [Fact]
    public void A_normal_end_replaces_the_autosave()
    {
        var s = PlayedSession();
        var log = new SessionLog(LogPath);
        log.SaveCurrent(s.StartedAt, s.Snapshot());
        log.Append(s.StartedAt, s.Snapshot());
        Assert.False(File.Exists(log.CurrentPath));
        Assert.Null(log.RecoverCurrent());
        Assert.Single(new SessionHistory(LogPath).Read().Sessions);
    }

    [Fact]
    public void A_broken_autosave_is_dropped()
    {
        var log = new SessionLog(LogPath);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(log.CurrentPath, "{ not json");
        Assert.Null(log.RecoverCurrent());
        Assert.False(File.Exists(log.CurrentPath));
        Assert.False(File.Exists(LogPath));
    }

    [Fact]
    public void A_missing_history_is_empty()
    {
        var result = new SessionHistory(Path.Combine(_dir, "none.jsonl")).Read();
        Assert.Empty(result.Sessions);
        Assert.Equal(0, result.SkippedLines);
    }

    [Fact]
    public void Old_lines_count_as_one_map_and_broken_lines_are_skipped()
    {
        Directory.CreateDirectory(_dir);
        // As written by earlier versions: no byMap, no level.
        const string old = """{"started":"2026-11-30T19:00:00+00:00","ended":"2026-11-30T20:00:00+00:00","playMinutes":55.5,"map":"Hunting Ground II","expGained":12000,"expPerHour":12973,"levelUps":0,"deaths":1,"mesosPickedUp":3000,"mesosNet":null,"profit":3400,"drops":{"Tree Branch":40},"potionsUsed":{},"kills":{"seen":300,"estimatedMissed":4,"expFromKills":12000,"otherExp":0,"byMob":[{"mob":null,"expEach":40,"kills":300,"exp":12000,"probable":false,"estimated":false}],"expAmountsByMap":{"Hunting Ground II":{"40":300}}}}""";
        const string noMap = """{"started":"2026-11-29T19:00:00+00:00","ended":"2026-11-29T19:10:00+00:00","playMinutes":9,"map":null,"expGained":10,"profit":0}""";
        File.WriteAllLines(LogPath, [old, "{\"started\": broken", "", "[]", "{}", noMap]);

        var result = new SessionHistory(LogPath).Read();
        Assert.Equal(3, result.SkippedLines);
        Assert.Equal(2, result.Sessions.Count);
        Assert.Equal(KillTracker.UnknownMap, result.Sessions[0].ByMap!.Single().Map); // oldest first

        var r = result.Sessions[1];
        Assert.Equal(1, r.Deaths);
        Assert.Equal(40, r.Drops!["Tree Branch"]);
        Assert.Equal(40, r.Kills!.ByMob!.Single().ExpEach);
        var map = Assert.Single(r.ByMap!);
        Assert.True(map.Approximate);
        Assert.Equal("Hunting Ground II", map.Map);
        Assert.Null(map.Level);
        Assert.Equal(55.5, map.PlayMinutes);
        Assert.Equal(12000, map.ExpGained);
        Assert.Equal(3000, map.MesosPickedUp);
        Assert.Equal(400, map.ItemsNpcValue);
        Assert.Equal(300, map.Kills);
    }
}
