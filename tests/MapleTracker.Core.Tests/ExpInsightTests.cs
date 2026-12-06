using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Tests;

public class ExpInsightTests
{
    private static ExpStats Exp(double recent, double session, long? cur = null, long? toGo = null, long lost = 0) =>
        new(cur, null, toGo, 0, lost, recent, session, null, 0, 0);

    [Theory]
    [InlineData(1_200_000, 1_000_000, RateTrend.Up)]
    [InlineData(1_050_000, 1_000_000, RateTrend.Steady)]
    [InlineData(950_000, 1_000_000, RateTrend.Steady)]
    [InlineData(850_000, 1_000_000, RateTrend.Down)]
    [InlineData(0, 1_000_000, RateTrend.Down)]
    public void Trend_compares_the_last_5_minutes_with_the_session(double recent, double session, RateTrend expected) =>
        Assert.Equal(expected, ExpInsight.Trend(Exp(recent, session), TimeSpan.FromMinutes(30), idle: false));

    [Fact]
    public void No_arrow_early_in_a_session_while_idle_or_without_a_rate()
    {
        Assert.Equal(RateTrend.Unknown, ExpInsight.Trend(Exp(2_000_000, 1_000_000), TimeSpan.FromMinutes(9), idle: false));
        Assert.Equal(RateTrend.Unknown, ExpInsight.Trend(Exp(2_000_000, 1_000_000), TimeSpan.FromMinutes(30), idle: true));
        Assert.Equal(RateTrend.Unknown, ExpInsight.Trend(Exp(0, 0), TimeSpan.FromMinutes(30), idle: false));
    }

    [Fact]
    public void Level_percent_per_hour_from_the_status_bar_requirement()
    {
        var exp = Exp(0, 0, cur: 2_000_000, toGo: 4_200_000);
        Assert.Equal(6_200_000, ExpInsight.Requirement(exp));
        Assert.Equal(20, ExpInsight.LevelPercentPerHour(1_240_000, ExpInsight.Requirement(exp))!.Value, 6);
        Assert.Null(ExpInsight.Requirement(Exp(0, 0)));
        Assert.Null(ExpInsight.LevelPercentPerHour(1_240_000, null));
        Assert.Null(ExpInsight.LevelPercentPerHour(0, 6_200_000));
    }

    [Fact]
    public void Cost_per_exp_point_is_never_positive()
    {
        Assert.Equal(-0.12, ExpInsight.CostPerExp(12_000, 100_000)!.Value, 6);
        Assert.Equal(0, ExpInsight.CostPerExp(0, 100_000)!.Value);
        Assert.Null(ExpInsight.CostPerExp(12_000, 0));
    }

    [Fact]
    public void Active_share_needs_auto_pause_for_the_whole_session()
    {
        var idle = new IdleState(false, null, TimeSpan.FromMinutes(15), AutoPauseOn: true);
        Assert.Equal(0.75, ExpInsight.ActiveShare(TimeSpan.FromMinutes(45), idle)!.Value, 6);
        Assert.Null(ExpInsight.ActiveShare(TimeSpan.FromMinutes(45), idle with { AutoPauseOn = false }));
        Assert.Null(ExpInsight.ActiveShare(TimeSpan.FromMinutes(45), null));
    }

    [Fact]
    public void Death_cost_in_play_time()
    {
        Assert.Equal(TimeSpan.FromMinutes(9), ExpInsight.DeathCost(150_000, 1_000_000));
        Assert.Null(ExpInsight.DeathCost(0, 1_000_000));
        Assert.Null(ExpInsight.DeathCost(150_000, 0));
    }
}
