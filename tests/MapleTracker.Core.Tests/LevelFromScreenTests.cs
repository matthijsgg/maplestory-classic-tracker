using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>The level read from the status bar's level boxes (<see cref="CharacterLevel.Read"/>).</summary>
public class LevelFromScreenTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero));
    private readonly CharacterSettings _settings = new();
    private readonly CharacterLevel _level;
    private int _changes;

    public LevelFromScreenTests()
    {
        _level = new CharacterLevel(_settings, _time);
        _level.Changed += () => _changes++;
    }

    [Fact]
    public void Sets_the_level_without_typing_it()
    {
        _level.Read(22);
        Assert.Equal(22, _level.Level);
        Assert.True(_level.FromScreen);
        Assert.Equal(1, _changes);
        _level.Read(22);
        Assert.Equal(1, _changes); // nothing new, nothing saved
    }

    [Fact]
    public void The_screen_wins_over_a_typed_or_counted_level()
    {
        _level.Set(30);
        Assert.False(_level.FromScreen);
        _level.Read(25);
        Assert.Equal(25, _level.Level);
        Assert.True(_level.FromScreen);

        _settings.NeedsCheck = true;
        _level.Read(25); // the same level, now confirmed by the screen
        Assert.False(_level.NeedsCheck);
    }

    [Fact]
    public void A_level_up_is_counted_once_whichever_is_seen_first()
    {
        _level.Read(22);
        _level.Learned(10_000);

        // The boxes show the new level first, then the status bar's EXP shows the level-up.
        _level.Read(23);
        _level.LevelUp();
        Assert.Equal(23, _level.Level);
        Assert.Equal(10_000, _settings.PreviousRequirement);

        // The other way round.
        _level.LevelUp();
        Assert.Equal(23, _level.Level);
        _level.Read(24);
        Assert.Equal(24, _level.Level);
    }

    [Fact]
    public void Counts_level_ups_again_when_the_boxes_are_no_longer_read()
    {
        _level.Read(22);
        _time.Advance(CharacterLevel.ReadRecently + TimeSpan.FromSeconds(1));
        _level.LevelUp();
        Assert.Equal(23, _level.Level);
    }

    [Fact]
    public void A_new_requirement_at_a_level_read_from_the_screen_is_not_a_missed_level_up()
    {
        _level.Read(22);
        _level.Learned(10_000);
        _level.Learned(14_000); // the old level's requirement was kept: replaced, not flagged
        Assert.False(_level.NeedsCheck);
        Assert.Equal(14_000, _settings.Requirement);

        _time.Advance(CharacterLevel.ReadRecently + TimeSpan.FromSeconds(1));
        _level.Learned(20_000); // counted, not read: the check applies again
        Assert.True(_level.NeedsCheck);
    }

    [Fact]
    public void The_session_needs_the_same_reading_twice()
    {
        var session = new TrackerSession(new PriceBook(), time: _time, level: _level);
        session.FeedLevel(22);
        Assert.Null(_level.Level);
        session.FeedLevel(28); // a box caught half redrawn
        Assert.Null(_level.Level);
        session.FeedLevel(22);
        Assert.Null(_level.Level);
        session.FeedLevel(22);
        Assert.Equal(22, _level.Level);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(251)]
    public void Impossible_levels_are_ignored(int level)
    {
        _level.Read(level);
        Assert.Null(_level.Level);
    }
}
