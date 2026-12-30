using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MapleTracker.Core.Characters;

namespace MapleTracker.App;

/// <summary>
/// Settings → Display → Your characters: each character seen in the status bar, with its picture (taken while playing), its name, and
/// <b>Take again</b> and <b>Forget</b>. Changes apply at once, like the Party tab. Names and pictures stay on this PC.
/// </summary>
internal sealed partial class SettingsWindow
{
    private readonly StackPanel _characterList = new();
    private readonly TextBlock _characterNone = Hint("No character seen yet. MapleTracker reads your character's name in the status bar while you play.");
    private readonly Dictionary<string, CharacterRow> _characterRows = new();

    private Border CharactersCard() => Card("Your characters",
        "While you play, MapleTracker takes a picture of your character: it finds the name tag under it and cuts it out of the map. Stand " +
        "still in a few different places with the name tag in view; walking, fighting and ropes don't count. It can be put on a shared " +
        "session picture. Names and pictures stay on this PC, in characters.json and the characters folder.",
        _characterNone, _characterList);

    /// <summary>Shows the characters as they are now: called when one is seen, renamed or gets its picture.</summary>
    public void RefreshCharacters()
    {
        var characters = _host.Characters.All.OrderByDescending(c => c.LastSeen).ToList();
        _characterNone.Visibility = characters.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var id in _characterRows.Keys.Except(characters.Select(c => c.Id)).ToList())
        {
            _characterList.Children.Remove(_characterRows[id].Root);
            _characterRows.Remove(id);
        }
        foreach (var c in characters)
        {
            if (!_characterRows.TryGetValue(c.Id, out var row))
            {
                row = new CharacterRow(c.Id, _host, ForgetCharacter);
                _characterRows.Add(c.Id, row);
                _characterList.Children.Add(row.Root);
            }
            row.Show(c, _host.Characters.Current?.Id == c.Id);
        }
    }

    private void ForgetCharacter(CharacterRecord c)
    {
        var name = c.Name ?? "this character";
        if (MessageBox.Show(this, $"Forget {name}?\n\nThe name and picture are deleted from this PC. Saved sessions stay, without the picture. " +
                                  "Seen again, it starts as a new character.", "MapleTracker", MessageBoxButton.OKCancel, MessageBoxImage.Question,
                MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        _host.ForgetCharacter(c.Id);
        RefreshCharacters();
    }

    private sealed class CharacterRow
    {
        private readonly string _id;
        private readonly SettingsHost _host;
        private readonly Image _picture = new() { Stretch = Stretch.Fill, VerticalAlignment = VerticalAlignment.Bottom };
        private readonly Border _frame;
        private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Palette.TextDim, Margin = new Thickness(0, 6, 0, 8) };
        private readonly TextBox _name = new() { Width = 180, MaxLength = 13, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBlock _job = new() { Margin = new Thickness(0, 6, 0, 0) };
        private readonly Button _again = new() { Content = "Take again", Margin = new Thickness(0, 0, 8, 0) };
        private string _shownName = "";
        private object? _shownImage;

        public CharacterRow(string id, SettingsHost host, Action<CharacterRecord> forget)
        {
            (_id, _host) = (id, host);
            RenderOptions.SetBitmapScalingMode(_picture, BitmapScalingMode.NearestNeighbor);
            _frame = new Border
            {
                Width = 120, Height = 120, Background = Palette.Input, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 16, 0),
                Child = _picture, VerticalAlignment = VerticalAlignment.Top,
            };
            _name.LostKeyboardFocus += (_, _) => SaveName();
            _name.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) SaveName();
                else if (e.Key == Key.Escape) _name.Text = _shownName;
                else return;
                e.Handled = true; // Enter is also the window's Save button
            };
            _again.ToolTip = "A new picture, in another pose than this one. The old one stays until the new one is taken.";
            _again.Click += (_, _) => host.RetakeCharacter(id);
            var remove = new Button { Content = "Forget", Style = Theme.Style("QuietButton") };
            remove.Click += (_, _) =>
            {
                if (host.Characters.Get(id) is { } c) forget(c);
            };

            var nameRow = new StackPanel();
            nameRow.Children.Add(new TextBlock { Text = "Name", Foreground = Palette.TextDim, Margin = new Thickness(0, 0, 0, 4) });
            nameRow.Children.Add(_name);
            nameRow.Children.Add(_job);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(_again);
            buttons.Children.Add(remove);
            var right = new StackPanel();
            right.Children.Add(nameRow);
            right.Children.Add(_status);
            right.Children.Add(buttons);
            var row = new DockPanel();
            DockPanel.SetDock(_frame, Dock.Left);
            row.Children.Add(_frame);
            row.Children.Add(right);
            Root = new Border { Child = row, BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 12, 0, 12) };
        }

        public Border Root { get; }

        public void Show(CharacterRecord c, bool playing)
        {
            if (!_name.IsKeyboardFocusWithin && (_name.Text == _shownName || _name.Text.Length == 0)) _name.Text = c.Name ?? "";
            _shownName = c.Name ?? "";
            // Read above the name in the status bar; shown once read the same twice.
            _job.Text = JobNames.NameOf(c.Job) is { } job ? $"Job: {job}" : "Job: not read yet";
            _job.Foreground = c.Job is null ? Palette.TextDim : Palette.Text;
            var image = _host.CharacterImage(c.Id);
            if (!ReferenceEquals(image, _shownImage))
            {
                _shownImage = image;
                _picture.Source = image;
                if (image is not null)
                {
                    // Whole pixels: twice its size when that fits, else as it is.
                    var scale = Math.Max(1, Math.Min(2, (int)Math.Min(110 / image.Width, 110 / image.Height)));
                    (_picture.Width, _picture.Height) = (image.Width * scale, image.Height * scale);
                }
            }
            _again.IsEnabled = c.PictureTaken is not null && !c.Retake;
            _status.Text = c.PictureTaken is null
                ? playing ? "No picture yet. Stand still for a moment in a few different places, with your name tag in view."
                : "No picture yet. It is taken while you play this character."
                : c.Retake ? (playing ? "Taking a new picture: stand still for a moment in a few different places." : "A new picture is taken next time you play it.")
                : $"Picture taken {c.PictureTaken.Value.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}." + (playing ? " Playing now." : "");
            if (c.Name is null) _status.Text += " The name couldn't be read: type it here if you want it on a session picture.";
        }

        private void SaveName()
        {
            if (_name.Text.Trim() == _shownName) return;
            _host.Characters.Rename(_id, _name.Text);
        }
    }
}
