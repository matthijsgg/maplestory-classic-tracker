using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using MapleTracker.App.Overlay;

namespace MapleTracker.App;

/// <summary>
/// The colours of every MapleTracker window, in one place. Theme.xaml uses them through x:Static, so the XAML
/// control styles and the code-built panels always agree.
/// </summary>
public static class Palette
{
    public static readonly SolidColorBrush Window = Make(0x11, 0x13, 0x18);
    public static readonly SolidColorBrush Sidebar = Make(0x15, 0x18, 0x1F);
    public static readonly SolidColorBrush Surface = Make(0x1B, 0x1E, 0x27);
    public static readonly SolidColorBrush Input = Make(0x23, 0x27, 0x33);
    public static readonly SolidColorBrush NavHover = Make(0x1E, 0x22, 0x2C);
    public static readonly SolidColorBrush NavSelected = Make(0x26, 0x2A, 0x36);
    public static readonly SolidColorBrush Line = Make(0x2C, 0x31, 0x3F);
    public static readonly SolidColorBrush LineStrong = Make(0x3F, 0x46, 0x58);

    public static readonly SolidColorBrush Text = Make(0xEE, 0xF1, 0xF6);
    public static readonly SolidColorBrush TextDim = Make(0xA3, 0xAB, 0xBD);
    public static readonly SolidColorBrush TextMuted = Make(0x70, 0x78, 0x8B);

    /// <summary>The orange of the "M" logo.</summary>
    public static readonly SolidColorBrush Accent = Make(0xF5, 0x8A, 0x1F);
    public static readonly SolidColorBrush OnAccent = Make(0x1C, 0x10, 0x04);
    public static readonly SolidColorBrush AccentSoft = Make(0x3B, 0x2A, 0x17);

    public static readonly SolidColorBrush Good = Make(0x5F, 0xD0, 0x8A);
    public static readonly SolidColorBrush Warn = Make(0xF5, 0xB9, 0x42);
    public static readonly SolidColorBrush Bad = Make(0xF0, 0x6A, 0x6A);

    /// <summary>Overlay panels: a little darker than the windows, so they sit quietly over the game.</summary>
    public static readonly SolidColorBrush PanelBack = Make(0x13, 0x15, 0x1C);
    public static readonly SolidColorBrush PanelLine = Make(0x2A, 0x2E, 0x3B);

    private static readonly Dictionary<string, SolidColorBrush> SectionAccents = new()
    {
        ["exp"] = Make(0x7B, 0xD8, 0x8F),
        ["mesos"] = Make(0xF5, 0xC5, 0x42),
        ["drops"] = Make(0x6C, 0xB6, 0xFF),
        ["profit"] = Make(0x4F, 0xD1, 0xC5),
        ["timers"] = Make(0xC7, 0x92, 0xEA),
        ["kills"] = Make(0xFF, 0x8A, 0x7A),
        ["map"] = Make(0x9A, 0xA5, 0xBE),
    };

    /// <summary>Each stats section has its own colour, the same in the panels and the stats window.</summary>
    public static SolidColorBrush SectionAccent(string id) => SectionAccents.GetValueOrDefault(id, Accent);

    private static SolidColorBrush Make(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Loading the control styles, and small pieces several windows share.</summary>
internal static class Theme
{
    public static void Install(Application app) =>
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/MapleTracker;component/Theme.xaml", UriKind.Relative),
        });

    public static Style Style(string key) => (Style)Application.Current.FindResource(key);

    /// <summary>A dark title bar to match the window (Windows 10 2004 and later; ignored elsewhere).</summary>
    public static void UseDarkTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var on = 1;
        _ = Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
    }

    /// <summary>
    /// Every digit the same width (OpenType "tnum"), inherited by all text in <paramref name="element"/>, so live
    /// numbers don't shift sideways each time they change.
    /// </summary>
    public static void UseTabularNumbers(FrameworkElement element) =>
        Typography.SetNumeralAlignment(element, FontNumeralAlignment.Tabular);

    /// <summary>The orange "M" disc of the tray icon, for title bars, the taskbar and headers.</summary>
    public static ImageSource AppIcon { get; } = MakeIcon();

    public static FrameworkElement Logo(double size) => new Border
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = Palette.Accent,
        Child = new TextBlock
        {
            Text = "M",
            FontSize = size * 0.55,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    /// <summary>A section title as in the panels: a coloured dot and the name in capitals.</summary>
    public static FrameworkElement SectionHeader(string title, Brush accent, double fontSize)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = fontSize * 0.5,
            Height = fontSize * 0.5,
            Fill = accent,
            Margin = new Thickness(0, 0, fontSize * 0.55, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            Foreground = accent,
            FontWeight = FontWeights.Bold,
            FontSize = fontSize * 0.78,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return row;
    }

    private static ImageSource MakeIcon()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawEllipse(Palette.Accent, null, new Point(16, 16), 15, 15);
            var text = new FormattedText("M", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 17,
                Brushes.White, 1.0);
            dc.DrawText(text, new Point(16 - text.Width / 2, 16 - text.Height / 2));
        }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}

