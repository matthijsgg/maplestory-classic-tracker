using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MapleTracker.Core.Sharing.Pool;

namespace MapleTracker.App;

/// <summary>
/// The one-time question, after the first saved session that has something to send: share your counts with other players?
/// Shows exactly that upload, what is and isn't sent, and the licence. Either answer (or closing it) is final: it isn't asked
/// again, and the switch stays on the Sharing tab.
/// </summary>
internal sealed class SharingQuestionWindow : Window
{
    /// <param name="share">"Share": switch on, queueing exactly <paramref name="preview"/>.</param>
    public SharingQuestionWindow(PoolPreview preview, System.Action share, System.Action asked)
    {
        Title = "MapleTracker: share your counts?";
        Icon = Theme.AppIcon;
        Width = 620;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Window;
        Foreground = Palette.Text;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        UseLayoutRounding = true;
        SourceInitialized += (_, _) => Theme.UseDarkTitleBar(this);

        var stack = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(Theme.Logo(30));
        head.Children.Add(new TextBlock
        {
            Text = "Share your counts with other players?", FontSize = 18, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        });
        stack.Children.Add(head);
        stack.Children.Add(Text(SharingText.Use + " This is exactly what your last session would send:", Palette.TextDim, new Thickness(0, 12, 0, 8)));

        var bodies = preview.Uploads.Select(u => u.Body).ToList();
        var box = SharingText.PreviewBox(220);
        box.Text = SharingText.Preview(bodies);
        stack.Children.Add(box);
        stack.Children.Add(Text(SharingText.Size(bodies) + SharingText.LeftOut(preview), Palette.TextMuted, new Thickness(0, 4, 0, 10)));

        stack.Children.Add(Text("Sent", Palette.Text, new Thickness(0, 0, 0, 4), bold: true));
        foreach (var line in SharingText.Sent) stack.Children.Add(Bullet(line));
        stack.Children.Add(Text("Never sent", Palette.Text, new Thickness(0, 8, 0, 4), bold: true));
        foreach (var line in SharingText.NotSent) stack.Children.Add(Bullet(line));
        stack.Children.Add(SharingText.LicenceLine());
        stack.Children.Add(Text("You can switch it off, or delete what you shared, any time on the Sharing tab.", Palette.TextMuted, new Thickness(0, 6, 0, 0)));

        var yes = new Button { Content = "Share", Style = Theme.Style("AccentButton"), MinWidth = 110, Margin = new Thickness(0, 0, 8, 0) };
        var no = new Button { Content = "No thanks", MinWidth = 96, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(yes);
        buttons.Children.Add(no);
        stack.Children.Add(buttons);
        Content = stack;

        yes.Click += (_, _) =>
        {
            share();
            Close();
        };
        no.Click += (_, _) => Close();
        Closed += (_, _) => asked();
    }

    private static TextBlock Text(string text, Brush brush, Thickness margin, bool bold = false) => new()
    {
        Text = text, Foreground = brush, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = margin,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
    };

    private static UIElement Bullet(string line)
    {
        var row = new DockPanel { Margin = new Thickness(0, 1, 0, 3) };
        var dot = new Ellipse { Width = 5, Height = 5, Fill = Palette.Accent, Margin = new Thickness(2, 7, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(dot, Dock.Left);
        row.Children.Add(dot);
        row.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, Foreground = Palette.TextDim });
        return row;
    }
}
