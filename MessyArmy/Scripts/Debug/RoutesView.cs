using Godot;
#if LOUM_NAMES
using Loum;
using Loum.GodotKit;
using Loum.Presentation;
#endif

namespace Messy.Presenter;

/// <summary>
/// The routes' debug view (#111), dev builds only: the selected unit's route, a line from where it stands through
/// its waypoints to its goal, each point projected (#116), its next waypoint ringed and its goal crossed; F1 shows
/// every walker's too, fainter. Each route is asked of the session by the <c>RouteOf</c> query (absent from a release
/// build, where this view draws nothing) after the frame's steps, and again only for a unit that moved in them; asking
/// changes nothing in the sim. While an answer hasn't come, the unit's route last answered is drawn (decision 517).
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
    private List<RoutePoint>[] _routes = []; // by slot: each unit's route as last answered, empty for one not shown
    private QueryHandle<RoutePoint>[] _asked = []; // by slot: the ask whose answer it waits for, default for none
    private int _askedFor = -2; // the selection they were asked for, -1 for none: -2 asks at the first frame
    private bool _askedAll; // whether every unit's was
    private long _edits; // the map's edits when they were

    /// <summary>
    /// The routes the last draw drew, and the waypoints they go through, for the smoke run, which sees no screen.
    /// </summary>
    internal (int Routes, int Waypoints) Drawn { get; private set; }

    /// <summary>How many routes it took from answers: the smoke run checks they come with answers delayed.</summary>
    internal int Taken { get; private set; }

    /// <summary>True while it waits for the answer to an ask: what the smoke run waits on.</summary>
    internal bool Asking => _asked.AsValueEnumerable().Any(static asked => asked != default);

    /// <inheritdoc/>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        _units = GetNode<UnitsView>(Units);
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        using var zone = FrameProfile.Zone(this);
        if (_host is not { Running: true } || _units is not { Shown: true })
            return;
        var snapshot = _host.Session.Snapshot;
        var selected = _units.Selected;
        // The answers the step gave first, before a unit that moved again is asked again: a walker asked each tick
        // would otherwise never take one where answers come a frame late.
        Take(snapshot);
        // Every route again when what's shown changed, or the map did (decision 432): a unit waiting keeps no route
        // of the map as it was.
        if (
            selected != _askedFor
            || All != _askedAll
            || _routes.Length < snapshot.Count
            || snapshot.Map.Edits != _edits
        )
        {
            _edits = snapshot.Map.Edits;
            Ask(snapshot, selected);
        }
        else
        {
            AskMoved(snapshot, selected);
        }
        Take(snapshot); // those answered at once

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

    // The route of the unit in `slot` asked, if it's shown, its last one drawn until the answer comes; a unit gone or
    // not shown has none, and nothing is drawn.
    private void AskFor(Snapshot snapshot, int slot, int selected)
    {
        if ((All || slot == selected) && _host!.Positions.Has(slot)) // !: called once running
        {
            _asked[slot] = _host.Session.RouteOf(snapshot.IdOf(slot));
            return;
        }
        _routes[slot].Clear();
        _asked[slot] = default;
    }

    // Each answer come since it was asked kept: at once in most frames, by the next one where answers come late. An
    // ask let go unanswered, by a step outside the frame, is asked again.
    private void Take(Snapshot snapshot)
    {
        for (var slot = 0; slot < _asked.Length; slot++)
        {
            var asked = _asked[slot];
            if (asked == default || asked.Waiting)
                continue;
            if (!asked.Ready)
            {
                AskFor(snapshot, slot, _askedFor);
                if (!_asked[slot].Ready)
                    continue;
                asked = _asked[slot];
            }
            _ = asked.TryGet(out var route); // ready: it has its answer
            var kept = _routes[slot];
            kept.Clear();
            foreach (var waypoint in route)
                kept.Add(waypoint);
            Taken++;
            _asked[slot] = default;
        }
    }

    // A route list and an ask for each slot up to `count`.
    private void Grow(int count)
    {
        if (_routes.Length < count)
        {
            var grown = new List<RoutePoint>[count];
            _routes.CopyTo(grown, 0);
            for (var slot = _routes.Length; slot < grown.Length; slot++)
                grown[slot] = [];
            _routes = grown;
            Array.Resize(ref _asked, count);
        }
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        using var zone = FrameProfile.Zone(this);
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
        var from = _units.At(slot);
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

    private static Vector2 Pixels(Isometric projection, RoutePoint point) =>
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