internal enum RowKind
{
    /// <summary>Label left, value right.</summary>
    Stat,

    /// <summary>The section's main number, large, with a short caption after it.</summary>
    Hero,

    /// <summary>A smaller, indented stat (e.g. under a timer).</summary>
    Sub,

    /// <summary>A list entry: "5×  name  detail" (drops, kills).</summary>
    Item,

    /// <summary>A bold line with a value on the right that starts a group (a timer).</summary>
    Heading,

    /// <summary>A quiet hint or status line.</summary>
    Note,

    /// <summary>A trend line (sparkline) of the last hour, the full width of the section.</summary>
    Trend,

    /// <summary>The Drops grid of item icons (<see cref="Overlay.DropGrid"/>), the full width of the section.</summary>
    DropGrid,

    /// <summary>A thin progress bar (how far into the level) with a short text after it.</summary>
    Bar,
}

/// <summary>One line of a stats section. Shown the same way in the panels and the stats window.</summary>
/// <param name="Cells">The drops of a <see cref="RowKind.DropGrid"/> row; <paramref name="Window"/>: drawn for a window, not the overlay.</param>
/// <param name="Arrow">A <see cref="RowKind.Hero"/> number's trend arrow; <paramref name="Fraction"/>: a <see cref="RowKind.Bar"/>'s fill.</param>
internal sealed record StatRow(RowKind Kind, string Label, string Value, string? Detail = null,
    IReadOnlyList<Core.Tracking.TrendPoint>? Trend = null,
    IReadOnlyList<Overlay.DropCell>? Cells = null, bool Window = false,
    Core.Tracking.RateTrend Arrow = Core.Tracking.RateTrend.Unknown, double Fraction = 0)
{
    public static StatRow Hero(string value, string caption, Core.Tracking.RateTrend arrow) => new(RowKind.Hero, caption, value, Arrow: arrow);
    public static StatRow ProgressBar(double fraction, string text) => new(RowKind.Bar, "", text, Fraction: fraction);
    public static StatRow Grid(IReadOnlyList<Overlay.DropCell> cells, bool window) => new(RowKind.DropGrid, "", "", Cells: cells, Window: window);
    public static StatRow TrendLine(IReadOnlyList<Core.Tracking.TrendPoint> points) => new(RowKind.Trend, "", "", Trend: points);
    public static StatRow Stat(string label, string value) => new(RowKind.Stat, label, value);
    public static StatRow Hero(string value, string caption) => new(RowKind.Hero, caption, value);
    public static StatRow Sub(string label, string value) => new(RowKind.Sub, label, value);
    public static StatRow Item(string count, string name, string? detail = null) => new(RowKind.Item, count, name, detail);
    public static StatRow Heading(string label, string value) => new(RowKind.Heading, label, value);
    public static StatRow Note(string text) => new(RowKind.Note, "", text);
}

/// <summary>Draws <see cref="StatRow"/>s into a two-column grid (labels, values).</summary>
internal static class StatRowsView
{
    public static void Fill(Grid grid, IReadOnlyList<StatRow> rows, double fontSize, Brush accent)
    {
        if (grid.ColumnDefinitions.Count == 0)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        for (var i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            foreach (var element in Render(rows[i], i, fontSize, accent))
            {
                Grid.SetRow(element, i);
                grid.Children.Add(element);
            }
        }
    }

