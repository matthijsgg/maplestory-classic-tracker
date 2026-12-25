using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using MapleTracker.Core.Updates;

namespace MapleTracker.App;

/// <summary>Draws a release's notes (<see cref="ReleaseNotes"/>). Links open in the browser.</summary>
internal static class ReleaseNotesView
{
    private static readonly FontFamily Mono = new("Consolas");

    public static UIElement Build(IReadOnlyList<NoteBlock> blocks, double maxHeight)
    {
        var stack = new StackPanel();
        foreach (var block in blocks) stack.Children.Add(Block(block, first: stack.Children.Count == 0));
        return new Border
        {
            Background = Palette.Input,
            CornerRadius = new CornerRadius(8),
            Child = new ScrollViewer
            {
                Content = stack, MaxHeight = maxHeight, Padding = new Thickness(14, 10, 14, 12),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };
    }

    private static UIElement Block(NoteBlock block, bool first)
    {
        if (block.Kind == NoteBlockKind.Rule) return new Rectangle { Height = 1, Fill = Palette.Line, Margin = new Thickness(0, 8, 0, 8) };

        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 19, Foreground = Palette.TextDim, Margin = new Thickness(0, 2, 0, 6) };
        foreach (var span in block.Spans) text.Inlines.Add(Inline(span));
        switch (block.Kind)
        {
            case NoteBlockKind.Heading:
                text.FontSize = block.Level switch { 1 => 17, 2 => 15, _ => 13.5 };
                text.LineHeight = double.NaN;
                text.FontWeight = FontWeights.SemiBold;
                text.Foreground = Palette.Text;
                text.Margin = new Thickness(0, first ? 0 : 10, 0, 4);
                break;
            case NoteBlockKind.Bullet or NoteBlockKind.Numbered:
                text.Margin = new Thickness(0, 0, 0, 3);
                var marker = new TextBlock
                {
                    Text = block.Kind == NoteBlockKind.Bullet ? "•" : block.Marker, MinWidth = 16, LineHeight = 19,
                    Foreground = Palette.Accent, Margin = new Thickness(0, 0, 4, 0),
                };
                var row = new DockPanel { Margin = new Thickness(4 + 16 * block.Level, 0, 0, 0) };
                DockPanel.SetDock(marker, Dock.Left);
                row.Children.Add(marker);
                row.Children.Add(text);
                return row;
        }
        return text;
    }

    private static Inline Inline(NoteSpan span)
    {
        var run = new Run(span.Text);
        if (span.Bold)
        {
            run.FontWeight = FontWeights.SemiBold;
            run.Foreground = Palette.Text;
        }
        if (span.Italic) run.FontStyle = FontStyles.Italic;
        if (span.Code)
        {
            run.FontFamily = Mono;
            run.Foreground = Palette.Text;
        }
        if (span.Link is not { } link) return run;
        run.ClearValue(TextElement.ForegroundProperty);
        var anchor = new Hyperlink(run) { NavigateUri = link, Foreground = Palette.Accent, ToolTip = link.AbsoluteUri };
        anchor.RequestNavigate += (_, e) =>
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            e.Handled = true;
        };
        return anchor;
    }
}
