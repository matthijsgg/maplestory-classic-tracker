using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MapleTracker.App;

namespace MapleTracker.UiShots;

/// <summary>
/// Builds MapleTracker's windows off-screen with made-up data (<see cref="FakeWorld"/>) and saves each as a PNG, so the UI can be
/// looked at without the game or a real data folder. See README.md.
/// </summary>
internal static class Program
{
    private static string _out = "";
    private static readonly List<string> Saved = [];

    [STAThread]
    private static int Main(string[] args)
    {
        _out = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "mapletracker-ui-shots"));
        Directory.CreateDirectory(_out);
        // Never the player's data folder: everything the app's code might read or write goes to a throwaway one.
        var scratch = Path.Combine(Path.GetTempPath(), "mapletracker-ui-shots-data", Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("MAPLETRACKER_DATA_DIR", Path.Combine(scratch, "app"));
        // A stuck dispatcher must not leave a process behind.
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromMinutes(3));
            Console.Error.WriteLine("Timed out.");
            Environment.Exit(2);
        }) { IsBackground = true };
        watchdog.Start();

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Theme.Install(app);
        var code = 0;
        app.Startup += (_, _) => app.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                await RenderAll(scratch);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                code = 1;
            }
            foreach (var path in Saved) Console.WriteLine(path);
            try
            {
                Directory.Delete(scratch, recursive: true);
            }
            catch (IOException)
            {
            }
            // Not app.Shutdown(): closing the main window could ask about unsaved changes.
            Environment.Exit(code);
        });
        app.Run();
        return code;
    }

    private static async Task RenderAll(string scratch)
    {
        // 1. Sharing unavailable: the Release state until the server is live.
        {
            var world = new FakeWorld(Path.Combine(scratch, "unavailable"), Sharing.Unavailable);
            var window = await Open(world, "Sharing");
            SaveWindow(window, "sharing-unavailable-window");
            SavePage(window, "Sharing", "sharing-unavailable-page");
            await SelectTab(window, world, "Maps");
            await Settle(1500); // the drop rates are worked out off the window's thread
            if (FindCard(window, "Drop rates") is { } drops) SaveElement(drops, "drop-rates-card-no-totals");
            window.Hide();
        }

        // 2. Available, off: the preview of what switching on sends, and the one-time question.
        {
            var world = new FakeWorld(Path.Combine(scratch, "off"), Sharing.Off);
            var window = await Open(world, "Sharing");
            SaveWindow(window, "sharing-off-window");
            SavePage(window, "Sharing", "sharing-off-page");
            OpenDetails(window, "What is and isn't sent");
            await Settle();
            SavePage(window, "Sharing", "sharing-off-page-details");

            await SelectTab(window, world, "Maps");
            await Settle(1500); // the drop rates are worked out off the window's thread
            SaveWindow(window, "maps-window");
            SavePage(window, "Maps", "maps-page");
            if (Find<TextBlock>(window, t => t.Text.StartsWith("Everyone at level", StringComparison.Ordinal)) is { } versus)
            {
                SaveElement((FrameworkElement?)Card(versus) ?? versus, "maps-versus-card");
                if (versus.ToolTip is { } tip) await SaveToolTip(tip, "maps-versus-tooltip");
            }
            else Console.Error.WriteLine("No \"Everyone at level\" line on the Maps tab.");
            if (FindCard(window, "Drop rates") is { } drops)
            {
                SaveElement(drops, "drop-rates-card");
                var everyoneCell = Find<TextBlock>(drops, t => t.Text.StartsWith("1 in", StringComparison.Ordinal) && t.ToolTip is not null)
                                   ?? Find<TextBlock>(drops, t => t.Text.StartsWith("≈ 1 in", StringComparison.Ordinal) && t.ToolTip is not null);
                if (everyoneCell?.ToolTip is { } tip) await SaveToolTip(tip, "drop-rates-everyone-tooltip");
            }

            await SelectTab(window, world, "Settings");
            if (FindCard(window, "Your characters") is { } characters) SaveElement(characters, "characters-card");
            window.Hide();

            var question = new SharingQuestionWindow(world.Pool.Preview(world.Sessions), () => { }, () => { });
            await ShowOffScreen(question);
            SaveElement((FrameworkElement)question.Content, "sharing-question", Palette.Window, withMargin: true);
            question.Hide();
        }

        // 3. Available, on: what is waiting, the queued uploads, "Delete what I shared".
        {
            var world = new FakeWorld(Path.Combine(scratch, "on"), Sharing.On);
            var window = await Open(world, "Sharing");
            SaveWindow(window, "sharing-on-window");
            SavePage(window, "Sharing", "sharing-on-page");
            window.Hide();
        }
    }

    // ── The window ─────────────────────────────────────────────────────────────────────────────────────────

    private static async Task<SettingsWindow> Open(FakeWorld world, string tab)
    {
        var window = new SettingsWindow(world.Settings, world.Host_);
        await ShowOffScreen(window);
        window.SetStatus(null);
        await SelectTab(window, world, tab);
        return window;
    }

    /// <summary>Shown where no screen is, without taking the focus: WPF lays out and renders only shown windows.</summary>
    private static async Task ShowOffScreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = SystemParameters.VirtualScreenLeft - window.Width - 4000;
        window.Top = SystemParameters.VirtualScreenTop;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Show();
        await Settle();
    }

    /// <summary>Opens a tab as a click would, then gives it what the app gives it once a second.</summary>
    private static async Task SelectTab(SettingsWindow window, FakeWorld world, string header)
    {
        var tabs = Find<TabControl>(window, _ => true)!;
        tabs.SelectedItem = tabs.Items.OfType<TabItem>().First(t => (string)t.Header == header);
        await Settle();
        window.ShowLive(world.Live(), tabChanged: true);
        window.SharedTotalsChanged();
        window.SharingChanged();
        await Settle();
    }

    private static void OpenDetails(DependencyObject root, string label)
    {
        if (Find<Button>(root, b => b.Content is string s && s.Contains(label, StringComparison.Ordinal)) is { } button)
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private static async Task Settle(int ms = 300)
    {
        await Task.Delay(ms);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    // ── Saving pictures ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What the player sees: the window's inside at its size (860 × 640), without the title bar.</summary>
    private static void SaveWindow(Window window, string name) => SaveElement((FrameworkElement)window.Content, name, Palette.Window, withMargin: true);

    /// <summary>The whole of a tab's page, also what is scrolled out of view.</summary>
    private static void SavePage(SettingsWindow window, string header, string name)
    {
        var tabs = Find<TabControl>(window, _ => true)!;
        var page = (ScrollViewer)tabs.Items.OfType<TabItem>().First(t => (string)t.Header == header).Content;
        SaveElement((FrameworkElement)page.Content, name, Palette.Window);
    }

    private static void SaveElement(FrameworkElement element, string name, Brush? background = null, bool withMargin = false)
    {
        element.UpdateLayout();
        var m = withMargin ? element.Margin : default;
        var (w, h) = (Math.Ceiling(element.ActualWidth + m.Left + m.Right), Math.Ceiling(element.ActualHeight + m.Top + m.Bottom));
        if (w < 1 || h < 1)
        {
            Console.Error.WriteLine($"{name}: nothing to draw ({w} × {h}).");
            return;
        }
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var rect = new Rect(0, 0, w, h);
            dc.DrawRectangle(background ?? Palette.Window, null, rect);
            // A visual brush draws the element where it sits in its parent (its margin, its place in a list): look there.
            var at = VisualTreeHelper.GetOffset(element);
            dc.DrawRectangle(new VisualBrush(element)
            {
                Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(at.X - m.Left, at.Y - m.Top, w, h),
                AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
            }, null, rect);
        }
        var bitmap = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var path = Path.Combine(_out, name + ".png");
        using (var file = File.Create(path)) encoder.Save(file);
        Saved.Add(path);
    }

    /// <summary>
    /// A tooltip as it would show: a ToolTip can't be put in a window, so this is its template from Theme.xaml (the border, the
    /// 360 wide limit, wrapped text) with the system's tooltip font, in a small window of its own.
    /// </summary>
    private static async Task SaveToolTip(object tip, string name)
    {
        var look = new Border
        {
            Background = Palette.Surface, BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6), MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left,
            Child = tip as UIElement ?? new TextBlock { Text = tip.ToString(), TextWrapping = TextWrapping.Wrap },
        };
        TextElement.SetForeground(look, Palette.Text);
        TextElement.SetFontFamily(look, SystemFonts.StatusFontFamily);
        TextElement.SetFontSize(look, SystemFonts.StatusFontSize);
        var host = new Window
        {
            Width = 400, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Background = Palette.Window, Content = new Border { Padding = new Thickness(12), Child = look },
        };
        await ShowOffScreen(host);
        SaveElement((FrameworkElement)host.Content, name, Palette.Window);
        host.Close();
    }

    // ── Finding things in the window ───────────────────────────────────────────────────────────────────────

    private static T? Find<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        var queue = new Queue<DependencyObject>([root]);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is T t && match(t)) return t;
            var children = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetChildrenCount(node) : 0;
            for (var i = 0; i < children; i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
            // Pages of tabs not shown aren't in the visual tree: the logical tree has them.
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                if (child is not Visual v || VisualTreeHelper.GetParent(v) is null) queue.Enqueue(child);
        }
        return null;
    }

    /// <summary>The card (a page's box) with this heading.</summary>
    private static Border? FindCard(DependencyObject root, string heading) =>
        Find<TextBlock>(root, t => t.Inlines.FirstOrDefault() is Run r && r.Text == heading && t.FontSize > 14) is { } title ? Card(title) : null;

    private static Border? Card(DependencyObject inside)
    {
        for (var node = VisualTreeHelper.GetParent(inside) ?? LogicalTreeHelper.GetParent(inside); node is not null;
             node = VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node))
            if (node is Border { CornerRadius.TopLeft: 10 } card) return card;
        return null;
    }
}
