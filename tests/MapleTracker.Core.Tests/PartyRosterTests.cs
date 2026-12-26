using MapleTracker.Core.Party;
using MapleTracker.Core.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace MapleTracker.Core.Tests;

/// <summary>Who is in the party, and their levels (docs/PARTY-STATS-PLAN.md, P2).</summary>
public sealed class PartyRosterTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("roster").FullName;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 26, 13, 0, 0, TimeSpan.Zero));
    private string File1 => Path.Combine(_folder, "party-members.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Same text: same. "x?" is unsure against everything that starts with x.</summary>
    private static FingerprintMatch Compare(string a, string b) =>
        a == b ? FingerprintMatch.Same
        : a.TrimEnd('?') != a && b.StartsWith(a.TrimEnd('?')) || b.TrimEnd('?') != b && a.StartsWith(b.TrimEnd('?')) ? FingerprintMatch.Unsure
        : FingerprintMatch.Different;

    private PartyRoster New() => new(Compare, _time);

    /// <summary>Readings 5 seconds apart.</summary>
    private PartyPresence Read(PartyRoster r, int times, params PartyRow[] rows) =>
        Enumerable.Range(0, times).Select(_ =>
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            return r.Resolve(rows);
        }).ToList()[^1];

    private static PartyRow Lit(string? print, string? name = null) => new(print, true, name);

    private static PartyRow Grey(string? print) => new(print, false);

    private static string Id(PartyRoster r, string print) => r.Members.Single(m => m.Fingerprints.Contains(print)).Id;

    private PartyRoster WithBo(int? level = 33)
    {
        var r = New();
        Read(r, 3, Lit("me"), Lit("bo", "Bo"));
        r.SetYou(Id(r, "me"), true);
        r.SetLevel(Id(r, "bo"), level);
        return r;
    }

    [Fact]
    public void New_people_are_added_after_three_readings_and_known_ones_found_at_once()
    {
        var r = New();
        Assert.All(Read(r, 2, Lit("me"), Lit("bo")).Others, m => Assert.Null(m.Id));
        Assert.Empty(r.Members);
        Read(r, 1, Lit("me"), Lit("bo", "Bo"));
        Assert.Equal(2, r.Members.Count);
        r.SetYou(Id(r, "me"), true);
        r.SetLevel(Id(r, "bo"), 33);

        var p = Read(r, 1, Grey("bo"), Lit("me")); // another order, and away
        Assert.Equal((2, 1), (p.Members, p.Lit));
        Assert.Equal(new PartyMemberState(Id(r, "bo"), false, 33), Assert.Single(p.Others));
        Assert.Equal("Bo", r.Members.Single(m => m.Fingerprints.Contains("bo")).Name);
    }

    [Fact]
    public void Someone_new_is_only_added_after_ten_seconds_and_unread_looks_in_between_do_not_start_it_again()
    {
        var r = New();
        for (var i = 0; i < 9; i++)
        {
            r.Resolve([Lit("bo")]);
            _time.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Empty(r.Members); // nine readings, but something may lie over the name
        r.Resolve([Lit(null)]);
        _time.Advance(TimeSpan.FromSeconds(1));
        r.Resolve([Lit("bo")]);
        Assert.Single(r.Members);
    }

    [Fact]
    public void A_glimpse_is_nobody()
    {
        var r = New();
        for (var i = 0; i < 10; i++) Read(r, 1, Lit("me"), Lit(i % 2 == 0 ? "half" : "bo"));
        Assert.Equal(["me"], r.Members.SelectMany(m => m.Fingerprints));
    }

    [Fact]
    public void An_unsure_row_is_nobody_never_the_nearest_and_never_added()
    {
        var r = WithBo();
        foreach (var row in new[] { Lit("b?"), Lit(null) })
        {
            var p = Read(r, 5, Lit("me"), row);
            Assert.Equal(new PartyMemberState(null, true, null), Assert.Single(p.Others));
        }
        Assert.Equal(2, r.Members.Count);
        // Two rows can't be one person.
        Assert.All(Read(r, 1, Lit("me"), Lit("bo"), Lit("bo")).Others, m => Assert.Null(m.Id));
    }

    [Fact]
    public void Two_members_that_both_match_are_nobody()
    {
        var prints = new Dictionary<(string, string), FingerprintMatch>();
        var r = new PartyRoster((a, b) => prints.GetValueOrDefault((a, b), a == b ? FingerprintMatch.Same : FingerprintMatch.Different), _time);
        Read(r, 3, Lit("one"), Lit("two"));
        prints[("one", "x")] = prints[("two", "x")] = FingerprintMatch.Same;
        Assert.All(Read(r, 5, Lit("x")).Others, m => Assert.Null(m.Id));
        Assert.Equal(2, r.Members.Count);
    }

    [Fact]
    public void Without_your_own_row_nobody_counts()
    {
        var r = WithBo();
        Assert.All(Read(r, 1, Lit("m?"), Lit("bo")).Others, m => Assert.Null(m.Id));
    }

    [Fact]
    public void The_one_who_is_lit_alone_is_you()
    {
        var r = New();
        Read(r, 3, Lit("me"), Lit("bo"));
        Read(r, 9, Lit("me"), Grey("bo"));
        Assert.DoesNotContain(r.Members, m => m.You);
        Read(r, 1, Lit("me"), Grey("bo"));
        Assert.Equal(Id(r, "me"), Assert.Single(r.Members, m => m.You).Id);
        // Dead for a while: your bar is grey, Bo's isn't.
        Read(r, 20, Grey("me"), Lit("bo"));
        Assert.Equal(Id(r, "me"), Assert.Single(r.Members, m => m.You).Id);
        // What the player says isn't overruled.
        r.SetYou(Id(r, "bo"), true);
        r.SetYou(Id(r, "me"), false);
        Read(r, 500, Lit("me"), Grey("bo"));
        Assert.Equal(Id(r, "bo"), Assert.Single(r.Members, m => m.You).Id);
    }

    [Fact]
    public void A_typed_name_and_level_stay()
    {
        var r = WithBo();
        var bo = Id(r, "bo");
        var typedOn = _time.GetUtcNow();
        r.Rename(bo, "Bo the Brave");
        Read(r, 1, Lit("me"), Lit("bo", "B0"));
        var m = r.Members.Single(x => x.Id == bo);
        Assert.Equal(("Bo the Brave", 33, false, typedOn), (m.Name!, m.Level!.Value, m.LevelInferred, m.LevelOn!.Value));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.SetLevel(bo, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.SetLevel(bo, 251));
    }

    private PartyLevelCheck Misfit(PartyRoster r, params int[] higher)
    {
        var bo = Id(r, "bo");
        return new PartyLevelCheck(_time.GetUtcNow().AddMinutes(1), [new PartyMemberState(bo, true, r.Members.Single(m => m.Id == bo).Level)], false,
            higher.Select(l => new LevelCandidate(bo, l)).ToList());
    }

    [Fact]
    public void One_higher_level_that_fits_is_used_as_inferred_and_the_typed_one_kept()
    {
        var r = WithBo();
        Assert.True(r.Apply(Misfit(r, 35)));
        var m = r.Members.Single(x => x.Id == Id(r, "bo"));
        Assert.Equal((35, true, 33, false), (m.Level!.Value, m.LevelInferred, m.TypedLevel!.Value, m.NeedsCheck));
        r.SetLevel(m.Id, 36);
        m = r.Members.Single(x => x.Id == m.Id);
        Assert.Equal((36, false), (m.Level!.Value, m.LevelInferred));
    }

    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { 34, 35 })]
    public void None_or_several_that_fit_ask_the_player_and_use_nothing(int[] higher)
    {
        var r = WithBo();
        var check = Misfit(r, higher);
        Assert.True(r.Apply(check));
        var m = r.Members.Single(x => x.Id == Id(r, "bo"));
        Assert.Equal((null, true, 33), (m.Level, m.NeedsCheck, m.TypedLevel!.Value));
        Assert.Equal(higher, m.Candidates);

        r.SetLevel(m.Id, 33); // confirmed: kills from before say nothing any more
        _time.Advance(TimeSpan.FromMinutes(5));
        r.SetLevel(m.Id, 33);
        Assert.False(r.Apply(check));
        Assert.Equal(33, r.Members.Single(x => x.Id == m.Id).Level);
    }

    [Fact]
    public void Levels_that_fit_and_checks_of_another_level_change_nothing()
    {
        var r = WithBo();
        Assert.False(r.Apply(Misfit(r, 35) with { Fits = true }));
        var old = Misfit(r, 35);
        r.SetLevel(Id(r, "bo"), 34);
        Assert.False(r.Apply(old));
        Assert.Equal(34, r.Members.Single(x => x.Id == Id(r, "bo")).Level);
    }

    [Fact]
    public void Only_those_it_can_be_are_asked_about()
    {
        var r = WithBo();
        Read(r, 3, Lit("me"), Lit("bo"), Lit("aria"));
        r.SetLevel(Id(r, "aria"), 40);
        var (bo, aria) = (Id(r, "bo"), Id(r, "aria"));
        r.Apply(new PartyLevelCheck(_time.GetUtcNow(), [new(bo, true, 33), new(aria, true, 40)], false, [new(bo, 34), new(bo, 35)]));
        Assert.True(r.Members.Single(m => m.Id == bo).NeedsCheck);
        Assert.Equal(40, r.Members.Single(m => m.Id == aria).Level);
    }

    [Fact]
    public void Merged_members_are_recognised_by_both_fingerprints()
    {
        var r = WithBo();
        Read(r, 3, Lit("me"), Lit("bo-other-size"));
        r.Merge(Id(r, "bo"), Id(r, "bo-other-size"));
        Assert.Equal(2, r.Members.Count);
        Assert.Equal(33, Assert.Single(Read(r, 1, Lit("me"), Lit("bo-other-size")).Others).Level);
    }

    [Fact]
    public void The_roster_is_saved_and_forgotten()
    {
        var r = WithBo();
        r.Apply(Misfit(r, 35));
        var bo = Id(r, "bo");
        r.Save(File1);
        Assert.False(r.Dirty);

        var back = PartyRoster.Load(File1, Compare, _time);
        var m = back.Members.Single(x => x.Id == bo);
        Assert.Equal(("Bo", 35, 33, _time.GetUtcNow()), (m.Name!, m.InferredLevel!.Value, m.TypedLevel!.Value, m.TypedOn!.Value));
        Assert.Equal(35, Assert.Single(Read(back, 1, Lit("me"), Lit("bo")).Others).Level);

        File.WriteAllText(File1 + ".tmp", "left over");
        back.ForgetAll(File1);
        Assert.Empty(back.Members);
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.False(back.Dirty);
        Assert.Empty(PartyRoster.Load(File1, Compare).Members);

        File.WriteAllText(File1, "not json");
        Assert.Empty(PartyRoster.Load(File1, Compare).Members);
    }

    [Fact]
    public void Members_never_show_a_name_as_text()
    {
        var r = WithBo();
        Assert.DoesNotContain(r.Members, m => m.ToString().Contains("Bo"));
        Assert.DoesNotContain("Bo", Lit("bo", "Bo").ToString());
    }
}
