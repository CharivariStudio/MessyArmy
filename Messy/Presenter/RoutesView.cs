using Godot;
#if LOUM_NAMES
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Game;
#endif

namespace Messy.Presenter;

/// <summary>
/// The routes' debug view (#111), dev builds only: the selected unit's route, a line from where it stands through
/// its waypoints to its goal, each point projected (#116), its next waypoint ringed and its goal crossed; F1 shows
/// every walker's too, fainter. Each route is asked of the session (<c>SimSession.Route</c>, absent from a release
/// build, where this view draws nothing) after the frame's steps, never during one, and again only for a unit that
/// moved in them; asking changes nothing in the sim.
/// </summary>
public sealed partial class RoutesView : Node2D
{
    /// <summary>The host whose session it asks.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The units view: the selected unit, where each unit is drawn, and the map's projection.</summary>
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
    private int _askedFor = -2; // the selection they were asked for, -1 for none: -2 asks at the first frame
    private bool _askedAll; // whether every unit's was
    private long _edits; // the map's edits when they were

    /// <summary>
    /// The routes the last draw drew, and the waypoints they go through, for the smoke run, which sees no screen.
    /// </summary>
    internal (int Routes, int Waypoints) Drawn { get; private set; }

    /// <inheritdoc/>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        _units = GetNode<UnitsView>(Units);
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (_host is not { Running: true } || _units is not { Shown: true })
            return;
        var snapshot = _host.Session.Snapshot;
        var selected = _units.Selected;
        // Every route again when what's shown changed, or the map did (decision 432): a unit waiting keeps no route
        // of the map as it was.
        if (selected != _askedFor || All != _askedAll || _routes.Length < snapshot.Count || _host.Map.Edits != _edits)
        {
            _edits = _host.Map.Edits;
            Ask(snapshot, selected);
        }
        else
        {
            AskMoved(snapshot, selected);
        }
        QueueRedraw();
    }

    // Each route shown asked again, after the frame's steps: what's shown changed.
    private void Ask(Snapshot snapshot, int selected)
    {
        Grow(snapshot.Count);
        for (var slot = 0; slot < snapshot.Count; slot++)
            AskFor(snapshot, slot, selected);
        (_askedFor, _askedAll) = (selected, All);
    }

    // Only the routes of the units that moved in the frame's ticks asked again, none in a frame with no tick (its
    // change lists are empty then): a unit standing keeps its route, none, so F1 costs searches for the walkers alone,
    // a few each, once a tick. One that just stopped moved, and loses it.
    private void AskMoved(Snapshot snapshot, int selected)
    {
        foreach (var slot in _host!.Positions.Changed) // !: called once running
        {
            if (slot < _routes.Length)
                AskFor(snapshot, slot, selected);
        }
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
        Drawn = default;
        if (_host is not { Running: true } || _units is not { Shown: true })
            return;
        var selected = _units.Selected;
        for (var slot = 0; slot < _routes.Length; slot++)
        {
            if (slot != selected)
                DrawRoute(slot, Other, -1); // a hairline at any zoom
        }
        // Two screen pixels wide at any zoom, redrawn each frame: the map's pixels a screen pixel holds.
        if (selected >= 0)
            DrawRoute(selected, Selected, 2 / GetGlobalTransformWithCanvas().X.Length()); // over the others
    }

    // One unit's route: a line from where it's drawn through each waypoint, the next ringed, the goal crossed.
    private void DrawRoute(int slot, Color color, float width)
    {
        if (slot >= _routes.Length || _routes[slot].Count == 0 || !_host!.Positions.Has(slot)) // !: drawn once running
            return;
        var route = _routes[slot];
        Drawn = (Drawn.Routes + 1, Drawn.Waypoints + route.Count);
        var projection = _units!.Projection; // !: as above
        var from = _units.At(slot, _host.Alpha);
        var smooth = width > 0; // Godot antialiases no hairline
        foreach (var waypoint in route)
        {
            var to = Pixels(projection, waypoint);
            DrawLine(from, to, color, width, smooth);
            from = to;
        }
        var tile = projection.TileHeight;
        DrawArc(Pixels(projection, route[0]), tile * 0.25f, 0, Mathf.Tau, 16, color, width, smooth);
        var goal = Pixels(projection, route[^1]);
        var arm = tile * 0.2f;
        DrawLine(goal - new Vector2(arm, arm), goal + new Vector2(arm, arm), color, width, smooth);
        DrawLine(goal - new Vector2(arm, -arm), goal + new Vector2(arm, -arm), color, width, smooth);
    }

    private static Vector2 Pixels(Isometric projection, Position point) =>
        projection.MilliTilesToScreen(point.X, point.Y).ToVector2();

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
