using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using MapleTracker.Core.Layout;
using MapleTracker.Core.Settings;
using MapleTracker.Vision;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.App.Overlay;

/// <summary>
/// Owns the panels: places them relative to the game window (so they move with it), shows them only while
/// the game is in front (or while arranging), and fills them from session snapshots. Panels snap while they
/// are dragged and never overlap a panel above them; see <see cref="PanelArranger"/>.
/// <para>The HUD (<see cref="OverlaySettings.Hud"/>, the default) is one card instead: EXP/h, profit and drops
/// (<see cref="HudView"/>). Compact mode folds it to one line; folded near the right edge, it keeps its right edge.</para>
/// <para>Compact mode shows each panel as one line, or all of them in one strip panel. Compact panels keep their
/// own positions (<see cref="OverlaySettings.CompactPanels"/>), since their sizes differ; the first time, they start
/// from the full positions. Which sections are shown is the same choice in both modes.</para>
/// </summary>
internal sealed class OverlayManager
{
    public static (string Id, string Title)[] PanelDefs => StatsContent.Sections;

    /// <summary>The compact strip: every section's line in one panel.</summary>
    public const string StripId = "strip";

    /// <summary>The HUD card.</summary>
    public const string HudId = "hud";

    // Snapping, in screen-independent units (scaled to pixels for the panels' screen).
    private const double GridDip = 8, GapDip = 8, SnapDip = 12;

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Dictionary<string, PanelWindow> _panels = new();
    private readonly DropHover _dropHover;
    private readonly HudView _hud = new();
    private EngineStatus? _status;
    private PixelRect? _gameRect;
    private bool _editMode;
    private bool _showPanels = true;
    private bool _hidden;

    // Sections with nothing to show (no timer used): their full panels are hidden, so they cover no game.
    private HashSet<string> _empty = new();

    // The panel being dragged, the panels hanging under it (they move along), and where it would land.
    private string? _dragging;
    private HashSet<string> _dragGroup = new();
    private PanelBox _dragBox;
    private string? _dragBelow;

    public OverlayManager(AppSettings settings, Action save)
    {
        _settings = settings;
        _save = save;
        foreach (var (id, title) in PanelDefs.Append((StripId, "MapleTracker")).Append((HudId, "MapleTracker")))
        {
            var panel = new PanelWindow(id, title, settings.Overlay.FontSize, settings.Overlay.Opacity,
                settings.Overlay.HideFromCapture);
            panel.DragStarted += OnDragStarted;
            panel.DragTo = OnDrag;
            panel.Dropped += OnDropped;
            panel.SizeChanged += (_, _) => Arrange(); // a panel grew or shrank: the ones below make room or close up
            panel.SetRows([StatRow.Note("…")]);
            panel.SetSegments([(Palette.Accent, "…")]);
            _panels[id] = panel;
        }
        _hud.SetFontSize(settings.Overlay.FontSize);
        _panels[HudId].SetBody(_hud);
        // Item names and values on hover, over the HUD's drops or the full Drops panel's grid (folded and compact show no items).
        _dropHover = new DropHover(() => _panels[Hud ? HudId : "drops"], () => !_editMode && !Compact && IsVisible("drops"),
            settings.Overlay.FontSize, settings.Overlay.HideFromCapture);
        ApplyMode();
    }

    public bool EditMode => _editMode;

    private bool Hud => _settings.Overlay.Hud;
    private bool Compact => _settings.Overlay.Compact;
    private bool Strip => !Hud && Compact && _settings.Overlay.CompactStrip;

    /// <summary>The HUD folded to one line: compact, except while arranging (placed by its full size).</summary>
    private bool HudFolded => Compact && !_editMode;

    /// <summary>The panels of the current mode: the HUD, the sections, or only the strip.</summary>
    private IEnumerable<string> ActiveIds => Hud ? [HudId] : Strip ? [StripId] : PanelDefs.Select(d => d.Id);

    /// <summary>False when the stats are shown only in the stats window.</summary>
    public bool ShowPanels
    {
        get => _showPanels;
        set
        {
            _showPanels = value;
            UpdateVisibility();
            Arrange();
        }
    }

    /// <summary>Hidden with the show/hide hotkey, until it is pressed again (not saved).</summary>
    public bool Hidden
    {
        get => _hidden;
        set
        {
            _hidden = value;
            UpdateVisibility();
        }
    }

    /// <summary>Whether a section is shown: one choice for full and compact panels and the stats window.</summary>
    public bool IsVisible(string id) => FullLayout(id).Visible;

    public void SetVisible(string id, bool visible)
    {
        FullLayout(id).Visible = visible;
        _save();
        UpdateVisibility();
        Arrange();
    }

    public void SetEditMode(bool on)
    {
        _editMode = on;
        foreach (var p in _panels.Values) p.SetEditMode(on);
        _hud.SetFolded(HudFolded);
        if (!on) _save();
        UpdateVisibility();
        Arrange(); // empty panels show while arranging, and close up after
    }

