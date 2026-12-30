using MapleTracker.Core.Characters;

namespace MapleTracker.Core.Tests;

/// <summary>The character's job: the names the status bar writes (CONTRACT §7), and the job kept per character once read twice.</summary>
public sealed class JobTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("jobs").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_table_has_the_contracts_jobs()
    {
        Assert.Equal(30, JobNames.All.Count);
        Assert.Equal(JobNames.All.Count, JobNames.All.Select(j => j.Key).Distinct().Count());
        Assert.All(JobNames.All, j => Assert.Same(j, JobNames.Match(j.Name)));
        Assert.All(JobNames.All.Where(j => j.Group is not null), j => Assert.Contains(JobNames.Groups, g => g.Key == j.Group));
        Assert.Equal(("Fighter", "warriors", 2), (JobNames.NameOf("fighter"), JobNames.Get("fighter")!.Group, JobNames.Get("fighter")!.Tier));
        Assert.Null(JobNames.Get("knight"));
        Assert.Null(JobNames.Get(null));
    }

    [Theory]
    [InlineData("Fighter", "fighter")]
    [InlineData("FIGHTER", "fighter")]
    [InlineData("Fightor", "fighter")] // one letter wrong in a long name
    [InlineData("Swordsman", "swordsman")]
    [InlineData("Swords man", "swordsman")]
    [InlineData("Swordsrnan", "swordsman")] // "rn" for "m"
    [InlineData("Swordman", "swordsman")]
    [InlineData("Warrior", "swordsman")]
    [InlineData("Bowman", "archer")]
    [InlineData("Thief", "rogue")]
    [InlineData("White Knight", "white-knight")]
    [InlineData("WhiteKnight", "white-knight")]
    [InlineData("VVhite Knight", "white-knight")] // "vv" for "w"
    [InlineData("Wizard (Fire,Poison)", "fp-wizard")]
    [InlineData("Wizard (Fire, Poison)", "fp-wizard")]
    [InlineData("Wizard (F/P)", "fp-wizard")]
    [InlineData("Wizard (I/L)", "il-wizard")]
    [InlineData("Mage (Ice,Lightning)", "il-mage")]
    [InlineData("Mage (Ice,Iightning)", "il-mage")] // l read as I
    [InlineData("Page", "page")]
    [InlineData("Cleric", "cleric")]
    public void Reads_a_job_name(string text, string key) => Assert.Equal(key, JobNames.Match(text)?.Key);

    [Theory]
    [InlineData("Pagc")] // short names: no letter may be wrong
    [InlineData("Rogu")]
    [InlineData("Gardener")]
    [InlineData("Fighterman")]
    [InlineData("Fiqhtcr")] // two wrong
    [InlineData("Wizard")] // which one?
    [InlineData("Mage")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("LV. 39")]
    public void Text_that_is_no_job_name_is_no_job(string? text) => Assert.Null(JobNames.Match(text));

    private static bool Same(string a, string b) => a[0] == b[0];

    [Fact]
    public void A_job_is_taken_once_read_twice_in_a_row()
    {
        var book = new CharacterBook(Same, _folder);
        var c = book.Seen("a1", null, DateTimeOffset.Now);
        Assert.Null(book.CurrentJob);

        Assert.False(book.JobRead("a1", "fighter"));
        Assert.Null(book.Get(c.Id)!.Job);
        Assert.False(book.JobRead("a2", null)); // nothing read: changes nothing, and doesn't count
        Assert.True(book.JobRead("a2", "fighter"));
        Assert.Equal("fighter", book.CurrentJob);
        Assert.False(book.JobRead("a1", "fighter"));

        // A misreading once doesn't change it; another job read twice does (a job advancement).
        Assert.False(book.JobRead("a1", "page"));
        Assert.False(book.JobRead("a1", "fighter"));
        Assert.False(book.JobRead("a1", "crusader"));
        Assert.False(book.JobRead("a1", "page"));
        Assert.Equal("fighter", book.CurrentJob);
        Assert.False(book.JobRead("a1", "crusader"));
        Assert.True(book.JobRead("a1", "crusader"));
        Assert.Equal("crusader", book.CurrentJob);

        // Keys not in the table, and characters not in the book, change nothing.
        Assert.False(book.JobRead("a1", "knight"));
        Assert.False(book.JobRead("a1", "knight"));
        Assert.False(book.JobRead("b1", "page"));
        Assert.False(book.JobRead("b1", "page"));
        Assert.Equal("crusader", book.CurrentJob);
    }

    [Fact]
    public void Each_character_has_its_own_job()
    {
        var book = new CharacterBook(Same, _folder);
        var a = book.Seen("a1", null, DateTimeOffset.Now);
        var b = book.Seen("b1", null, DateTimeOffset.Now);
        book.JobRead("a1", "fighter");
        book.JobRead("b1", "magician"); // one read each: neither is taken
        book.JobRead("a1", "fighter");
        Assert.Equal(("fighter", null), (book.Get(a.Id)!.Job, book.Get(b.Id)!.Job));
        Assert.Null(book.CurrentJob); // b is playing
    }

    [Fact]
    public void The_job_is_saved_and_an_old_book_has_none()
    {
        var book = new CharacterBook(Same, _folder);
        var c = book.Seen("a1", "Somebody", DateTimeOffset.Now);
        book.JobRead("a1", "swordsman");
        book.JobRead("a1", "swordsman");
        book.Save();
        Assert.Contains("\"job\": \"swordsman\"", File.ReadAllText(book.FilePath));
        Assert.Equal("swordsman", CharacterBook.Load(_folder, Same).Get(c.Id)!.Job);

        // Written before jobs were read: loads, without one. A key this version doesn't know is dropped.
        File.WriteAllText(book.FilePath, """
            [ { "id": "0123456789abcdef0123456789abcdef", "name": "Old", "fingerprint": "o1", "firstSeen": "2026-12-01T20:00:00+00:00", "lastSeen": "2026-12-02T20:00:00+00:00" },
              { "id": "fedcba9876543210fedcba9876543210", "fingerprint": "n1", "job": "time-traveller", "firstSeen": "2026-12-01T20:00:00+00:00", "lastSeen": "2026-12-02T20:00:00+00:00" } ]
            """);
        var old = CharacterBook.Load(_folder, Same);
        Assert.Equal(2, old.All.Count);
        Assert.All(old.All, c => Assert.Null(c.Job));
        Assert.Equal("Old", old.Get("0123456789abcdef0123456789abcdef")!.Name);
    }
}
