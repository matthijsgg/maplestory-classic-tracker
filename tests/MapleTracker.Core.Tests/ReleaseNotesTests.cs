using MapleTracker.Core.Updates;
using Xunit;

namespace MapleTracker.Core.Tests;

public class ReleaseNotesTests
{
    private static string Text(NoteBlock b) => string.Concat(b.Spans.Select(s => s.Text));

    /// <summary>What the release workflow and GitHub write: the v1.3.0 notes, shortened.</summary>
    [Fact]
    public void A_releases_notes_become_blocks_without_markdown_marks()
    {
        var blocks = ReleaseNotes.Parse(
            "**New here?** Download **Setup.exe** below.\r\nThe `.nupkg` files are for the updater.\r\n\r\n\r\n" +
            "## What's Changed\r\n* Accuracy and hud by @matthijsgg in https://github.com/matthijsgg/maplestory-classic-tracker/pull/37\r\n\r\n\r\n" +
            "**Full Changelog**: https://github.com/matthijsgg/maplestory-classic-tracker/compare/v1.2.0...v1.3.0");

        Assert.Equal([NoteBlockKind.Paragraph, NoteBlockKind.Heading, NoteBlockKind.Bullet, NoteBlockKind.Paragraph], blocks.Select(b => b.Kind));
        Assert.Equal("New here? Download Setup.exe below.\nThe .nupkg files are for the updater.", Text(blocks[0]));
        Assert.Equal(["New here?", "Setup.exe"], blocks[0].Spans.Where(s => s.Bold).Select(s => s.Text));
        Assert.Equal(".nupkg", blocks[0].Spans.Single(s => s.Code).Text);
        Assert.Equal(("What's Changed", 2), (Text(blocks[1]), blocks[1].Level));
        Assert.Equal("Accuracy and hud by @matthijsgg in #37", Text(blocks[2]));
        Assert.EndsWith("/pull/37", blocks[2].Spans[^1].Link!.AbsoluteUri);
        Assert.Equal("Full Changelog: v1.2.0...v1.3.0", Text(blocks[3]));
    }

    [Fact]
    public void An_update_leaves_out_how_to_install_but_nothing_else()
    {
        Assert.Equal(["What's Changed"], ReleaseNotes.ForUpdate("**New here?** Download it.\nRather not?\n\n## What's Changed").Select(Text));
        Assert.Equal(["Fixes.", "New"], ReleaseNotes.ForUpdate("Fixes.\n\n## New").Select(Text));
        Assert.Empty(ReleaseNotes.ForUpdate(""));
    }

    [Fact]
    public void Lists_nest_and_keep_their_numbers()
    {
        var blocks = ReleaseNotes.Parse("- one\n  - two\n1. first\n2. second");

        Assert.Equal([0, 1, 0, 0], blocks.Select(b => b.Level));
        Assert.Equal(["", "", "1.", "2."], blocks.Select(b => b.Marker));
    }

    [Theory]
    [InlineData("snake_case_name and 2 * 3 * 4", "snake_case_name and 2 * 3 * 4")]
    [InlineData("a *b* and _c_", "a b and c")]
    [InlineData("***both***", "both")]
    [InlineData(@"\*not italic\*", "*not italic*")]
    [InlineData("an unclosed **bold", "an unclosed **bold")]
    [InlineData("`**code**`", "**code**")]
    public void Inline_marks_go_and_other_characters_stay(string markdown, string text) =>
        Assert.Equal(text, Text(ReleaseNotes.Parse(markdown).Single()));

    [Fact]
    public void Only_https_links_can_be_opened()
    {
        var spans = ReleaseNotes.Parse("[site](https://example.com/a) [file](file:///c:/x.exe) (see https://example.com/b).").Single().Spans;

        Assert.Equal(["https://example.com/a", "https://example.com/b"], spans.Where(s => s.Link is not null).Select(s => s.Link!.AbsoluteUri));
        Assert.Equal("site file (see https://example.com/b).", string.Concat(spans.Select(s => s.Text)));
    }

    [Fact]
    public void Code_blocks_keep_their_lines()
    {
        var block = ReleaseNotes.Parse("```\n# not a heading\n  * indented\n```").Single();

        Assert.Equal(NoteBlockKind.Code, block.Kind);
        Assert.Equal("# not a heading\n  * indented", Text(block));
    }
}