    /// <summary>Compact mode or the strip was switched in the settings.</summary>
    public void ApplyMode()
    {
        if (!Hud && Compact && _settings.Overlay.CompactPanels is null)
        {
            // The first time: start from where the full panels are.
            _settings.Overlay.CompactPanels = _settings.Overlay.Panels.ToDictionary(p => p.Key, p => new PanelLayout
            {
                Visible = p.Value.Visible, OffsetX = p.Value.OffsetX, OffsetY = p.Value.OffsetY, Below = p.Value.Below,
            });
        }
        foreach (var (id, p) in _panels)
            if (id != HudId) p.SetCompact(Compact);
        _hud.SetFolded(HudFolded);
        UpdateVisibility();
        Arrange();
    }

    public void OnStatus(EngineStatus status)
    {
        _status = status;
        if (status.Window is { } w && w.ClientOnScreen != _gameRect)
        {
            _gameRect = w.ClientOnScreen;
            Arrange();
        }
        UpdateVisibility();
    }

    /// <param name="compactLines">Each section's compact line, by id (<see cref="StatsContent.CompactLines"/>).</param>
    /// <param name="hud">What the HUD shows (<see cref="StatsContent.Hud"/>).</param>
    public void Refresh(IReadOnlyList<StatsSection> sections, IReadOnlyDictionary<string, string> compactLines, HudModel hud)
    {
        if (Hud)
        {
            _hud.Show(hud, HudParts);
            return;
        }
        var empty = sections.Where(x => x.Empty).Select(x => x.Id).ToHashSet();
        if (!empty.SetEquals(_empty))
        {
            _empty = empty;
            UpdateVisibility();
            Arrange();
        }
        if (!Compact)
        {
            foreach (var section in sections)
                if (_panels.TryGetValue(section.Id, out var panel)) panel.SetRows(section.Rows);
            return;
        }
        var segments = new List<(Brush, string)>();
        foreach (var (id, _) in PanelDefs)
        {
            if (!compactLines.TryGetValue(id, out var line)) continue;
            var segment = ((Brush)Palette.SectionAccent(id), line);
            _panels[id].SetSegments([segment]);
            if (IsVisible(id) && !_empty.Contains(id)) segments.Add(segment);
        }
        _panels[StripId].SetSegments(segments.Count > 0 ? segments : [(Palette.Accent, "no sections shown")]);
    }

    /// <summary>The HUD's parts follow the sections chosen for the stats window.</summary>
    private HudParts HudParts => new(IsVisible("exp"), IsVisible("profit"), IsVisible("mesos"), IsVisible("drops"),
        _settings.Overlay.HudDropIcons);

    /// <summary>A goal was reached: the shown panels flash once.</summary>
    public void Flash()
    {
        foreach (var p in _panels.Values)
            if (p.IsVisible) p.Flash();
    }

    /// <summary>Text size and opacity changed in the settings.</summary>
    public void ApplyAppearance()
    {
        foreach (var p in _panels.Values) p.SetAppearance(_settings.Overlay.FontSize, _settings.Overlay.Opacity);
        _hud.SetFontSize(_settings.Overlay.FontSize);
        _dropHover.SetFontSize(_settings.Overlay.FontSize);
    }

    public void CloseAll()
    {
        foreach (var p in _panels.Values) p.Close();
        _dropHover.Close();
    }

    /// <summary>The full panels' layout, which also holds whether a section is shown.</summary>
    private PanelLayout FullLayout(string id) => LayoutIn(_settings.Overlay.Panels, id);

    /// <summary>Where a panel goes in the current mode.</summary>
    private PanelLayout Layout(string id) =>
        id == HudId ? LayoutIn(_settings.Overlay.Panels, id)
        : Compact && _settings.Overlay.CompactPanels is { } compact ? LayoutIn(compact, id) : FullLayout(id);

    private PanelLayout LayoutIn(Dictionary<string, PanelLayout> layouts, string id)
    {
        if (!layouts.TryGetValue(id, out var layout))
        {
            // Default: one column on the right-hand side, below the quest helper / buff icons, each panel hanging
            // under the one before it. The Map panel starts hidden: it only shows the map name and its monsters.
            // The strip goes where the first panel would.
            // The HUD: on the right, below the quest helper, clear of the pickup log.
            var index = id is StripId or HudId ? 0 : Array.FindIndex(PanelDefs, d => d.Id == id);
            var width = _gameRect?.Width ?? 1280;
            var height = _gameRect?.Height ?? 720;
            layout = id == HudId
                ? new PanelLayout { OffsetX = Math.Max(0, width - Px(_hud.FullWidth + 40)), OffsetY = (int)(height * 0.22) }
                : index <= 0
                ? new PanelLayout { OffsetX = Math.Max(0, width - (id == StripId ? 620 : 250)), OffsetY = (int)(height * 0.22) }
                : new PanelLayout { Below = PanelDefs[index - 1].Id };
            layout.Visible = id != "map";
            // Only remember a default once the real game window size is known.
            if (_gameRect is not null) layouts[id] = layout;
        }
        return layout;
    }

