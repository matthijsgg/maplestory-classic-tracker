using System;
using System.Collections.Generic;
using System.Linq;
using MapleTracker.Core.Settings;
using MapleTracker.Vision;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.App.Overlay;

/// <summary>
/// Owns the panels: places them relative to the game window (so they move with it), shows them only while
/// the game is in front (or while arranging), and fills them from session snapshots.
/// </summary>
internal sealed class OverlayManager
{
    public static (string Id, string Title)[] PanelDefs => StatsContent.Sections;

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Dictionary<string, PanelWindow> _panels = new();
    private EngineStatus? _status;
    private PixelRect? _gameRect;
    private bool _editMode;
    private bool _showPanels = true;

    public OverlayManager(AppSettings settings, Action save)
    {
        _settings = settings;
        _save = save;
        foreach (var (id, title) in PanelDefs)
        {
            var panel = new PanelWindow(id, title, settings.Overlay.FontSize, settings.Overlay.Opacity,
                settings.Overlay.HideFromCapture);
            panel.Moved += OnMoved;
            panel.SetRows([StatRow.Note("…")]);
            _panels[id] = panel;
        }
    }

    public bool EditMode => _editMode;

    /// <summary>False when the stats are shown only in the stats window.</summary>
    public bool ShowPanels
    {
        get => _showPanels;
        set
        {
            _showPanels = value;
            UpdateVisibility();
        }
    }

    public bool IsVisible(string id) => Layout(id).Visible;

    public void SetVisible(string id, bool visible)
    {
        Layout(id).Visible = visible;
        _save();
        UpdateVisibility();
    }

    public void SetEditMode(bool on)
    {
        _editMode = on;
        foreach (var p in _panels.Values) p.SetEditMode(on);
        if (!on) _save();
        UpdateVisibility();
    }

    public void OnStatus(EngineStatus status)
    {
        _status = status;
        if (status.Window is { } w && w.ClientOnScreen != _gameRect)
        {
            _gameRect = w.ClientOnScreen;
            PlaceAll();
        }
        UpdateVisibility();
    }

    public void Refresh(IReadOnlyList<StatsSection> sections)
    {
        foreach (var section in sections)
            if (_panels.TryGetValue(section.Id, out var panel)) panel.SetRows(section.Rows);
    }

    /// <summary>Text size and opacity changed in the settings.</summary>
    public void ApplyAppearance()
    {
        foreach (var p in _panels.Values) p.SetAppearance(_settings.Overlay.FontSize, _settings.Overlay.Opacity);
    }

    public void CloseAll()
    {
        foreach (var p in _panels.Values) p.Close();
    }

    private PanelLayout Layout(string id)
    {
        if (!_settings.Overlay.Panels.TryGetValue(id, out var layout))
        {
            // Default: a column on the right-hand side, below the quest helper / buff icons.
            // The Map panel starts hidden: without meowdb access it only shows the map name.
            var index = Array.FindIndex(PanelDefs, d => d.Id == id);
            var width = _gameRect?.Width ?? 1280;
            var height = _gameRect?.Height ?? 720;
            layout = new PanelLayout
            {
                OffsetX = Math.Max(0, width - 250),
                OffsetY = (int)(height * 0.22) + index * 112,
                Visible = id != "map",
            };
            // Only remember a default once the real game window size is known.
            if (_gameRect is not null) _settings.Overlay.Panels[id] = layout;
        }
        return layout;
    }

    private void PlaceAll()
    {
        var origin = _gameRect ?? new PixelRect(100, 100, 1280, 720);
        for (var i = 0; i < PanelDefs.Length; i++)
        {
            var id = PanelDefs[i].Id;
            var layout = Layout(id);
            _panels[id].MoveTo(origin.X + (int)layout.OffsetX, origin.Y + (int)layout.OffsetY);
        }
    }

    private void OnMoved(PanelWindow panel)
    {
        if (panel.ScreenPosition is not { } pos) return;
        var origin = _gameRect ?? new PixelRect(100, 100, 1280, 720);
        var layout = Layout(panel.Id);
        layout.OffsetX = pos.X - origin.X;
        layout.OffsetY = pos.Y - origin.Y;
    }

    private void UpdateVisibility()
    {
        var gameShown = _status is { Window: not null, State: EngineState.Reading or EngineState.Searching };
        for (var i = 0; i < PanelDefs.Length; i++)
        {
            var (id, _) = PanelDefs[i];
            var panel = _panels[id];
            var show = _showPanels && Layout(id).Visible && (_editMode || gameShown);
            if (show && !panel.IsVisible)
            {
                panel.Show();
                PlaceAll();
            }
            else if (!show && panel.IsVisible)
            {
                panel.Hide();
            }
        }
    }
}
