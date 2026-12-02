using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MapleTracker.Core.Tracking;

namespace MapleTracker.App.Overlay;

/// <summary>
/// A sparkline: a tiny line chart with no axes, about as tall as the text, showing which way a rate is heading
/// over the last hour (one point a minute, see <see cref="RateHistory"/>). Gaps (idle, game not in front) break the
/// line; a map change gets a small tick. Scaled with <see cref="TrendScale"/>. With <see cref="Interactive"/>,
/// hovering shows the value and time of that minute (the panels are click-through, so only in the main window).
/// </summary>
internal sealed class TrendView : FrameworkElement
{
    private IReadOnlyList<TrendPoint> _points = [];
    private Brush _stroke = Palette.Accent;
    private Pen? _pen, _tickPen;

    public TrendView()
    {
        SnapsToDevicePixels = true;
        ToolTipService.SetInitialShowDelay(this, 0);
    }

    /// <summary>Formats a value for the hover text, e.g. "1.24M/h".</summary>
    public Func<double, string> FormatValue { get; set; } = v => Format.Compact(v) + "/h";

    public bool Interactive { get; init; }

    public void Show(IReadOnlyList<TrendPoint> points, Brush stroke)
    {
        _points = points;
        if (!ReferenceEquals(_stroke, stroke) || _pen is null)
        {
            _stroke = stroke;
            _pen = new Pen(stroke, 1.5) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            _pen.Freeze();
            _tickPen = new Pen(Palette.TextMuted, 1);
            _tickPen.Freeze();
        }
        InvalidateVisual();
    }

    /// <summary>Takes the width it is given; asks for none, so it never makes a panel wider.</summary>
    protected override Size MeasureOverride(Size available) => new(0, Height is > 0 and var h && !double.IsNaN(h) ? h : 14);

    protected override void OnRender(DrawingContext dc)
    {
        var (w, h) = (ActualWidth, ActualHeight);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // so hovering works between the points
        if (_points.Count < 2 || w <= 2 || h <= 2 || _pen is null) return;
        var (low, high) = TrendScale.Range(Values());
        var pad = 1.5;
        var (slots, offset) = Slots();
        double X(int i) => pad + (i + offset) * (w - 2 * pad) / (slots - 1);
        double Y(double v) => h - pad - (v - low) / (high - low) * (h - 2 * pad);

        StreamGeometry? geometry = null;
        StreamGeometryContext? ctx = null;
        var open = false;
        for (var i = 0; i < _points.Count; i++)
        {
            var p = _points[i];
            if (p.MapChanged) dc.DrawLine(_tickPen, new Point(X(i), h - 4), new Point(X(i), h));
            if (p.Value is not { } v)
            {
                open = false;
                continue;
            }
            var pt = new Point(X(i), Y(v));
            if (geometry is null)
            {
                geometry = new StreamGeometry();
                ctx = geometry.Open();
            }
            if (!open) ctx!.BeginFigure(pt, false, false);
            else ctx!.LineTo(pt, true, true);
            // A single point between gaps still shows as a dot.
            if (!open && (i + 1 >= _points.Count || _points[i + 1].Value is null)) dc.DrawEllipse(_stroke, null, pt, 1.2, 1.2);
            open = true;
        }
        if (geometry is null) return;
        ctx!.Close();
        geometry.Freeze();
        dc.DrawGeometry(null, _pen, geometry);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Interactive || _points.Count == 0 || ActualWidth <= 0) return;
        var x = e.GetPosition(this).X;
        var (slots, offset) = Slots();
        var index = (int)Math.Round(x / (ActualWidth / (slots - 1))) - offset;
        if (index < 0 || index >= _points.Count) { ToolTip = null; return; }
        var p = _points[index];
        ToolTip = $"{p.At.ToLocalTime():HH:mm}  ·  " + (p.Value is { } v ? FormatValue(v) : "idle or not in front") +
                  (p.MapChanged ? "  ·  map changed" : "");
    }

    /// <summary>
    /// The width holds at least <see cref="MinSlots"/> minutes, filled from the right, so a new session's few points
    /// don't stretch over the whole width; after that it grows to the full hour.
    /// </summary>
    private (int Slots, int Offset) Slots()
    {
        var slots = Math.Max(_points.Count, MinSlots);
        return (slots, slots - _points.Count);
    }

    private const int MinSlots = 15;

    private IEnumerable<double?> Values()
    {
        foreach (var p in _points) yield return p.Value;
    }
}
