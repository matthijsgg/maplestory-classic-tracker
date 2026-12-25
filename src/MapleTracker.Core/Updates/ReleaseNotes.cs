using System.Text;
using System.Text.RegularExpressions;

namespace MapleTracker.Core.Updates;

public enum NoteBlockKind { Paragraph, Heading, Bullet, Numbered, Code, Rule }

/// <summary>A stretch of text in one style. <see cref="Link"/>: opened in the browser when clicked (https only).</summary>
public sealed record NoteSpan(string Text, bool Bold = false, bool Italic = false, bool Code = false, Uri? Link = null);

/// <param name="Level">A heading's level (1–6), or how deep a list item is nested (0 at the top).</param>
/// <param name="Marker">A numbered item's number ("2.").</param>
public sealed record NoteBlock(NoteBlockKind Kind, IReadOnlyList<NoteSpan> Spans, int Level = 0, string Marker = "");

/// <summary>
/// A release's notes, from the markdown GitHub gives, as blocks the update window can draw: headings, lists,
/// paragraphs, code, bold, italic and links. Only what release notes use; anything else stays as plain text. Links to
/// this project's pull requests and comparisons are shortened as on GitHub ("#37", "v1.2.0...v1.3.0").
/// </summary>
public static partial class ReleaseNotes
{
    /// <summary>
    /// The notes for someone who has MapleTracker already: without the "New here?" paragraph the release workflow puts
    /// first, which says how to install it.
    /// </summary>
    public static IReadOnlyList<NoteBlock> ForUpdate(string markdown)
    {
        var blocks = Parse(markdown);
        return blocks is [{ Kind: NoteBlockKind.Paragraph, Spans: [var first, ..] }, ..] &&
               first.Text.StartsWith("New here?", StringComparison.Ordinal) ? blocks.Skip(1).ToList() : blocks;
    }

    public static IReadOnlyList<NoteBlock> Parse(string markdown)
    {
        var blocks = new List<NoteBlock>();
        var paragraph = new List<string>();
        List<string>? code = null;

        void EndParagraph()
        {
            // As on GitHub's release pages, a single line break is kept.
            if (paragraph.Count > 0) blocks.Add(new(NoteBlockKind.Paragraph, Inline(string.Join("\n", paragraph))));
            paragraph.Clear();
        }
        void EndCode()
        {
            if (code is { Count: > 0 }) blocks.Add(new(NoteBlockKind.Code, [new NoteSpan(string.Join("\n", code), Code: true)]));
            code = null;
        }

        foreach (var raw in Comment().Replace(markdown.Replace("\r\n", "\n"), "").Split('\n'))
        {
            var line = raw.TrimEnd();
            var text = line.TrimStart();
            if (text.StartsWith("```", StringComparison.Ordinal))
            {
                if (code is null)
                {
                    EndParagraph();
                    code = [];
                }
                else
                {
                    EndCode();
                }
            }
            else if (code is not null)
            {
                code.Add(line);
            }
            else if (text.Length == 0)
            {
                EndParagraph();
            }
            else if (HeadingLine().Match(text) is { Success: true } h)
            {
                EndParagraph();
                blocks.Add(new(NoteBlockKind.Heading, Inline(h.Groups[2].Value), h.Groups[1].Length));
            }
            else if (RuleLine().IsMatch(text))
            {
                EndParagraph();
                blocks.Add(new(NoteBlockKind.Rule, []));
            }
            else if (ItemLine().Match(line) is { Success: true } item)
            {
                EndParagraph();
                var marker = item.Groups[2].Value;
                var numbered = char.IsAsciiDigit(marker[0]);
                blocks.Add(new(numbered ? NoteBlockKind.Numbered : NoteBlockKind.Bullet, Inline(item.Groups[3].Value),
                    Math.Min(item.Groups[1].Value.Replace("\t", "  ").Length / 2, 3), numbered ? marker : ""));
            }
            else
            {
                paragraph.Add(text);
            }
        }
        EndParagraph();
        EndCode();
        return blocks;
    }

    private static List<NoteSpan> Inline(string text, bool bold = false, bool italic = false)
    {
        var spans = new List<NoteSpan>();
        var at = 0;
        foreach (Match m in Styled().Matches(text))
        {
            Plain(text[at..m.Index]);
            at = m.Index + m.Length;
            if (m.Groups["code"] is { Success: true } code) spans.Add(new(code.Value, bold, italic, Code: true));
            else if (m.Groups["both"] is { Success: true } both) spans.AddRange(Inline(both.Value, true, true));
            else if (m.Groups["bold"] is { Success: true } b) spans.AddRange(Inline(b.Value, true, italic));
            else if (m.Groups["italic"] is { Success: true } i) spans.AddRange(Inline(i.Value, bold, true));
            else if (m.Groups["label"] is { Success: true } label) spans.Add(new(label.Value, bold, italic, Link: Https(m.Groups["target"].Value)));
            else
            {
                // A full stop or bracket after a bare link belongs to the sentence.
                var url = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')');
                spans.Add(new(ShortLink(url), bold, italic, Link: Https(url)));
                Plain(m.Value[url.Length..]);
            }
        }
        Plain(text[at..]);
        return spans;

        void Plain(string s)
        {
            if (s.Length > 0) spans.Add(new(Escaped().Replace(s, "$1"), bold, italic));
        }
    }

    private static Uri? Https(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;

    private static string ShortLink(string url)
    {
        var project = AppInfo.ProjectUrl.TrimEnd('/');
        if (!url.StartsWith(project + "/", StringComparison.OrdinalIgnoreCase)) return url;
        var path = url[(project.Length + 1)..];
        if (PullOrIssue().Match(path) is { Success: true } pr) return "#" + pr.Groups[1].Value;
        return path.StartsWith("compare/", StringComparison.Ordinal) ? path["compare/".Length..] : url;
    }

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"^(#{1,6})\s+(.+?)\s*#*$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^(-{3,}|\*{3,}|_{3,})$")]
    private static partial Regex RuleLine();

    [GeneratedRegex(@"^(\s*)([-*+]|\d{1,3}[.)])\s+(.+)$")]
    private static partial Regex ItemLine();

    // Code first: nothing inside it is styled. Underscores only around whole words, so snake_case stays as it is.
    [GeneratedRegex(@"`(?<code>[^`\n]+)`" +
                    @"|(?<!\\)\*\*\*(?<both>\S(?:.*?\S)?)\*\*\*" +
                    @"|(?<!\\)\*\*(?<bold>\S(?:.*?\S)?)\*\*|(?<![\\\w])__(?<bold>\S(?:.*?\S)?)__(?!\w)" +
                    @"|(?<![\\*])\*(?<italic>[^\s*](?:[^*\n]*[^\s*])?)\*(?!\*)|(?<![\\\w])_(?<italic>[^\s_](?:[^\n]*?\S)?)_(?!\w)" +
                    @"|(?<![\\!])\[(?<label>[^\]\n]+)\]\((?<target>[^)\s]+)\)" +
                    @"|(?<![\w/])https://[^\s<>*]+")]
    private static partial Regex Styled();

    [GeneratedRegex(@"\\([\\`*_{}\[\]()#+\-.!>])")]
    private static partial Regex Escaped();

    [GeneratedRegex(@"^(?:pull|issues)/(\d+)$")]
    private static partial Regex PullOrIssue();
}
