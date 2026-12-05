using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using MapleTracker.App.Overlay;
using MapleTracker.Core;
using MapleTracker.Core.CozyMarkets;

namespace MapleTracker.App;

/// <summary>
/// The FM prices tab: Free Market prices from Cozy Markets. Which server (world) they come from, the player's API
/// key, and the prices themselves. Everything here applies at once, like the Game data tab.
/// </summary>
internal sealed partial class SettingsWindow
{
    private readonly TextBlock _fmStatus = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly CheckBox _fmOn = new() { Content = "Use Cozy Markets prices (applies at once)", Margin = new Thickness(0, 0, 0, 10) };
    private readonly ComboBox _fmWorld = new() { Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _fmCheck = new() { Content = "Check now", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) };
    private readonly PasswordBox _fmKey = new();
    private readonly TextBlock _fmKeyNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly Button _fmSaveKey = new() { Content = "Save key", Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _fmRemoveKey = new() { Content = "Remove key" };
    private readonly TextBox _fmFilter = new();
    private readonly TextBlock _fmCount = new() { Foreground = Palette.TextDim, Margin = new Thickness(0, 0, 0, 8) };
    private readonly DataGrid _fmGrid = new() { Height = 360 };
    private CozyPriceFile? _fmShown;

    /// <summary>A line of the price list.</summary>
    public sealed record FmRow(string Item, long Price, string BasedOn, int Sales, int Listings, string? Url);

    private UIElement FreeMarketPage()
    {
        foreach (var (id, name) in CozyWorlds.All)
            _fmWorld.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        _fmWorld.SelectionChanged += (_, _) =>
        {
            if (_syncing || _fmWorld.SelectedItem is not ComboBoxItem { Tag: string id }) return;
            _host.CozyMarkets.SetWorld(id);
            _host.RefreshFreeMarket(false); // downloads only when there's no recent copy of that world's prices
        };
        _fmOn.Checked += (_, _) => SetFreeMarketOn(true);
        _fmOn.Unchecked += (_, _) => SetFreeMarketOn(false);
        _fmCheck.Click += (_, _) => _host.RefreshFreeMarket(true);

        _fmSaveKey.Click += (_, _) => SaveCozyKey();
        _fmKey.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            SaveCozyKey();
            e.Handled = true; // not the window's Save button
        };
        _fmKey.PasswordChanged += (_, _) => UpdateFreeMarketControls();
        _fmRemoveKey.Click += (_, _) =>
        {
            _host.SetCozyKey(null);
            UpdateFreeMarketControls();
        };

        _fmGrid.AutoGenerateColumns = false;
        _fmGrid.IsReadOnly = true;
        _fmGrid.CanUserAddRows = false;
        _fmGrid.HeadersVisibility = DataGridHeadersVisibility.Column;
        _fmGrid.Columns.Add(new DataGridTextColumn { Header = "Item", Binding = new Binding(nameof(FmRow.Item)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _fmGrid.Columns.Add(new DataGridTextColumn { Header = "Usual price", Binding = new Binding(nameof(FmRow.Price)) { StringFormat = "N0" }, Width = 110 });
        _fmGrid.Columns.Add(new DataGridTextColumn { Header = "Based on", Binding = new Binding(nameof(FmRow.BasedOn)), Width = 130 });
        _fmGrid.Columns.Add(new DataGridTextColumn { Header = "Sales", Binding = new Binding(nameof(FmRow.Sales)) { StringFormat = "N0" }, Width = 70 });
        _fmGrid.Columns.Add(new DataGridTextColumn { Header = "Listings", Binding = new Binding(nameof(FmRow.Listings)) { StringFormat = "N0" }, Width = 80 });
        _fmGrid.MouseDoubleClick += (_, _) =>
        {
            if (_fmGrid.SelectedItem is FmRow { Url: { } url }) OpenCozyLink(url);
        };
        _fmFilter.TextChanged += (_, _) => ShowFreeMarketPrices(force: true);

        var check = new StackPanel { Orientation = Orientation.Horizontal };
        check.Children.Add(_fmCheck);
        var source = Card(null, null, _fmStatus, _fmOn,
            Field("Server: each world has its own Free Market (applies at once)", _fmWorld),
            check,
            Hint("Prices are checked every few minutes but only downloaded when Cozy Markets has made new ones: every 6 hours " +
                 "(00:00, 06:00, 12:00 and 18:00 UTC). \"Check now\" asks right away."));

        var keyButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        keyButtons.Children.Add(_fmSaveKey);
        keyButtons.Children.Add(_fmRemoveKey);
        var key = Card("Your API key",
            "Your own key from cozy.markets/developers (it starts with cozy_). It's saved on this PC only, encrypted for your " +
            "Windows account, and sent only to cozy.markets. Making a new key there turns the old one off: paste the new one here.",
            _fmKeyNote, _fmKey, keyButtons);

        var prices = Card("Prices", "Double-click an item to open it on cozy.markets.",
            Field("Find an item", _fmFilter), _fmCount, _fmGrid);

        var use = Card("How they're used", null, Hint(
            "Drops are valued at these prices wherever the Prices tab's \"How items are valued\" says FM or Best (equipment " +
            "and scrolls by default), in profit, the map list and goals. A Free Market price you type on the Prices tab wins " +
            "over these. Hover a drop to see where its price came from. Prices older than 14 days aren't used."));

        var network = Card("What is sent", null, Bullets(
            "only GET requests to https://cozy.markets/trade-api/dev/v1/usual-prices, with your key, one at a time",
            $"a User-Agent naming this program and its project page ({AppInfo.ProjectUrl}); nothing about you",
            "about four requests a day: a world's prices are kept on this PC and asked for again only when new ones are due, " +
            "with a tag that lets cozy.markets answer \"unchanged\" without sending them again",
            "if cozy.markets refuses the key (401 or 403), nothing more is sent until you enter another key"));

        var credit = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };
        var link = new Hyperlink(new Run(CozyMarketsClient.Attribution)) { NavigateUri = CozyMarketsClient.AttributionUrl, Foreground = Palette.Accent };
        link.RequestNavigate += (_, e) => OpenCozyLink(e.Uri.AbsoluteUri);
        credit.Inlines.Add(link);

        UpdateFreeMarketControls();
        ShowFreeMarketPrices(force: true);
        return Page("FM prices",
            "Free Market prices from Cozy Markets: what items usually sell for, worked out from real player shops.",
            source, key, prices, use, network, credit);
    }

    /// <summary>The prices, world or status changed (from <see cref="TrackerApp"/>).</summary>
    public void FreeMarketChanged()
    {
        UpdateFreeMarketControls();
        ShowFreeMarketPrices(force: false);
    }

    private void SetFreeMarketOn(bool on)
    {
        if (_syncing) return;
        _host.CozyMarkets.SetEnabled(on);
        if (on) _host.RefreshFreeMarket(false);
        UpdateFreeMarketControls();
    }

    private void SaveCozyKey()
    {
        var key = _fmKey.Password.Trim();
        if (!CozyMarketsClient.LooksLikeKey(key))
        {
            _fmKeyNote.Text = key.Length == 0 ? "Paste your key first." : "That doesn't look like a Cozy Markets key: they start with cozy_.";
            _fmKeyNote.Foreground = Palette.Bad;
            return;
        }
        _host.SetCozyKey(key);
        _fmKey.Clear();
        UpdateFreeMarketControls();
    }

    private void UpdateFreeMarketControls()
    {
        var c = _host.CozyMarkets;
        var file = c.Prices;
        var world = CozyWorlds.NameOf(c.World);
        var have = file is null
            ? $"No {world} prices on this PC yet."
            : $"{Format.Number(file.Items.Count)} {world} prices, made {When(file.UpdatedAt)}" +
              (c.CheckedAt is { } at ? $", checked {When(at)}." : ".");
        (_fmStatus.Text, _fmStatus.Foreground) = c.Status switch
        {
            CozyMarketsStatus.Off => ("Off: Cozy Markets prices aren't used and nothing is sent.", Palette.TextDim),
            CozyMarketsStatus.NoKey => ("Enter your API key below to download prices. " + (file is null ? "" : have), Palette.Warn),
            CozyMarketsStatus.KeyRefused => ("cozy.markets didn't accept the key (401). Check it, or paste your newest key: " +
                                             "making a new key turns the old one off. " + (file is null ? "" : have), Palette.Bad),
            CozyMarketsStatus.NotApproved => ("cozy.markets says this app isn't approved any more (403): see your keys on " +
                                              "cozy.markets/developers. " + (file is null ? "" : have), Palette.Bad),
            _ when c.Problem is { } problem => ($"{have} {problem}", Palette.Warn),
            _ => (file is null ? "Downloading…" : $"{have} Next check {When(c.NextCheckAt)}.", Palette.Text),
        };
        _fmCheck.IsEnabled = c.Status == CozyMarketsStatus.On;
        _fmRemoveKey.IsEnabled = c.HasKey;
        _fmSaveKey.IsEnabled = _fmKey.Password.Length > 0;
        _fmKeyNote.Text = c.HasKey ? "A key is saved. Paste another here to replace it." : "No key saved yet.";
        _fmKeyNote.Foreground = c.HasKey ? Palette.Good : Palette.TextDim;

        var was = _syncing;
        _syncing = true;
        _fmOn.IsChecked = _settings.CozyMarkets.Enabled;
        _fmWorld.SelectedItem = _fmWorld.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == c.World);
        _syncing = was;
    }

    private void ShowFreeMarketPrices(bool force)
    {
        var file = _host.CozyMarkets.Prices;
        if (!force && ReferenceEquals(file, _fmShown)) return;
        _fmShown = file;
        if (file is null)
        {
            _fmGrid.ItemsSource = null;
            _fmCount.Text = "No prices yet.";
            return;
        }
        var find = _fmFilter.Text.Trim();
        var rows = file.Items
            .Select(i => new FmRow(i.Gender is { } g ? $"{i.Name} ({g})" : i.Name, i.Usual, BasedOn(i), i.Sales, i.Listings, i.Url))
            .Where(r => find.Length == 0 || r.Item.Contains(find, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _fmGrid.ItemsSource = rows;
        _fmCount.Text = find.Length == 0
            ? $"{Format.Number(file.Items.Count)} items in {file.WorldName}"
            : $"{Format.Number(rows.Count)} of {Format.Number(file.Items.Count)} items in {file.WorldName}";
    }

    /// <summary>"Sold, last day": what the usual price is the middle of, and over how long.</summary>
    private static string BasedOn(CozyItem i)
    {
        var what = i.Basis switch { "sold" => "Sold", "listed" => "Listed", _ => i.Basis };
        var over = i.Window switch { "day" => "day", "3d" => "3 days", "week" => "week", _ => i.Window };
        return over.Length == 0 ? what : $"{what}, last {over}";
    }

    /// <summary>"today 21:05", "yesterday 18:05", "tomorrow 01:10", or a date: in local time.</summary>
    private static string When(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        var days = (local.Date - DateTime.Now.Date).Days;
        var day = days switch { 0 => "today", -1 => "yesterday", 1 => "tomorrow", _ => local.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture) };
        return $"{day} {local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>Opens a cozy.markets page in the player's own browser. Only cozy.markets addresses.</summary>
    private static void OpenCozyLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, CozyMarketsClient.AttributionUrl.Host, StringComparison.OrdinalIgnoreCase))
            return;
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}
