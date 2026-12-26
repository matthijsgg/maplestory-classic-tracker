using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App.Overlay;

/// <summary>Sizes the HUD's XAML is laid out in, at <see cref="BaseFontSize"/> (scaled as a whole for other text sizes).</summary>
public static class HudLayout
{
    public const double BaseFontSize = 12;

    /// <summary>The unfolded card's width: about 15% of a 1920-wide game at the default text size.</summary>
    public const double Width = 250;

    public static readonly GridLength IconColumn = new(26);

    /// <summary>Icons to a row in the drops grid.</summary>
    public const int GridColumns = 6;

    /// <summary>Up to three first letters, for an item without an icon: Horny Mushroom Cap → HMC, Firewood → Fir.</summary>
    public static string Initials(string name)
    {
        var words = name.Split(' ', System.StringSplitOptions.RemoveEmptyEntries)
            .Where(w => char.IsLetterOrDigit(w[0])).ToList();
        if (words.Count == 0) return "?";
        if (words.Count == 1) return words[0].Length <= 3 ? words[0] : words[0][..3];
        return string.Concat(words.Take(3).Select(w => char.ToUpperInvariant(w[0])));
    }

    /// <summary>Text under the drop names, lined up with them.</summary>
    public static readonly Thickness TextIndent = new(26, 1, 0, 0);
}

/// <summary>Which parts of the HUD are shown: the same choice as the sections of the stats window.</summary>
/// <param name="DropIcons">Drops as a grid of icons; otherwise as a list with names.</param>
internal sealed record HudParts(bool Exp, bool Profit, bool Mesos, bool Drops, bool DropIcons = true)
{
    public static readonly HudParts All = new(true, true, true, true);
}

/// <summary>What the HUD shows, as text (built by <see cref="StatsContent.Hud"/>).</summary>
/// <param name="Party">The party line; null without a party, or when it is switched off.</param>
/// <param name="Reading">The game is being read now (green dot); otherwise <paramref name="Status"/> says why not.</param>
internal sealed record HudModel(
    string ExpLabel,
    string ExpRate,
    RateTrend Arrow,
    string ExpSub,
    string ProfitRate,
    string ProfitSoFar,
    string Mesos,
    string MesoRate,
    string Clock,
    bool Reading,
    bool Idle,
    string? Status,
    string? Party,
    HudDrops Drops,
    IReadOnlyList<HudItem> Items,
    DropHoverInfo HiddenHover,
    DropHoverInfo UnidentifiedHover);

/// <summary>A drop row with its icon, and the lines shown under its name on hover (<see cref="StatsContent.DropDetail"/>).</summary>
internal sealed record HudItem(string Name, long Count, long Added, ImageSource? Icon, IReadOnlyList<string> Detail);

/// <summary>The HUD card's content. Hosted by a <see cref="PanelWindow"/>, which draws the card and moves it.</summary>
internal sealed partial class HudView : UserControl
{
    private bool _folded;