    private PixelRect Origin => _gameRect ?? new PixelRect(100, 100, 1280, 720);

    private int Px(double dip) => (int)Math.Round(dip * _panels[PanelDefs[0].Id].PixelsPerDip);

    /// <summary>
    /// Puts every panel of the current mode in its place. While a panel is dragged, only the panels hanging under
    /// it move (with it); the others stay put until it is dropped.
    /// </summary>
    private void Arrange()
    {
        var origin = Origin;
        var slots = ActiveIds.Select(id =>
        {
            var layout = Layout(id);
            var shown = Shows(id);
            if (id == _dragging) layout = new PanelLayout { OffsetX = _dragBox.X, OffsetY = _dragBox.Y, Visible = layout.Visible };
            var (w, h) = _panels[id].PixelSize;
            return new PanelSlot(id, shown, w, h, layout);
        }).ToList();
        foreach (var (id, box) in PanelArranger.Arrange(slots, Px(GapDip), flow: _dragging is null))
            if (_dragging is null || (id != _dragging && _dragGroup.Contains(id)))
                _panels[id].MoveTo(origin.X + (id == HudId ? HudX(box) : box.X), origin.Y + box.Y);
    }

    /// <summary>
    /// The HUD is placed by its unfolded size. Folded on the right half of the game, it keeps its right edge, so it
    /// doesn't stick out past the edge or jump away from where the card was.
    /// </summary>
    private int HudX(PanelBox box)
    {
        if (!_hud.Folded || _hud.ActualWidth <= 0) return box.X;
        var full = box.Width - Px(_hud.ActualWidth) + Px(_hud.FullWidth);
        return box.X + full / 2 > Origin.Width / 2 ? box.X + full - box.Width : box.X;
    }

    private void OnDragStarted(PanelWindow panel)
    {
        _dragging = panel.Id;
        _dragGroup = PanelArranger.WithHangers(panel.Id, ActiveIds.Select(id => (id, Layout(id).Below)));
        _dragBelow = null;
        if (panel.ScreenBounds is { } b) _dragBox = b with { X = b.X - Origin.X, Y = b.Y - Origin.Y };
    }

    /// <summary>Snap the dragged panel to nearby panels, the game window's edges or the grid (not while Alt is held).</summary>
    private (int X, int Y) OnDrag(PanelWindow panel, int x, int y, bool free)
    {
        var origin = Origin;
        var (w, h) = panel.PixelSize;
        var box = new PanelBox(x - origin.X, y - origin.Y, w, h);
        _dragBelow = null;
        if (!free)
        {
            var others = new List<(string Id, PanelBox Box)>();
            foreach (var p in _panels.Values)
                if (p.IsVisible && !_dragGroup.Contains(p.Id) && p.ScreenBounds is { } b)
                    others.Add((p.Id, b with { X = b.X - origin.X, Y = b.Y - origin.Y }));
            var snap = PanelArranger.Snap(box, others, new PanelBox(0, 0, origin.Width, origin.Height),
                Px(GridDip), Px(GapDip), Px(SnapDip));
            box = box with { X = snap.X, Y = snap.Y };
            _dragBelow = snap.Below;
        }
        _dragBox = box;
        Arrange(); // the panels hanging under it come along
        return (origin.X + box.X, origin.Y + box.Y);
    }

    /// <summary>Remember where it landed: under the panel it snapped below, or at its place in the game window.</summary>
    private void OnDropped(PanelWindow panel)
    {
        var layout = Layout(panel.Id);
        var origin = Origin;
        if (_dragBelow is { } parent && _panels[parent].ScreenBounds is { } above)
        {
            layout.Below = parent;
            layout.OffsetX = _dragBox.X - (above.X - origin.X);
        }
        else
        {
            layout.Below = null;
            layout.OffsetX = _dragBox.X;
        }
        layout.OffsetY = _dragBox.Y;
        _dragging = null;
        _dragGroup = new();
        Arrange();
    }

    /// <summary>Whether a panel of the current mode is shown at all (not hidden, and not empty unless arranging).</summary>
    private bool Shows(string id) =>
        _showPanels && id switch
        {
            StripId => true,
            HudId => _editMode || HudParts is { Exp: true } or { Profit: true } or { Mesos: true } or { Drops: true },
            _ => IsVisible(id) && (_editMode || !_empty.Contains(id)),
        };

    private void UpdateVisibility()
    {
        var gameShown = _status is { Window: not null, State: EngineState.Reading or EngineState.Searching };
        var active = ActiveIds.ToHashSet();
        foreach (var (id, panel) in _panels)
        {
            var show = active.Contains(id) && Shows(id) && (_editMode || (gameShown && !_hidden));
            if (show && !panel.IsVisible)
            {
                panel.Show();
                Arrange();
            }
            else if (!show && panel.IsVisible)
            {
                panel.Hide();
            }
        }
    }
}
