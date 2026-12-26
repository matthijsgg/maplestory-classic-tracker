using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MapleTracker.Core.Layout;

namespace MapleTracker.App.Overlay;

/// <summary>
/// One item in the Drops grid: its icon (null when not known), how many, whether it counts towards profit, and the
/// lines shown under its name when it is hovered (<see cref="StatsContent.DropDetail"/>).
/// </summary>
internal sealed record DropCell(string Item, long Count, ImageSource? Icon, bool Counted, IReadOnlyList<string> Detail)
{
    /// <summary>The name and the detail lines, for a tooltip.</summary>
    public string Tip => string.Join("\n", [Item, .. Detail]);

    /// <summary>"Snail Shell · 5 picked up · worth 25": one line, for the "+N" cell's list.</summary>
    public string Summary => Detail.Count > 0 ? $"{Item} · {Detail[0]}" : Item;
}

/// <summary>
/// What a hovered cell or row of the overlay's drops shows: an item, the items behind "+N", or the unidentified ones.
/// Set as the element's <see cref="FrameworkElement.Tag"/>, where <see cref="DropHover"/> finds it.
/// </summary>
internal sealed record DropHoverInfo(string Title, IReadOnlyList<string> Lines);

/// <summary>
/// The Drops section as a grid of item icons (docs/MAPLESTORY-IO-PLAN.md, step 9), the most valuable first. A count
/// above 1 shows bottom right ("5x") in small bold outlined text; an item without an icon shows the first letters of
/// its name; a drop that doesn't count towards profit is dimmed.
/// <para>In the overlay (click-through: no scrollbar, no pages) it never grows past 4 × 5 cells: it shrinks its cells
/// from 13 items on and shows "+N" after 20 (<see cref="DropGridLayout.Overlay"/>). In the stats window it shows every
/// item at full size, as many to a row as fit, and the window scrolls.</para>
/// </summary>
internal static class DropGrid
{
    /// <summary>Space between cells, in px.</summary>
    private const double Gap = 2;

    /// <param name="fontSize">The panel's text size; cells grow and shrink with it (the grid fills a panel's width).</param>
    public static FrameworkElement Build(IReadOnlyList<DropCell> cells, bool overlay, double fontSize)
    {
        var scale = fontSize / 12;
        if (overlay)
        {
            var layout = DropGridLayout.Overlay(cells.Count);
            // Each cell gets an equal share of the panel's width; a panel wider than its least width spreads them out.
            var size = Math.Floor(layout.CellSize * scale) - Gap;
            var grid = new UniformGrid { Columns = layout.Columns, Rows = layout.Rows, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 2, 0, 2) };
            foreach (var cell in cells.Take(layout.Shown)) grid.Children.Add(Cell(cell, size));
            if (layout.More > 0) grid.Children.Add(MoreCell(layout.More, size, cells.Skip(layout.Shown).ToList()));
            return grid;
        }
        var full = Math.Round(DropGridLayout.FullCell * scale) - Gap;
        var wrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 2), MinWidth = full * 3 };
        foreach (var cell in cells) wrap.Children.Add(Cell(cell, full));
        return wrap;
    }

    private static FrameworkElement Cell(DropCell cell, double size)
    {
        var inner = new Grid();
        if (cell.Icon is { } icon)
        {
            // Icons are pixel art: drawn 1:1 when they fit, otherwise scaled down evenly.
            var fits = icon.Width <= size - 2 && icon.Height <= size - 2;
            var image = new Image
            {
                Source = icon,
                Stretch = fits ? Stretch.None : Stretch.Uniform,
                MaxWidth = size - 2,
                MaxHeight = size - 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(image, fits ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            inner.Children.Add(image);
        }
        else
        {
            inner.Children.Add(new TextBlock
            {
                Text = Initials(cell.Item),
                FontSize = Math.Max(8, size * 0.36),
                FontWeight = FontWeights.SemiBold,
                Foreground = Palette.TextDim,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        if (cell.Count > 1)
            inner.Children.Add(new OutlinedText(CountText(cell.Count) + "x", Math.Max(8, size * 0.34))
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 1, 0),
            });
        return new Border
        {
            Width = size,
            Height = size,
            Margin = new Thickness(Gap / 2),
            CornerRadius = new CornerRadius(3),
            Background = Palette.PanelLine,
            Opacity = cell.Counted ? 1 : 0.35,
            Child = inner,
            ToolTip = cell.Tip,
            // The overlay is click-through, so it gets no mouse events: DropHover finds the cell under the cursor by this.
            Tag = new DropHoverInfo(cell.Item, cell.Detail),
        };
    }

    private static FrameworkElement MoreCell(int more, double size, IReadOnlyList<DropCell> rest) => new Border
    {
        Width = size,
        Height = size,
        Margin = new Thickness(Gap / 2),
        CornerRadius = new CornerRadius(3),
        Background = Palette.PanelLine,
        ToolTip = string.Join("\n", rest.Select(c => c.Summary)),
        Tag = new DropHoverInfo($"{more} more", rest.Select(c => c.Summary).ToList()),
        Child = new TextBlock
        {
            Text = "+" + more.ToString(CultureInfo.InvariantCulture),
            FontSize = Math.Max(8, size * 0.38),
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.Text,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    /// <summary>The first letters of an item without an icon: "Snail Shell" → "SS", "Leather" → "Le".</summary>
    internal static string Initials(string item)
    {
        var words = item.Split([' ', '-', '\''], StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).ToList();
        if (words.Count >= 2) return string.Concat(char.ToUpperInvariant(words[0][0]), char.ToUpperInvariant(words[1][0]));
        var word = words.FirstOrDefault() ?? item.Trim();
        return word.Length switch { 0 => "?", 1 => word.ToUpperInvariant(), _ => char.ToUpperInvariant(word[0]) + word[1..2] };
    }

    /// <summary>A count small enough for a cell corner: 5, 240, 1.2K, 12K, 1.2M.</summary>
    internal static string CountText(long n) => n switch
    {
        < 1_000 => n.ToString(CultureInfo.InvariantCulture),
        < 10_000 => (n / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K",
        < 1_000_000 => (n / 1_000).ToString(CultureInfo.InvariantCulture) + "K",
        _ => (n / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M",
    };
}

/// <summary>Bold white text with a dark outline, readable over any icon.</summary>
internal sealed class OutlinedText : FrameworkElement
{
    private readonly FormattedText _text;
    private readonly Geometry _geometry;
    private static readonly Pen Outline = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(16, 16, 16)), 2.6) { LineJoin = PenLineJoin.Round });

    public OutlinedText(string text, double size)
    {
        _text = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), size, Brushes.White, 1.0);
        _geometry = _text.BuildGeometry(new Point(1.3, 0));
        IsHitTestVisible = false;
    }

    protected override Size MeasureOverride(Size availableSize) => new(_text.WidthIncludingTrailingWhitespace + 2.6, _text.Height);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawGeometry(null, Outline, _geometry);
        dc.DrawGeometry(Brushes.White, null, _geometry);
    }

    private static Pen Freeze(Pen pen)
    {
        pen.Freeze();
        return pen;
    }
}
