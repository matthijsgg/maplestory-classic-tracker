using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MapleTracker.App;

/// <summary>
/// Scrolling in the main window: pages scroll with the wheel, the scroll bar and by swiping (touch screens; touchpads
/// send wheel scrolling). A list inside a page (a price table, the monsters) scrolls itself; the wheel or a swipe that
/// reaches its end carries on with the page, so you never get stuck in a list.
/// </summary>
internal static class Scrolling
{
    /// <summary>A scrolling page around <paramref name="content"/>, that can be swiped.</summary>
    public static ScrollViewer Page(UIElement content)
    {
        var page = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
        };
        Stylus.SetIsFlicksEnabled(page, false); // a swipe scrolls; it isn't a "back" gesture
        return page;
    }

    /// <summary>
    /// A list (DataGrid or ListBox) inside <paramref name="page"/>: it can be swiped, and the wheel over it first
    /// scrolls the page until the list's top reaches the window's top, then the list, then the page again past its end
    /// (and the other way going up). With <paramref name="reserve"/>, the list is as tall as the window less that many
    /// pixels, and never shorter than <paramref name="minHeight"/>: on a small screen it still shows a screenful of rows.
    /// </summary>
    public static void Nest(ScrollViewer page, Control list, double? reserve = null, double minHeight = 220)
    {
        if (reserve is { } r)
            page.SizeChanged += (_, _) => list.Height = Math.Max(minHeight, page.ActualHeight - r);
        list.Loaded += (_, _) =>
        {
            if (FirstChild<ScrollViewer>(list) is { } inner)
            {
                inner.PanningMode = PanningMode.VerticalFirst;
                Stylus.SetIsFlicksEnabled(inner, false);
            }
        };
        list.PreviewMouseWheel += (_, e) =>
        {
            if (!list.IsVisible || !page.IsAncestorOf(list)) return;
            var inner = FirstChild<ScrollViewer>(list);
            var atStart = inner is null || inner.VerticalOffset <= 0.5;
            var atEnd = inner is null || inner.VerticalOffset >= inner.ScrollableHeight - 0.5;
            var top = list.TranslatePoint(new Point(), page).Y; // the list's top, from the page's visible top
            var down = e.Delta < 0;
            var amount = -e.Delta * 0.4; // pixels the page moves: about 48 a notch, like a list
            bool pageFirst;
            if (down)
            {
                pageFirst = atEnd || (top > 0.5 && page.VerticalOffset < page.ScrollableHeight - 0.5);
                if (!atEnd && top > 0.5) amount = Math.Min(amount, top); // stop with the list's top at the window's top
            }
            else
            {
                pageFirst = atStart || (top < -0.5 && page.VerticalOffset > 0.5);
                if (!atStart && top < -0.5) amount = Math.Max(amount, top);
            }
            if (!pageFirst) return;
            page.ScrollToVerticalOffset(page.VerticalOffset + amount);
            e.Handled = true;
        };
    }

    /// <summary>
    /// Swiping in <paramref name="window"/>: the window doesn't bounce at the end of a page, and a swipe that reaches
    /// the end of a list carries on with the page around it.
    /// </summary>
    public static void EnableSwipe(Window window)
    {
        ScrollViewer? panning = null;
        var used = new Vector();
        // A scroll viewer that starts panning measures the finger against itself. Measured against the window
        // instead, the page can move under a list without the list's own panning seeing the finger move.
        window.AddHandler(UIElement.ManipulationStartingEvent, new EventHandler<ManipulationStartingEventArgs>((_, e) =>
        {
            panning = e.ManipulationContainer as ScrollViewer;
            used = new Vector();
            if (panning is not null) e.ManipulationContainer = window;
        }), handledEventsToo: true);
        window.AddHandler(UIElement.ManipulationBoundaryFeedbackEvent, new EventHandler<ManipulationBoundaryFeedbackEventArgs>((_, e) =>
        {
            e.Handled = true; // no bouncing window
            if (panning is null || Ancestor<ScrollViewer>(VisualTreeHelper.GetParent(panning)) is not { } outer) return;
            // The feedback is how far the finger went past the list's end since this swipe reached it.
            var past = e.BoundaryFeedback.Translation;
            var step = past.Y - used.Y;
            used = past;
            outer.ScrollToVerticalOffset(outer.VerticalOffset - step);
        }), handledEventsToo: true);
    }

    /// <summary>The first element of type <typeparamref name="T"/> inside <paramref name="root"/>, breadth first.</summary>
    public static T? FirstChild<T>(DependencyObject root) where T : DependencyObject
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is T found) return found;
                queue.Enqueue(child);
            }
        }
        return null;
    }

    private static T? Ancestor<T>(DependencyObject? from) where T : DependencyObject
    {
        for (var node = from; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is T found) return found;
        return null;
    }
}
