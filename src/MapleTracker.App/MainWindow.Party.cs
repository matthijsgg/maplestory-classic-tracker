using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MapleTracker.Core.Party;
using MapleTracker.Vision.Readers;

namespace MapleTracker.App;

/// <summary>
/// The Party tab: who was seen in the party panel, their names and levels, and the questions about them. Changes are saved at
/// once (party-members.json), like goals. The tab is only there once somebody was seen, so a solo player never meets it.
/// <para>
/// The roster changes on the engine's thread; everything here runs on the window's, once a second and after a change made here,
/// from the copies the roster gives. A box being typed in is left alone, and rows don't move meanwhile.
/// </para>
/// </summary>
internal sealed partial class SettingsWindow
{
    private const string PartyTab = "Party";

    private readonly TabItem _partyTab = new() { Header = PartyTab, Visibility = Visibility.Collapsed };
    private readonly StackPanel _partyList = new();
    private readonly TextBlock _partyUnread = Hint("");
    private readonly Dictionary<string, PartyPersonRow> _partyRows = new();
    private bool _partyRefreshing;

    private UIElement PartyPage()
    {
        var forget = new Button { Content = "Forget all", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        forget.Click += (_, _) => ForgetParty();
        var people = Card("Members", "With everyone's level, MapleTracker works out your part of the damage and what the party gave you. " +
                                     "Levels are checked against the kills; you are asked when one doesn't fit.",
            _partyUnread, _partyList, forget);
        return Page("Party", (string?)null,
            Hint("Names, levels and pictures of names stay on this PC, in party-members.json."), people);
    }

    /// <summary>Whether there is anything to do with a party: only then the tab and the setting show.</summary>
    private void ShowPartyControls()
    {
        var any = _host.Party.Members.Count > 0 || _host.Session().InParty;
        _partyTab.Visibility = any || _partyTab.IsSelected ? Visibility.Visible : Visibility.Collapsed;
        _partyLine.Visibility = any || !_settings.Overlay.PartyLine ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshParty()
    {
        // Taking a row away moves the focus out of its boxes, which saves them and would come back here.
        if (_partyRefreshing) return;
        _partyRefreshing = true;
        try
        {
            var panel = _host.Session().InParty ? _host.Party.InPanel : [];
            var people = PartyPeople.List(_host.Party.Members, panel);
            var unread = panel.Count(p => p.Id is null);
            _partyUnread.Text = people.Count == 0 && unread == 0 ? "Nobody seen in a party yet."
                : unread > 0 ? $"{unread} more in your party: the name{(unread == 1 ? "" : "s")} can't be read yet." : "";
            _partyUnread.Visibility = _partyUnread.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var id in _partyRows.Keys.Except(people.Select(p => p.Member.Id)).ToList())
            {
                _partyList.Children.Remove(_partyRows[id].Root);
                _partyRows.Remove(id);
            }
            foreach (var p in people)
                if (!_partyRows.ContainsKey(p.Member.Id))
                {
                    var row = new PartyPersonRow(p.Member.Id, _host.Party, RefreshParty, MergePeople, ForgetPerson);
                    _partyRows.Add(p.Member.Id, row);
                    _partyList.Children.Add(row.Root);
                }
            // Not under the player's hands: a moved box loses the focus, and a moved button isn't where it was clicked.
            if (!_partyRows.Values.Any(r => r.InUse) && Mouse.LeftButton == MouseButtonState.Released)
                for (var i = 0; i < people.Count; i++)
                {
                    var root = _partyRows[people[i].Member.Id].Root;
                    if (_partyList.Children[i] == root) continue;
                    _partyList.Children.Remove(root);
                    _partyList.Children.Insert(i, root);
                }
            foreach (var p in people) _partyRows[p.Member.Id].Show(p, PartyPeople.CanBe(p, people));
        }
        finally
        {
            _partyRefreshing = false;
        }
    }

    private void MergePeople(PartyPerson one, PartyPerson other)
    {
        var (keep, drop) = PartyPeople.ToMerge(one.Member, other.Member);
        var (kept, gone) = keep.Id == one.Member.Id ? (one, other) : (other, one);
        if (Ask($"Are {one.Title} and {other.Title} the same person?\n\nThey become one, with the name and level of {kept.Title}. " +
                $"Those of {gone.Title} are lost."))
            _host.Party.Merge(keep.Id, drop.Id);
        RefreshParty();
    }

    private void ForgetPerson(PartyPerson p)
    {
        if (Ask($"Forget {p.Title}?\n\nThe name, level and picture are deleted. In the party again, they start as somebody new."))
            _host.Party.Forget(p.Member.Id);
        RefreshParty();
    }

    private void ForgetParty()
    {
        if (!Ask("Forget everyone?\n\nAll names, levels and pictures are deleted from this PC. Those in your party now start as somebody new. " +
                 "Your sessions stay: nobody is named in them.")) return;
        try
        {
            _host.Party.ForgetAll(PartyRoster.DefaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "party-members.json couldn't be deleted. Try again, or delete it in the data folder.", "MapleTracker",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        RefreshParty();
    }

    private bool Ask(string question) =>
        MessageBox.Show(this, question, "MapleTracker", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    /// <summary>One person on the Party tab. Kept while they are known, so that a box keeps its text and the focus.</summary>
    private sealed class PartyPersonRow
    {
        private readonly string _id;
        private readonly PartyRoster _roster;
        private readonly Action _changed;
        private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, FontSize = 14.5, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _where = new() { Foreground = Palette.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        private readonly Image _picture = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 6), Stretch = Stretch.Fill };
        private readonly SavingBox _name;
        private readonly SavingBox _level;
        private readonly StackPanel _levelField;
        private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6) };
        private readonly WrapPanel _answers = new() { Margin = new Thickness(0, 0, 0, 2) };
        private readonly CheckBox _you = new() { Content = "This is me", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 6) };
        private readonly ComboBox _same = new() { MinWidth = 190, MaxWidth = 280, Margin = new Thickness(0, 0, 10, 6), VerticalAlignment = VerticalAlignment.Center };
        private PartyPerson? _shown;
        private IReadOnlyList<PartyPerson> _others = [];
        private string _answersKey = "", _sameKey = "\0", _pictureKey = "";
        private bool _filling;

        public PartyPersonRow(string id, PartyRoster roster, Action changed, Action<PartyPerson, PartyPerson> merge, Action<PartyPerson> forget)
        {
            (_id, _roster, _changed) = (id, roster, changed);
            _name = new SavingBox(180, 30, null, text =>
            {
                roster.Rename(id, text.Length == 0 ? null : text);
                changed();
            });
            _level = new SavingBox(64, 3, text => ParseLevel(text).Valid ? null : "1 to 250", text =>
            {
                roster.SetLevel(id, ParseLevel(text).Level);
                changed();
            });
            _you.Click += (_, _) =>
            {
                roster.SetYou(id, _you.IsChecked == true);
                changed();
            };
            _same.SelectionChanged += (_, _) =>
            {
                if (_filling || _same.SelectedIndex <= 0 || _shown is not { } me) return;
                var other = _others[_same.SelectedIndex - 1];
                _same.SelectedIndex = 0;
                // After the list has closed: a question on top of an open list would keep the mouse.
                _same.Dispatcher.InvokeAsync(() => merge(me, other));
            };
            var remove = new Button { Content = "Forget", Style = Theme.Style("QuietButton"), Margin = new Thickness(0, 0, 0, 6) };
            remove.Click += (_, _) =>
            {
                if (_shown is { } me) forget(me);
            };

            var head = new DockPanel();
            DockPanel.SetDock(_where, Dock.Right);
            head.Children.Add(_where);
            head.Children.Add(_title);
            RenderOptions.SetBitmapScalingMode(_picture, BitmapScalingMode.NearestNeighbor);
            _levelField = Labelled("Level", _level.Root);
            var fields = new WrapPanel();
            fields.Children.Add(Labelled("Name", _name.Root));
            fields.Children.Add(_levelField);
            var actions = new WrapPanel();
            actions.Children.Add(_you);
            actions.Children.Add(_same);
            actions.Children.Add(remove);
            var stack = new StackPanel();
            foreach (var part in new UIElement[] { head, _picture, fields, _answers, actions }) stack.Children.Add(part);
            Root = new Border
            {
                Child = stack, BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 12, 0, 6),
            };
        }

