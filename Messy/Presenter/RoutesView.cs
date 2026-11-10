using Godot;
#if LOUM_NAMES
using Loum.Presentation;
using Messy.Game;
#endif

namespace Messy.Presenter;

/// <summary>
/// The routes' debug view (#111), dev builds only: the selected unit's route, a line from where it stands through
/// its waypoints to its goal, its next waypoint ringed and its goal crossed; F1 shows every walker's too, fainter.
/// Each route is asked of the session (<c>SimSession.Route</c>, absent from a release build, where this view draws
/// nothing) after the frame's steps, never during one, and again only for a unit that moved in them; asking changes
/// nothing in the sim.
/// </summary>
public sealed partial class RoutesView : Node2D
{
    /// <summary>The host whose session it asks.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The units view: the selected unit, where each unit is drawn, and a tile's side.</summary>
    [Export]
    public NodePath Units { get; set; } = new("../Units");

    /// <summary>Whether every walker's route shows, not only the selected unit's: F1 toggles it.</summary>
    public bool All { get; set; }

#if LOUM_NAMES
    private static readonly Color Selected = new(1, 0.9f, 0.3f);
    private static readonly Color Other = new(1, 1, 1, 0.45f);
    private MessySimHost? _host;
    private UnitsView? _units;
    private List<Position>[] _routes = []; // by slot: each unit's route as last asked, empty for one not shown
    private SimTime _asked; // the snapshot's time when the routes were asked
    private int _askedFor = -2; // the selection they were asked for, -1 for none: -2 asks at the first frame
    private bool _askedAll; // whether every unit's was

    /// <inheritdoc/>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        _units = GetNode<UnitsView>(Units);
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (_host is not { Running: true })
            return;
        var snapshot = _host.Session.Snapshot;
        var selected = _units!.Selected; // !: set in _Ready, which ran
        if (selected != _askedFor || All != _askedAll || _routes.Length < snapshot.Count)
            Ask(snapshot, selected);
        else if (snapshot.Time != _asked)
            AskMoved(snapshot, selected);
        QueueRedraw();
    }

    // Each route shown asked again, after the frame's steps: what's shown changed.
    private void Ask(Snapshot snapshot, int selected)
    {
        Grow(snapshot.Count);
        for (var slot = 0; slot < snapshot.Count; slot++)
            AskFor(snapshot, slot, selected);
        (_asked, _askedFor, _askedAll) = (snapshot.Time, selected, All);
    }

    // After ticks, only the routes of the units that moved in them asked again: a unit standing keeps its route, none,
    // so F1 costs searches for the walkers alone, a few each, once a tick. One that just stopped moved, and loses it.
    private void AskMoved(Snapshot snapshot, int selected)
    {
        foreach (var slot in _host!.Positions.Changed) // !: called once running
        {
            if (slot < _routes.Length)
                AskFor(snapshot, slot, selected);
        }
        _asked = snapshot.Time;
    }

    // The route of the unit in `slot`, if it's shown: a unit gone or still has none, and nothing is drawn.
    private void AskFor(Snapshot snapshot, int slot, int selected)
    {
        var route = _routes[slot];
        route.Clear();
        if ((All || slot == selected) && _host!.Positions.Has(slot)) // !: called once running
            _ = _host.Session.Route(snapshot.IdOf(slot), route);
    }

    // A route list for each slot up to `count`.
    private void Grow(int count)
    {
        if (_routes.Length < count)
        {
            var grown = new List<Position>[count];
            _routes.CopyTo(grown, 0);
            for (var slot = _routes.Length; slot < grown.Length; slot++)
                grown[slot] = [];
            _routes = grown;
        }
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        if (_host is not { Running: true } || _units is null)
            return;
        var selected = _units.Selected;
        for (var slot = 0; slot < _routes.Length; slot++)
        {
            if (slot != selected)
                DrawRoute(slot, Other, 1);
        }
        if (selected >= 0)
            DrawRoute(selected, Selected, 2); // over the others
    }

    // One unit's route: a line from where it's drawn through each waypoint, the next ringed, the goal crossed.
    private void DrawRoute(int slot, Color color, float width)
    {
        if (slot >= _routes.Length || _routes[slot].Count == 0 || !_host!.Positions.Has(slot)) // !: drawn once running
            return;
        var route = _routes[slot];
        var tile = _units!.TileSize; // !: as above
        var from = _units.At(slot, _host.Alpha);
        foreach (var waypoint in route)
        {
            var to = Pixels(waypoint, tile);
            DrawLine(from, to, color, width, antialiased: true);
            from = to;
        }
        DrawArc(Pixels(route[0], tile), tile * 0.25f, 0, Mathf.Tau, 16, color, width, antialiased: true);
        var goal = Pixels(route[^1], tile);
        var arm = tile * 0.2f;
        DrawLine(goal - new Vector2(arm, arm), goal + new Vector2(arm, arm), color, width, antialiased: true);
        DrawLine(goal - new Vector2(arm, -arm), goal + new Vector2(arm, -arm), color, width, antialiased: true);
    }

    private static Vector2 Pixels(Position point, float tile) =>
        new Vector2(Space.Tiles(point.X), Space.Tiles(point.Y)) * tile;

    /// <inheritdoc/>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.F1 })
            return;
        All = !All;
        GetViewport().SetInputAsHandled();
    }
#endif
}
