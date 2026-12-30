using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App;

/// <summary>
/// The drop rates on the Maps tab: what each monster you killed dropped, and how often, from the saved sessions and the
/// running one (<see cref="DropRates"/>).
/// </summary>
internal sealed partial class SettingsWindow
{
    private TimeSpan _dropRatesEvery = TimeSpan.FromSeconds(30);

    private readonly ComboBox _dropMonster = new() { Width = 280, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _fullLoot = new()
    {
        Content = "I'm picking up everything", Margin = new Thickness(0, 0, 0, 10),
        ToolTip = "Tick it while you loot every drop, and untick it when you stop. Off again in a new session. Also in the tray menu.",
    };
    private readonly Segmented<bool> _dropFullLootOnly = new((false, "All play"), (true, "Only while picking up everything"));
    private readonly Grid _dropTable = new();
    private readonly TextBlock _dropNotes = new() { Foreground = Palette.TextMuted, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 8, 0, 0) };
    private DropRateResult? _dropRates;
    private DateTime _dropRatesAt = DateTime.MinValue;
    private bool _dropRatesBusy, _dropRatesAgain, _dropMonstersFilling;

    private UIElement DropRatesCard()
    {
        // Item, Drops, Rate, Likely range, 1 in (yours), Everyone: they fit the card at the window's first width (860). Everyone's
        // column takes no room without everyone's totals (ShowDropRates).
        _dropTable.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 140 });
        foreach (var w in new[] { 56, 52, 104, 76, EveryoneWidth })
            _dropTable.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        _dropMonster.SelectionChanged += (_, _) =>
        {
            if (!_dropMonstersFilling) ShowDropRates();
        };
        _fullLoot.Checked += (_, _) => { if (!_fullLootSyncing) _host.Actions.SetFullLoot(true); };
        _fullLoot.Unchecked += (_, _) => { if (!_fullLootSyncing) _host.Actions.SetFullLoot(false); };
        _dropFullLootOnly.Changed += _ => RefreshDropRates(force: true);
        return Card("Drop rates",
            "How often you picked up each item per kill. What you leave lying counts as not dropped, so true rates come only from " +
            "play marked as picking up everything. Only kills outside a party count. Everyone: the same from all players who share, " +
            "once there is enough of it.",
            _fullLoot, Row("Count", _dropFullLootOnly), Row("Monster", _dropMonster), _dropTable, _dropNotes);
    }

    private bool _fullLootSyncing;

    /// <summary>The tray menu and a new session change it too.</summary>
    private void SyncFullLoot()
    {
        _fullLootSyncing = true;
        _fullLoot.IsChecked = _host.Actions.FullLoot();
        _fullLootSyncing = false;
    }

    /// <summary>Works the rates out again, off the window's thread: a long history takes a moment.</summary>
    private async void RefreshDropRates(bool force)
    {
        if (_dropRatesBusy)
        {
            _dropRatesAgain |= force;
            return;
        }
        if (!force && DateTime.UtcNow - _dropRatesAt < _dropRatesEvery) return;
        _dropRatesAgain = false;
        _dropRatesBusy = true;
        _dropRatesAt = DateTime.UtcNow;
        try
        {
            var sessions = _host.History().Sessions;
            var current = _host.Session();
            var vocabulary = _host.GameData()?.Vocabulary;
            var fullLootOnly = _dropFullLootOnly.Value;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            _dropRates = await Task.Run(() => DropRates.Build(
                sessions.SelectMany(s => s.DropData ?? []).Concat(current.DropStretches())
                    .Where(s => s.FullLoot || !fullLootOnly), vocabulary));
            // Less often when it takes long, so it never costs the game more than about 2% of one core.
            _dropRatesEvery = TimeSpan.FromSeconds(Math.Max(30, clock.Elapsed.TotalSeconds * 50));
            FillDropMonsters(_dropRates);
            ShowDropRates();
        }
        finally
        {
            _dropRatesBusy = false;
        }
        if (_dropRatesAgain) RefreshDropRates(force: true); // the choice changed meanwhile
    }

    /// <summary>The monsters killed, most first; the one chosen stays chosen.</summary>
    private void FillDropMonsters(DropRateResult result)
    {
        if (_dropMonster.IsDropDownOpen) return; // not while one is being picked
        var chosen = (_dropMonster.SelectedItem as ComboBoxItem)?.Tag as string;
        _dropMonstersFilling = true;
        _dropMonster.Items.Clear();
        foreach (var m in result.Monsters)
            _dropMonster.Items.Add(new ComboBoxItem { Content = $"{m.Mob} ({Count(m.Kills)} kills)", Tag = m.Mob });
        _dropMonster.SelectedItem = _dropMonster.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == chosen)
                                    ?? _dropMonster.Items.OfType<ComboBoxItem>().FirstOrDefault();
        _dropMonster.IsEnabled = _dropMonster.Items.Count > 0;
        _dropMonstersFilling = false;
    }

    private void ShowDropRates()
    {
        _dropTable.Children.Clear();
        _dropTable.RowDefinitions.Clear();
        if (_dropRates is not { } result) return;
        var mob = (_dropMonster.SelectedItem as ComboBoxItem)?.Tag as string;
        var monster = result.Monsters.FirstOrDefault(m => m.Mob == mob);
        var notes = new List<string>();
        if (monster is null)
        {
            notes.Add(_dropFullLootOnly.Value
                ? "Nothing yet. Tick \"I'm picking up everything\" while you loot every drop."
                : "Nothing yet. Rates start with the first kills made from this version on, once the game data names the monsters.");
        }
        else
        {
            // Everyone's rate beside yours, when the shared totals have this monster (and items only others got, below yours).
            var everyone = _host.Shared.DropRates?.Get(monster.Mob);
            var others = everyone?.Drops.Where(e => e.Item != DropRates.Mesos && monster.Drops.All(d => !string.Equals(d.Item, e.Item, StringComparison.OrdinalIgnoreCase)))
                .ToList() ?? [];
            if (monster.Drops.Count == 0 && others.Count == 0)
                notes.Add("No drops of this monster picked up yet.");
            else
            {
                // With everyone's column, yours is "You" and both read "1 in 3.6", as the website writes rates, side by side.
                _dropTable.ColumnDefinitions[^1].Width = new GridLength(everyone is null ? 0 : EveryoneWidth);
                AddRow(_dropTable, Header("Item"), Header("Drops", right: true), Header("Rate", right: true), Header("Likely range", right: true),
                    Header(everyone is null ? "1 in" : "You", right: true), Header(everyone is null ? "" : "Everyone", right: true));
                foreach (var d in monster.Drops)
                {
                    var name = new TextBlock
                    {
                        Text = d.Item + (d.Shared ? "  ≈" : ""), TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center, ToolTip = d.Item,
                    };
                    AddRow(_dropTable, name, Cell(Count(d.Drops)), Cell(Percent(d.Rate), bold: true),
                        Cell($"{Percent(d.Low)} – {Percent(d.High)}"),
                        Cell(d.Rate <= 0 ? "–" : everyone is null ? OneIn(d.Rate) : "1 in " + OneIn(d.Rate)),
                        EveryoneCell(everyone, everyone?.Drop(d.Item)));
                }
                foreach (var e in others)
                    AddRow(_dropTable, new TextBlock
                        {
                            Text = e.Item, Foreground = Palette.TextDim, TextTrimming = TextTrimming.CharacterEllipsis,
                            VerticalAlignment = VerticalAlignment.Center, ToolTip = $"{e.Item}: you haven't picked it up from this monster yet",
                        },
                        Cell("–"), Cell("–"), Cell(""), Cell("–"), EveryoneCell(everyone, e));
            }
            if (monster.Drops.Any(d => d.Shared))
                notes.Add("≈ other monsters killed there may drop it too. The drops are divided by how the mix of kills differed " +
                          "over time; a map where only one of them lives makes it sure.");
            if (everyone is not null)
            {
                var who = everyone.Players is { } p ? $" by {p} players" : "";
                notes.Add($"Everyone: {Count(everyone.Kills)} kills{who}, totals of {_host.Shared.DropRates!.GeneratedAt.ToLocalTime().ToString("d MMM", CultureInfo.InvariantCulture)}." +
                          (everyone.FullLoot == false ? " ≈ these are of what was picked up: not enough play picking up everything yet." : ""));
            }
        }
        if (result.PartyKills > 0) notes.Add($"{result.PartyKills:N0} kills made in a party (or where that couldn't be told) are left out.");
        if (result.UnclearKills > 0) notes.Add($"{result.UnclearKills:N0} kills are left out because too many around them couldn't be named.");
        _dropNotes.Text = string.Join("\n", notes);
        _dropNotes.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private const int EveryoneWidth = 84;

    private static string OneIn(double rate) => (1 / rate).ToString(rate > 0.1 ? "0.0" : "#,0", CultureInfo.InvariantCulture);

    /// <summary>"1 in 3.6", "≈" when the shared rates aren't from full-loot play only; the range on hover.</summary>
    private static TextBlock EveryoneCell(Core.Sharing.Totals.SharedMonster? monster, Core.Sharing.Totals.SharedDrop? drop)
    {
        if (monster is null) return Cell("");
        if (drop is null) return Cell("–");
        var cell = Cell((monster.FullLoot == false ? "≈ " : "") + "1 in " + OneIn(drop.Rate));
        cell.ToolTip = $"Everyone: most likely {Percent(drop.Low)} – {Percent(drop.High)}" +
                       (drop.Low > 0 ? $" (1 in {OneIn(drop.High)} to 1 in {OneIn(drop.Low)})" : "") +
                       (monster.Players is { } p ? $", {p} players" : "");
        return cell;
    }

    private static string Count(double n) => n.ToString("#,0", CultureInfo.InvariantCulture);

    private static string Percent(double rate) =>
        (rate * 100).ToString(rate >= 0.1 ? "0" : rate >= 0.01 ? "0.0" : "0.00", CultureInfo.InvariantCulture) + "%";
}
