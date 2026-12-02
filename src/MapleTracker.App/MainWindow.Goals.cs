using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MapleTracker.Core.Parsing;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App;

/// <summary>
/// The Goals tab: add EXP and meso goals, follow them, and choose items that don't count for meso goals. Changes
/// here are saved at once (goals.json), like the timers.
/// </summary>
internal sealed partial class SettingsWindow
{
    private const string FinishLevel = "finish";

    private readonly Segmented<string> _goalKind = new(
        (nameof(GoalKind.GainExp), "Gain EXP"), (FinishLevel, "Finish this level"), (nameof(GoalKind.ReachPercent), "Reach % of level"),
        (nameof(GoalKind.ReachLevel), "Reach level"), (nameof(GoalKind.MesoWorth), "Meso worth"));
    private readonly TextBox _goalAmount = new() { Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _goalAmountLabel = new() { Foreground = Palette.TextDim, Margin = new Thickness(0, 0, 0, 6) };
    private readonly StackPanel _goalAmountField = new() { Margin = new Thickness(0, 4, 0, 10) };
    private readonly Segmented<PriceOption> _goalPrices = new((PriceOption.Npc, "NPC price"), (PriceOption.FreeMarket, "FM price"), (PriceOption.Best, "Best of both"));
    private readonly CheckBox _goalInventory = new() { Content = "Use the inventory's meso count when known (includes what you spend at NPCs)", Margin = new Thickness(0, 4, 0, 6) };
    private readonly StackPanel _goalMesoOptions = new();
    private readonly CheckBox _goalOnlySession = new() { Content = "Count only this session", Margin = new Thickness(0, 4, 0, 10) };
    private readonly TextBlock _goalError = new() { Foreground = Palette.Bad, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    private readonly StackPanel _goalList = new();
    private readonly TextBlock _goalNone = new() { Text = "No goals yet. Add one above.", Foreground = Palette.TextMuted };
    private readonly StackPanel _goalItems = new();
    private string _goalListKey = "";

    private UIElement GoalsPage()
    {
        _goalKind.Value = nameof(GoalKind.GainExp);
        _goalKind.Changed += _ => UpdateGoalForm();
        _goalPrices.Value = PriceOption.Npc;
        _goalAmountField.Children.Add(_goalAmountLabel);
        _goalAmountField.Children.Add(_goalAmount);
        _goalMesoOptions.Children.Add(Row("Items at", _goalPrices));
        _goalMesoOptions.Children.Add(_goalInventory);
        _goalMesoOptions.Children.Add(Hint("Worth = mesos picked up + value of the items looted − cost of the potions used. Items " +
                                           "without a price count as 0; NPC is used where an FM price is missing."));
        var add = new Button { Content = "Add goal", Style = Theme.Style("AccentButton"), HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) => AddGoal();
        _goalAmount.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) AddGoal(); };
        UpdateGoalForm();

        var form = Card("New goal", "EXP and meso goals add up over sessions and restarts until reached or removed. " +
                                    "The ETA uses the current rate and pauses with auto-pause.",
            _goalKind, new Border { Height = 10 }, _goalAmountField, _goalMesoOptions, _goalOnlySession, _goalError, add);
        var list = Card("Your goals", null, _goalNone, _goalList);
        var items = Card("Items that don't count", "Ticked items are left out of meso goals, e.g. quest items you won't sell. " +
                                                  "Items you looted this session and items on the Prices tab are listed.", _goalItems);
        return Page("Goals", "When a goal is reached, the panels flash once and it is marked done.", form, list, items);
    }

    private void UpdateGoalForm()
    {
        var kind = _goalKind.Value;
        _goalAmountField.Visibility = kind == FinishLevel ? Visibility.Collapsed : Visibility.Visible;
        _goalAmountLabel.Text = kind switch
        {
            nameof(GoalKind.GainExp) => "EXP to gain (e.g. 5M, 250k)",
            nameof(GoalKind.ReachPercent) => "% of the level (1–99)",
            nameof(GoalKind.ReachLevel) => "Level to reach",
            _ => "Worth in mesos (e.g. 10M)",
        };
        _goalMesoOptions.Visibility = kind == nameof(GoalKind.MesoWorth) ? Visibility.Visible : Visibility.Collapsed;
        _goalError.Visibility = Visibility.Collapsed;
    }