        public Border Root { get; }

        /// <summary>A box is being typed in, or the list of people is open.</summary>
        public bool InUse => _name.InUse || _level.InUse || _same.IsDropDownOpen;

        public void Show(PartyPerson p, IReadOnlyList<PartyPerson> others)
        {
            _shown = p;
            _title.Text = p.Title;
            _where.Text = p.Here ? "in your party" : p.InParty ? "in your party · on another map" : "";
            _name.Show(p.Member.Name ?? "");
            _level.Show(p.Member.TypedLevel?.ToString() ?? "");
            _levelField.Visibility = p.Member.You ? Visibility.Collapsed : Visibility.Visible;
            _you.IsChecked = p.Member.You;
            ShowPicture(p.Member.Fingerprints.FirstOrDefault() ?? "");
            ShowAnswers(p);
            ShowOthers(others);
        }

        private void ShowAnswers(PartyPerson p)
        {
            var key = $"{p.LevelNote}|{p.Asks}|{string.Join("|", p.Answers.Select(a => a.Text))}";
            if (key == _answersKey) return; // a button that is being pressed stays the same one
            _answersKey = key;
            _answers.Children.Clear();
            _note.Text = p.LevelNote;
            _note.Foreground = p.Asks ? Palette.Warn : Palette.TextDim;
            if (p.LevelNote.Length > 0) _answers.Children.Add(_note);
            foreach (var answer in p.Answers)
            {
                var button = new Button { Content = answer.Text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6) };
                button.Click += (_, _) =>
                {
                    _roster.SetLevel(_id, answer.Level);
                    _changed();
                };
                _answers.Children.Add(button);
            }
        }

        private void ShowOthers(IReadOnlyList<PartyPerson> others)
        {
            if (_same.IsDropDownOpen) return;
            var key = string.Join("\n", others.Select(o => o.Member.Id + o.Title));
            _others = others;
            if (key == _sameKey) return;
            _sameKey = key;
            _filling = true;
            _same.Items.Clear();
            _same.Items.Add("Same person as…");
            foreach (var o in others) _same.Items.Add(o.Title);
            _same.SelectedIndex = 0;
            _same.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _filling = false;
        }

        /// <summary>The name's letters as they were on the screen, to see who is meant.</summary>
        private void ShowPicture(string fingerprint)
        {
            if (fingerprint == _pictureKey) return;
            _pictureKey = fingerprint;
            var rows = PartyNameReader.Draw(fingerprint);
            _picture.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (rows.Count == 0) return;
            var (w, h) = (rows[0].Length, rows.Count);
            var pixels = new byte[w * h * 4];
            var ink = Palette.Text.Color;
            for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                if (rows[y][x] == '#') (pixels[(y * w + x) * 4], pixels[(y * w + x) * 4 + 1], pixels[(y * w + x) * 4 + 2], pixels[(y * w + x) * 4 + 3]) = (ink.B, ink.G, ink.R, 255);
            var picture = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
            picture.Freeze();
            _picture.Source = picture;
            var scale = w <= 200 ? 2 : 1;
            (_picture.Width, _picture.Height) = (w * scale, h * scale);
        }

        private static StackPanel Labelled(string label, UIElement input)
        {
            var stack = new StackPanel { Margin = new Thickness(0, 4, 18, 8) };
            stack.Children.Add(new TextBlock { Text = label, Foreground = Palette.TextDim, Margin = new Thickness(0, 0, 0, 4) });
            stack.Children.Add(input);
            return stack;
        }
    }

    /// <summary>
    /// A text box that saves by itself: on Enter and when the focus leaves it; Escape puts back what was there. What the player is typing,
    /// or typed and isn't valid, is not overwritten.
    /// </summary>
    private sealed class SavingBox
    {
        private readonly TextBox _box;
        private readonly TextBlock _error = new() { Foreground = Palette.Bad, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        private readonly Func<string, string?> _check;
        private readonly Action<string> _save;
        private string _shown = "";

        public SavingBox(double width, int maxLength, Func<string, string?>? check, Action<string> save)
        {
            (_check, _save) = (check ?? (_ => null), save);
            _box = new TextBox { Width = width, MaxLength = maxLength };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(_box);
            row.Children.Add(_error);
            Root = row;
            _box.LostKeyboardFocus += (_, _) => Commit();
            _box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) Commit();
                else if (e.Key == Key.Escape && _box.Text != _shown) Put(_shown);
                else return;
                e.Handled = true; // Enter is also the window's Save button
            };
        }

        public UIElement Root { get; }

        public bool InUse => _box.IsKeyboardFocusWithin;

        public void Show(string text)
        {
            var untouched = _box.Text == _shown;
            _shown = text;
            if (untouched || !InUse && _error.Visibility != Visibility.Visible) Put(text);
        }

        private void Put(string text)
        {
            _error.Visibility = Visibility.Collapsed;
            if (_box.Text == text) return;
            _box.Text = text;
            _box.CaretIndex = text.Length;
        }

        private void Commit()
        {
            var text = _box.Text.Trim();
            if (text == _shown)
            {
                Put(_shown);
                return;
            }
            if (_check(text) is { } error)
            {
                _error.Text = error;
                _error.Visibility = Visibility.Visible;
                return;
            }
            _error.Visibility = Visibility.Collapsed;
            _shown = _box.Text = text;
            _save(text);
        }
    }
}
