using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MapleTracker.App;

/// <summary>
/// A choice of a few options shown as joined buttons ("7 days | 30 days | All"). <see cref="Changed"/> fires only
/// when the user picks one, not when <see cref="Value"/> is set from code.
/// </summary>
internal sealed class Segmented<T> : Border where T : notnull
{
    private readonly List<(T Value, RadioButton Button)> _options = new();
    private T _value;
    private bool _setting;

    public Segmented(params (T Value, string Label)[] options)
    {
        Background = Palette.Input;
        BorderBrush = Palette.Line;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(7);
        Padding = new Thickness(2);
        HorizontalAlignment = HorizontalAlignment.Left;
        _value = options[0].Value;
        // No GroupName: radio buttons with the same parent are one group, which keeps each choice to itself.
        var panel = new WrapPanel();
        foreach (var (value, label) in options)
        {
            var button = new RadioButton { Content = label, Style = Theme.Style("SegmentButton") };
            button.Checked += (_, _) =>
            {
                if (_setting) return;
                _value = value;
                Changed?.Invoke(value);
            };
            _options.Add((value, button));
            panel.Children.Add(button);
        }
        Child = panel;
        // A choice set before the page was first shown is applied again once it is.
        Loaded += (_, _) => Value = _value;
    }

    public event Action<T>? Changed;

    public T Value
    {
        get => _value;
        set
        {
            _value = value;
            _setting = true;
            foreach (var (v, b) in _options) b.IsChecked = EqualityComparer<T>.Default.Equals(v, value);
            _setting = false;
        }
    }

    /// <summary>The button of one option, e.g. to give it a tooltip or disable it.</summary>
    public RadioButton ButtonFor(T value) => _options.First(o => EqualityComparer<T>.Default.Equals(o.Value, value)).Button;
}

/// <summary>A thin progress bar: a track with the done part in a colour.</summary>
internal sealed class ProgressLine : Grid
{
    private readonly ColumnDefinition _done = new();
    private readonly ColumnDefinition _rest = new();
    private readonly Border _fill;

    public ProgressLine(Brush fill, double height = 8)
    {
        Height = height;
        ColumnDefinitions.Add(_done);
        ColumnDefinitions.Add(_rest);
        var track = new Border { Background = Palette.Input, CornerRadius = new CornerRadius(height / 2) };
        SetColumnSpan(track, 2);
        Children.Add(track);
        _fill = new Border { Background = fill, CornerRadius = new CornerRadius(height / 2) };
        Children.Add(_fill);
        Fraction = 0;
    }

    public double Fraction
    {
        set
        {
            var f = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
            _done.Width = new GridLength(f, GridUnitType.Star);
            _rest.Width = new GridLength(1 - f, GridUnitType.Star);
            _fill.Visibility = f > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public Brush Fill
    {
        set => _fill.Background = value;
    }
}