    private void AddGoal()
    {
        if (_live is not { } live) return;
        var kind = _goalKind.Value;
        var goal = new Goal
        {
            Kind = kind == FinishLevel ? GoalKind.ReachPercent : Enum.Parse<GoalKind>(kind),
            OnlyThisSession = _goalOnlySession.IsChecked == true,
            Prices = _goalPrices.Value,
            UseInventoryMesos = _goalInventory.IsChecked == true,
        };
        string? error = null;
        var level = _host.Level.Level;
        if (kind == FinishLevel)
        {
            goal.Target = 100;
        }
        else if (!AmountText.TryParse(_goalAmount.Text, out var amount))
        {
            error = "Enter an amount, e.g. 5M, 250k or 1,000,000.";
        }
        else
        {
            goal.Target = amount;
            if (goal.Kind == GoalKind.ReachPercent && amount >= 100) error = "Use \"Finish this level\" for 100%; enter 1 to 99 here.";
            if (goal.Kind == GoalKind.ReachLevel)
            {
                if (level is null) error = "Set your level first (Display tab): MapleTracker can only count levels from there.";
                else if (amount <= level || amount > 250 || amount != Math.Floor(amount)) error = $"Enter a level above your level ({level}).";
            }
        }
        if (error is not null)
        {
            _goalError.Text = error;
            _goalError.Visibility = Visibility.Visible;
            return;
        }
        _host.Goals.Add(goal, live.Snapshot, new GoalContext(live.SessionStarted, level, 0, false));
        _host.GoalsChanged();
        _goalAmount.Text = "";
        _goalError.Visibility = Visibility.Collapsed;
        RefreshGoals(live, rebuild: true);
    }

    private void RefreshGoals(LiveView v, bool rebuild)
    {
        var goals = _host.Goals.Goals;
        // Open goals first, then done ones, newest first.
        var progress = v.Goals.Where(p => goals.Contains(p.Goal))
            .OrderBy(p => p.Goal.Done is not null).ThenByDescending(p => p.Goal.Done ?? p.Goal.Created).ToList();
        var key = string.Join(",", progress.Select(p => p.Goal.Id + (p.Goal.Done is null ? "" : "d")));
        if (rebuild || key != _goalListKey)
        {
            _goalListKey = key;
            _goalList.Children.Clear();
            foreach (var p in progress)
            {
                var id = p.Goal.Id;
                _goalList.Children.Add(new GoalRow(p.Goal, () =>
                {
                    _host.Goals.Remove(id);
                    _host.GoalsChanged();
                    if (_live is { } live) RefreshGoals(live, rebuild: true);
                }).Root);
            }
            if (rebuild) FillGoalItems(v);
        }
        for (var i = 0; i < progress.Count; i++)
            ((GoalRow)((FrameworkElement)_goalList.Children[i]).Tag).Show(progress[i], v.Snapshot.At);
        _goalNone.Visibility = progress.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The items to choose from: looted this session or on the price list, plus any already excluded.</summary>
    private void FillGoalItems(LiveView v)
    {
        _goalItems.Children.Clear();
        var book = _host.Goals;
        var names = v.Snapshot.Drops.Select(d => d.Item)
            .Concat(_host.Prices.All.Select(p => p.Item))
            .Concat(book.ExcludedItems)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count == 0)
        {
            _goalItems.Children.Add(new TextBlock { Text = "No items yet.", Foreground = Palette.TextMuted });
            return;
        }
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        foreach (var name in names)
        {
            var box = new CheckBox { Content = name, IsChecked = book.IsExcluded(name), Margin = new Thickness(0, 3, 12, 3) };
            box.Checked += (_, _) => { book.SetExcluded(name, true); _host.GoalsChanged(); };
            box.Unchecked += (_, _) => { book.SetExcluded(name, false); _host.GoalsChanged(); };
            grid.Children.Add(box);
        }
        _goalItems.Children.Add(grid);
    }
}
