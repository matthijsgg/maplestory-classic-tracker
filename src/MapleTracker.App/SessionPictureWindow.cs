using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MapleTracker.Core.GameData;
using MapleTracker.Core.Pricing;
using MapleTracker.Core.Settings;
using MapleTracker.Core.Sharing;

namespace MapleTracker.App;

/// <summary>
/// "Share picture": a session as one picture, check boxes for what it shows, and <b>Copy</b> and <b>Save as PNG</b>. The session
/// stays as it was when the window opened. Nothing is uploaded: the picture goes to the clipboard or a file, nowhere else.
/// </summary>
internal sealed class SessionPictureWindow : Window
{
    private const int CopyTries = 4;

    private readonly PictureSession _session;
    private readonly PictureItems _items;
    private readonly Func<string, ImageSource?> _icons;
    private readonly Func<string, ImageSource?> _characters;
    private readonly SessionPictureSettings _show;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly Func<string, bool> _sceneLoading;
    private string? _sceneAsked;
    private readonly TextBlock _sceneNote = new()
    {
        Text = "Getting the map's scenery from maplestory.io: the first time for a map takes a minute or two.",
        Foreground = Palette.TextMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
    private readonly Button _copy = new() { Content = "Copy", Style = Theme.Style("AccentButton"), MinWidth = 110, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
    private readonly Button _save = new() { Content = "Save as PNG…", MinWidth = 120, Margin = new Thickness(0, 0, 8, 0) };
    private readonly DispatcherTimer _refresh;
    private SessionPicture? _shown;
    private BitmapSource? _bitmap;

    /// <param name="show">The check boxes, from the settings; changed here and kept with <paramref name="keep"/>.</param>
    /// <param name="character">The character with this id (the session's <see cref="Core.Tracking.SessionRecord.Character"/>).</param>
    /// <param name="characterImage">Its picture.</param>
    /// <param name="scene">The scenery of the map with this name, once it is here (asked for now otherwise).</param>
    /// <param name="sceneLoading">That scenery is being downloaded.</param>
    public SessionPictureWindow(PictureSession session, PriceBook prices, ProfitSettings profit, Func<string, ImageSource?> icons,
        SessionPictureSettings show, Action keep, Func<string, PictureCharacter?> character, Func<string, ImageSource?> characterImage,
        Func<string, MapScene?> scene, Func<string, bool> sceneLoading)
    {
        _session = session;
        _icons = icons;
        _characters = characterImage;
        _show = show;
        _sceneLoading = sceneLoading;
        _items = new PictureItems(prices, profit, item => icons(item) is BitmapSource b ? new IconSize(b.PixelWidth, b.PixelHeight) : null, character,
            map =>
            {
                _sceneAsked = map;
                return scene(map);
            });

        Title = "Share picture";
        Icon = Theme.AppIcon;
        Width = 800;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Window;
        Foreground = Palette.Text;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        UseLayoutRounding = true;
        SourceInitialized += (_, _) => Theme.UseDarkTitleBar(this);

        var stack = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _image.MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 260, 200, 640);
        stack.Children.Add(new Border { BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center, Child = _image });
        stack.Children.Add(_sceneNote);

        var boxes = new WrapPanel { Margin = new Thickness(0, 16, 0, 8) };
        void Choice(string label, bool available, bool on, Action<bool> set)
        {
            if (!available) return; // this session has none
            var box = new CheckBox { Content = label, IsChecked = on, Margin = new Thickness(0, 0, 20, 8) };
            void Changed(bool value)
            {
                set(value);
                keep();
                SetStatus("");
                Render();
            }
            box.Checked += (_, _) => Changed(true);
            box.Unchecked += (_, _) => Changed(false);
            boxes.Children.Add(box);
        }
        var has = SessionPictureContent.Available(session, _items);
        Choice("Character", has.Character, show.Character, v => show.Character = v);
        Choice("Name", has.CharacterName, show.CharacterName, v => show.CharacterName = v);
        Choice("Maps", has.Map, show.Map, v => show.Map = v);
        Choice("Profit", has.Profit, show.Profit, v => show.Profit = v);
        Choice("Mesos", has.Mesos, show.Mesos, v => show.Mesos = v);
        Choice("Drops", has.Drops, show.Drops, v => show.Drops = v);
        Choice("Party", has.Party, show.Party, v => show.Party = v);
        Choice("Date", has.Date, show.Date, v => show.Date = v);
        stack.Children.Add(boxes);

        var buttons = new DockPanel();
        foreach (var b in new[] { _copy, _save })
        {
            DockPanel.SetDock(b, Dock.Left);
            buttons.Children.Add(b);
        }
        var close = new Button { Content = "Close", MinWidth = 96, IsCancel = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);
        buttons.Children.Add(_status);
        stack.Children.Add(buttons);
        stack.Children.Add(new TextBlock
        {
            Text = "Drawn from MapleTracker's own numbers, your character's picture and the map's scenery (with Map): no names unless you tick " +
                   "Name, no party names, no chat. Nothing is uploaded.",
            Foreground = Palette.TextMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0),
        });
        Content = stack;

        _copy.Click += async (_, _) => await CopyAsync();
        _save.Click += (_, _) => Save();
        Render();

        // Icons, prices and the scenery that are still being downloaded show up when they arrive.
        _refresh = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Render(), Dispatcher);
        _refresh.Start();
        Closed += (_, _) => _refresh.Stop();
    }

    /// <summary>Draws the picture, if it isn't the one shown already.</summary>
    private void Render()
    {
        _sceneAsked = null;
        var content = SessionPictureContent.From(_session, _items, _show, TimeZoneInfo.Local);
        _sceneNote.Visibility = content.Scene is null && _sceneAsked is { } map && _sceneLoading(map) ? Visibility.Visible : Visibility.Collapsed;
        var picture = SessionPictureLayout.Build(content, SessionPicturePainter.Measure);
        if (_shown is { } shown && shown.Height == picture.Height && ReferenceEquals(shown.Scene, picture.Scene) &&
            shown.Elements.SequenceEqual(picture.Elements)) return;
        _shown = picture;
        _image.Source = _bitmap = SessionPicturePainter.Paint(picture, _icons, _characters);
    }

    /// <summary>
    /// As a bitmap and as a PNG, since programs differ in what they take. Another program can hold the clipboard for a moment:
    /// a few tries.
    /// </summary>
    private async Task CopyAsync()
    {
        if (_bitmap is not { } bitmap) return;
        _copy.IsEnabled = false;
        try
        {
            var png = new MemoryStream(SessionPicturePainter.Png(bitmap));
            var data = new DataObject();
            data.SetImage(bitmap);
            data.SetData("PNG", png);
            for (var i = 1; ; i++)
            {
                try
                {
                    Clipboard.SetDataObject(data, copy: true); // stays after MapleTracker closes
                    SetStatus("Copied. Paste it with Ctrl+V.");
                    return;
                }
                catch (ExternalException) when (i < CopyTries)
                {
                    await Task.Delay(150);
                }
            }
        }
        catch (Exception ex) when (ex is ExternalException or InvalidDataException or OutOfMemoryException)
        {
            SetStatus("Couldn't copy: another program is using the clipboard. Try again, or save it as a PNG.", problem: true);
        }
        finally
        {
            _copy.IsEnabled = true;
        }
    }

    private void Save()
    {
        if (_bitmap is not { } bitmap) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save the picture",
            Filter = "PNG picture (*.png)|*.png",
            FileName = "MapleTracker session.png",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllBytes(dialog.FileName, SessionPicturePainter.Png(bitmap));
            SetStatus($"Saved {Path.GetFileName(dialog.FileName)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SetStatus("Couldn't save: " + ex.Message, problem: true);
        }
    }

    private void SetStatus(string text, bool problem = false)
    {
        _status.Text = text;
        _status.Foreground = problem ? Palette.Bad : Palette.Good;
    }
}
