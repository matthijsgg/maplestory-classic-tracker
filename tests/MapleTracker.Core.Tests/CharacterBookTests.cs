using MapleTracker.Core.Characters;
using MapleTracker.Core.Tracking;

namespace MapleTracker.Core.Tests;

/// <summary>The player's own characters (characters.json) and their pictures (docs/tasks/08-character-picture.md).</summary>
public sealed class CharacterBookTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("characters").FullName;
    private static readonly DateTimeOffset Day = new(2026, 12, 27, 20, 0, 0, TimeSpan.Zero);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Fingerprints are the same when they start with the same letter: as unsure as the real one may be.</summary>
    private static bool Same(string a, string b) => a[0] == b[0];

    private CharacterBook New() => new(Same, _folder);

    private void Picture(CharacterBook book, string id)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(book.PicturePath(id))!);
        File.WriteAllBytes(book.PicturePath(id), [1, 2, 3]);
        book.PictureSaved(id, Day);
    }

    [Fact]
    public void A_character_seen_again_is_the_same_one_and_its_name_is_filled_in()
    {
        var book = New();
        var first = book.Seen("a1", null, Day);
        var again = book.Seen("a2", "Readname", Day.AddHours(1)); // a little different, as a reading is
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(("Readname", Day, Day.AddHours(1)), (again.Name, again.FirstSeen, again.LastSeen));
        Assert.Equal("a1", again.Fingerprint); // the first one stays: what is compared doesn't drift
        Assert.Single(book.All);

        var other = book.Seen("b1", "Alt", Day.AddHours(2));
        Assert.NotEqual(first.Id, other.Id);
        Assert.Equal(other.Id, book.Current?.Id);
        Assert.Equal(32, other.Id.Length);
    }

    [Fact]
    public void A_typed_name_wins_until_it_is_emptied()
    {
        var book = New();
        var c = book.Seen("a1", "Misread", Day);
        book.Rename(c.Id, "  Typed ");
        book.Seen("a1", "Misread", Day);
        Assert.Equal(("Typed", true), (book.Get(c.Id)!.Name, book.Get(c.Id)!.NameTyped));

        book.Rename(c.Id, "");
        Assert.Equal((null, false), (book.Get(c.Id)!.Name, book.Get(c.Id)!.NameTyped));
        book.Seen("a1", "Readagain", Day);
        Assert.Equal("Readagain", book.Get(c.Id)!.Name);
    }

    [Fact]
    public void A_picture_is_wanted_until_taken_and_again_when_asked()
    {
        var book = New();
        Assert.False(book.WantsPicture("a1")); // nobody it knows
        var c = book.Seen("a1", null, Day);
        Assert.True(book.WantsPicture("a1"));
        Picture(book, c.Id);
        Assert.False(book.WantsPicture("a1"));
        Assert.Equal(Day, book.Get(c.Id)!.PictureTaken);

        book.TakeAgain(c.Id);
        Assert.True(book.WantsPicture("a1"));
        Assert.NotNull(book.Get(c.Id)!.PictureTaken); // the old one stays until the new one is taken
        book.PictureSaved(c.Id, Day.AddDays(1));
        Assert.False(book.WantsPicture("a1"));
    }

    [Fact]
    public void Forget_deletes_the_picture_and_seen_again_is_somebody_new()
    {
        var book = New();
        var c = book.Seen("a1", "Name", Day);
        Picture(book, c.Id);
        book.Forget(c.Id);
        Assert.Empty(book.All);
        Assert.Null(book.Current);
        Assert.False(File.Exists(book.PicturePath(c.Id)));
        Assert.NotEqual(c.Id, book.Seen("a1", "Name", Day).Id);
    }

    [Fact]
    public void Saved_and_loaded_and_a_picture_deleted_by_hand_is_taken_again()
    {
        var book = New();
        var a = book.Seen("a1", "First", Day);
        var b = book.Seen("b1", null, Day);
        Picture(book, a.Id);
        Picture(book, b.Id);
        var changes = 0;
        book.Changed += () => changes++;
        book.Rename(b.Id, "Typed");
        Assert.Equal(1, changes);
        Assert.True(book.Dirty);
        book.Save();
        Assert.False(book.Dirty);
        File.Delete(book.PicturePath(b.Id));

        var loaded = CharacterBook.Load(_folder, Same);
        Assert.Equal([a.Id, b.Id], loaded.All.Select(c => c.Id));
        Assert.Equal(("First", Day), (loaded.Get(a.Id)!.Name, loaded.Get(a.Id)!.PictureTaken));
        Assert.Equal(("Typed", true, null), (loaded.Get(b.Id)!.Name, loaded.Get(b.Id)!.NameTyped, loaded.Get(b.Id)!.PictureTaken));
        Assert.True(loaded.WantsPicture("b1"));
        Assert.Null(loaded.Current); // not seen yet in this run
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[null, {\"Id\": \"\", \"Fingerprint\": \"a\"}, {\"Id\": \"x\"}]")]
    public void An_unreadable_book_starts_empty(string text)
    {
        File.WriteAllText(Path.Combine(_folder, "characters.json"), text);
        Assert.Empty(CharacterBook.Load(_folder, Same).All);
    }

    [Fact]
    public void Nothing_shows_the_name_in_a_log()
    {
        var c = New().Seen("a1", "Secretname", Day);
        Assert.DoesNotContain("Secretname", c.ToString());
    }

    [Fact]
    public void A_session_keeps_only_the_characters_id()
    {
        var record = SessionRecord.From(Day, new TrackerSession(new Pricing.PriceBook()).Snapshot(), character: "0f3c9a2e");
        Assert.Equal("0f3c9a2e", record.Character);
        Assert.DoesNotContain("Character", System.Text.Json.JsonSerializer.Serialize(SessionRecord.From(Day, new TrackerSession(new Pricing.PriceBook()).Snapshot())));
    }
}