    private static IEnumerable<FrameworkElement> Render(StatRow row, int index, double size, Brush accent)
    {
        switch (row.Kind)
        {
            case RowKind.Hero:
            {
                var text = new TextBlock { Margin = new Thickness(0, 0, 0, size * 0.3), TextWrapping = TextWrapping.Wrap };
                text.Inlines.Add(new Run(row.Value) { FontSize = size * 1.7, FontWeight = FontWeights.SemiBold, Foreground = Palette.Text });
                if (Arrow(row.Arrow) is { } arrow)
                    text.Inlines.Add(new Run(" " + arrow.Glyph) { FontSize = size * 1.05, Foreground = arrow.Brush, BaselineAlignment = BaselineAlignment.Center });
                text.Inlines.Add(new Run("  " + row.Label) { FontSize = size * 0.88, Foreground = Palette.TextDim });
                yield return Span(text);
                break;
            }
            case RowKind.Item:
            {
                var line = new DockPanel { Margin = new Thickness(0, 1, 0, 1), LastChildFill = true };
                var count = new TextBlock
                {
                    Text = row.Label,
                    FontSize = size,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accent,
                    MinWidth = size * 2.6,
                    TextAlignment = TextAlignment.Right,
                    Margin = new Thickness(0, 0, size * 0.6, 0),
                };
                DockPanel.SetDock(count, Dock.Left);
                line.Children.Add(count);
                if (row.Detail is { Length: > 0 } detail)
                {
                    var d = new TextBlock { Text = detail, FontSize = size * 0.92, Foreground = Palette.TextMuted, Margin = new Thickness(size * 0.8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(d, Dock.Right);
                    line.Children.Add(d);
                }
                line.Children.Add(new TextBlock { Text = row.Value, FontSize = size, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis });
                yield return Span(line);
                break;
            }
            case RowKind.Heading:
            {
                var line = new DockPanel { Margin = new Thickness(0, index > 0 ? size * 0.7 : 0, 0, 2) };
                var value = new TextBlock { Text = row.Value, FontSize = size * 1.08, FontWeight = FontWeights.SemiBold, Foreground = Palette.Text, Margin = new Thickness(size, 0, 0, 0) };
                DockPanel.SetDock(value, Dock.Right);
                line.Children.Add(value);
                line.Children.Add(new TextBlock { Text = row.Label, FontSize = size * 1.08, FontWeight = FontWeights.SemiBold, Foreground = accent, TextTrimming = TextTrimming.CharacterEllipsis });
                yield return Span(line);
                break;
            }
            case RowKind.Trend:
            {
                // Centred between the big number above (whose line box ends below its baseline) and the next row
                // (whose text starts below the top of its line box): more room above than below.
                var trend = new TrendView { Height = Math.Round(size * 1.25), Margin = new Thickness(0, size * 0.25, 0, size * 0.15) };
                trend.Show(row.Trend ?? [], accent);
                yield return Span(trend);
                break;
            }
            case RowKind.DropGrid:
                yield return Span(Overlay.DropGrid.Build(row.Cells ?? [], overlay: !row.Window, size));
                break;
            case RowKind.Bar:
            {
                var line = new DockPanel { Margin = new Thickness(0, size * 0.15, 0, size * 0.25) };
                var text = new TextBlock
                {
                    Text = row.Value,
                    FontSize = size,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Palette.Text,
                    Margin = new Thickness(size * 0.7, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DockPanel.SetDock(text, Dock.Right);
                line.Children.Add(text);
                line.Children.Add(new ProgressLine(accent, Math.Max(4, Math.Round(size * 0.42)))
                {
                    Fraction = row.Fraction,
                    MinWidth = size * 7,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                yield return Span(line);
                break;
            }
            case RowKind.Note:
                yield return Span(new TextBlock
                {
                    Text = row.Value,
                    FontSize = size * 0.88,
                    Foreground = Palette.TextMuted,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, size * 0.3, 0, 0),
                });
                break;
            default:
            {
                var sub = row.Kind == RowKind.Sub;
                var s = sub ? size * 0.92 : size;
                yield return new TextBlock
                {
                    Text = row.Label,
                    FontSize = s,
                    Foreground = sub ? Palette.TextMuted : Palette.TextDim,
                    Margin = new Thickness(sub ? size * 0.9 : 0, 1, size * 1.2, 1),
                };
                var value = new TextBlock
                {
                    Text = row.Value,
                    FontSize = s,
                    FontWeight = sub ? FontWeights.Normal : FontWeights.SemiBold,
                    Foreground = Palette.Text,
                    TextAlignment = TextAlignment.Right,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 1, 0, 1),
                };
                Grid.SetColumn(value, 1);
                yield return value;
                break;
            }
        }
    }

    /// <summary>The trend arrow's glyph and colour; null for no arrow.</summary>
    public static (string Glyph, Brush Brush)? Arrow(Core.Tracking.RateTrend trend) => trend switch
    {
        Core.Tracking.RateTrend.Up => ("▲", Palette.Good),
        Core.Tracking.RateTrend.Down => ("▼", Palette.Bad),
        Core.Tracking.RateTrend.Steady => ("▶", Palette.TextMuted),
        _ => null,
    };

    private static FrameworkElement Span(FrameworkElement e)
    {
        Grid.SetColumnSpan(e, 2);
        return e;
    }
}