    public HudView()
    {
        InitializeComponent();
        Theme.UseTabularNumbers(this);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display); // crisper small text over the game
        SetFolded(false);
    }

    /// <summary>The unfolded width in device-independent pixels, at the current text size.</summary>
    public double FullWidth => HudLayout.Width * Scale.ScaleX;

    public bool Folded => _folded;

    /// <summary>Overlay text size: the whole card scales with it.</summary>
    public void SetFontSize(double size) => Scale.ScaleX = Scale.ScaleY = size / HudLayout.BaseFontSize;

    /// <summary>One line (EXP/h, profit/h, drops) instead of the card; sized to its text.</summary>
    public void SetFolded(bool folded)
    {
        _folded = folded;
        Full.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        FoldedLine.Visibility = folded ? Visibility.Visible : Visibility.Collapsed;
        Root.Width = folded ? double.NaN : HudLayout.Width;
    }

    public void Show(HudModel m, HudParts parts)
    {
        ExpPart.Visibility = Shown(parts.Exp);
        ProfitPart.Visibility = Shown(parts.Profit);
        ProfitPart.Margin = new Thickness(0, parts.Exp ? 8 : 0, 0, 0);
        MesosPart.Visibility = Shown(parts.Mesos);
        MesosPart.Margin = new Thickness(0, parts.Exp || parts.Profit ? 3 : 0, 0, 0);
        DropsPart.Visibility = Shown(parts.Drops);
        PartyPart.Visibility = Shown(m.Party is not null);
        PartyPart.Margin = new Thickness(0, parts.Exp || parts.Profit || parts.Mesos ? 5 : 0, 0, 0);
        Party.Text = m.Party ?? "";
        DropsRule.Visibility = Shown(parts.Drops && (parts.Exp || parts.Profit || parts.Mesos || m.Party is not null));

        ExpLabel.Text = m.ExpLabel;
        StateDot.Fill = m.Reading ? Palette.Good : m.Idle ? Palette.TextMuted : Palette.Warn;
        Clock.Text = m.Clock;
        ExpRate.Text = m.ExpRate;
        ExpUnit.Text = m.ExpRate == "–" ? "" : "/h";
        if (StatRowsView.Arrow(m.Arrow) is { } arrow)
        {
            ExpArrow.Text = " " + arrow.Glyph;
            ExpArrow.Foreground = arrow.Brush;
        }
        else
        {
            ExpArrow.Text = "";
        }
        ExpSub.Text = m.ExpSub;
        ExpSub.Visibility = Shown(m.ExpSub.Length > 0);
        ProfitRate.Text = m.ProfitRate;
        ProfitUnit.Text = m.ProfitRate == "–" ? "" : "/h";
        ProfitSoFar.Text = m.ProfitSoFar;
        Mesos.Text = m.Mesos;
        MesoRate.Text = m.MesoRate;

        var d = m.Drops;
        var icons = parts.DropIcons;
        var hasDrops = m.Items.Count > 0 || d.Unidentified > 0;
        DropsTotal.Text = d.Total > 0 ? $"{Format.Number(d.Total)} picked up" : "";
        DropsNone.Visibility = Shown(!hasDrops);

        DropGrid.Visibility = DropsNote.Visibility = Shown(icons && hasDrops);
        DropList.Visibility = Shown(!icons);
        DropsMore.Visibility = Shown(!icons && d.MoreItems > 0);
        Unidentified.Visibility = Shown(!icons && d.Unidentified > 0);
        var more = d.MoreItems > 0 ? $"+ {d.MoreItems} more item{(d.MoreItems == 1 ? "" : "s")}" : "";
        if (icons)
        {
            var cells = m.Items.Select(i => new Row(i)).ToList();
            if (d.Unidentified > 0) cells.Add(Row.Unknown(d.Unidentified, m.UnidentifiedHover));
            DropGrid.ItemsSource = cells;
            // The grid has no names: say which items were just picked up, else which one was last.
            var lit = m.Items.Where(i => i.Added > 0).Select(i => $"+{Format.Number(i.Added)} {i.Name}").ToList();
            DropsNews.Text = lit.Count > 0 ? string.Join("  ·  ", lit) : d.Last is { } last ? "Last: " + last : "";
            DropsNews.Foreground = lit.Count > 0 ? Palette.Good : Palette.TextMuted;
            DropsNoteMore.Text = d.MoreItems > 0 ? $"+{d.MoreItems} more" : "";
            DropList.ItemsSource = null;
        }
        else
        {
            DropList.ItemsSource = m.Items.Select(i => new Row(i)).ToList();
            DropsMore.Text = more;
            UnidentifiedCount.Text = Format.Number(d.Unidentified);
            DropGrid.ItemsSource = null;
        }
        // Found by DropHover, like the Tag in the item templates. (Hidden while there is nothing behind them.)
        DropsNoteMore.Tag = DropsMore.Tag = m.HiddenHover;
        Unidentified.Tag = m.UnidentifiedHover;
        Status.Text = m.Status ?? "";
        Status.Visibility = Shown(m.Status is not null);

        // Folded: only the shown parts, with a dot between them.
        FoldedExpLabel.Text = parts.Exp ? "EXP " : "";
        FoldedExp.Text = parts.Exp ? m.ExpRate + (m.ExpRate == "–" ? "" : "/h") : "";
        FoldedProfitSep.Text = parts.Exp && parts.Profit ? "  ·  " : "";
        FoldedProfitLabel.Text = parts.Profit ? "PROFIT " : "";
        FoldedProfit.Text = parts.Profit ? m.ProfitRate + (m.ProfitRate == "–" ? "" : "/h") : "";
        FoldedDropsSep.Text = parts.Drops && (parts.Exp || parts.Profit) ? "  ·  " : "";
        FoldedDropsLabel.Text = parts.Drops ? "DROPS " : "";
        FoldedDrops.Text = parts.Drops ? Format.Number(d.Total) + (d.Unidentified > 0 ? $" +{Format.Number(d.Unidentified)}?" : "") : "";
    }

    private static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>What a drop row or grid cell binds to.</summary>
    private sealed class Row(HudItem item, bool unknown = false)
    {
        /// <summary>The grid's cell for drops whose name wasn't read for certain.</summary>
        public static Row Unknown(long count, DropHoverInfo hover) => new(new HudItem(hover.Title, count, 0, null, hover.Lines), unknown: true);

        /// <summary>What <see cref="DropHover"/> shows for it.</summary>
        public DropHoverInfo Hover => new(item.Name, item.Detail);

        public string Name => item.Name;
        public string Count => Format.Number(item.Count);

        /// <summary>Fits the corner of a grid cell: 9,999 then 12K.</summary>
        public string ShortCount => item.Count < 10_000 ? Format.Number(item.Count) : Format.Compact(item.Count);

        public string Delta => item.Added > 0 ? $"+{Format.Number(item.Added)}" : "";
        public ImageSource? Icon => item.Icon;
        public Brush Back => item.Added > 0 ? Palette.HudHighlight : Brushes.Transparent;
        public Brush CountBrush => unknown ? Palette.Warn : item.Added > 0 ? Palette.Good : Palette.Text;
        public Visibility IconShown => Shown(!unknown && item.Icon is not null);
        public Visibility InitialsShown => Shown(!unknown && item.Icon is null);
        public Visibility UnknownShown => Shown(unknown);

        /// <summary>Up to three first letters, for an item without an icon: Horny Mushroom Cap → HMC.</summary>
        public string Initials => HudLayout.Initials(item.Name);
    }
}
