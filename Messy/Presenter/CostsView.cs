using Godot;
#if LOUM_NAMES
using System.Globalization;
using Loum;
using Loum.GodotKit;
using Loum.Presentation;
using Loum.Values;
#endif

namespace Messy.Presenter;

/// <summary>
/// The terrain costs' debug overlay (#111), dev builds only: F2 shows over the map what crossing each tile costs the
/// selected unit's route kind, its kind of movement and its body (decision 474), a walker with no body's when none is
/// selected, its diamond darker the dearer (#116), its number written on it, hatches the tiles it can't cross, and over
/// every tile, darker, each sub-tile a footprint blocks (decision 437): its tile crossed by nothing under JPSW (decision
/// 433), at its open sub-tiles under the Mosaic (m5b, decision 460), its cost then written on it. For a kind with a
/// body, the cells its radius closes are hatched too, lighter, and every map object's shape is drawn grown by the
/// radius, the room the unit's centre keeps off; F2 again hides it. The costs are the answer to the <c>CostsOf</c>
/// query, the objects the answer to <c>PlacedOf</c>, their footprints and shapes worked out from the map's facts, both
/// asked and drawn again when an edit changed the map (decision 432) or the selection its kind, the last drawn until
/// the answers come (decision 517). Each tile is shaded against the dearest on the map. Nothing here reaches the sim.
/// </summary>
public sealed partial class CostsView : Node2D
{
    /// <summary>The host whose map it shows.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The map view it lies over, whose projection it draws with.</summary>
    [Export]
    public NodePath Map { get; set; } = new("../Map");

    /// <summary>The units view: the selected unit, whose route kind it shows.</summary>
    [Export]
    public NodePath Units { get; set; } = new("../Units");

#if LOUM_NAMES
    private static readonly Color Hatch = new(0.1f, 0.05f, 0.05f, 0.85f);
    private static readonly Color Text = new(1, 1, 1, 0.9f);
    private static readonly Color Closing = new(0.9f, 0.3f, 0.1f, 0.45f);
    private static readonly Color Grown = new(1, 0.55f, 0.1f, 0.3f);
    private const int ArcPoints = 16; // a grown shape's round corners, each a polygon of this many points
    private readonly Vector2[] _diamond = new Vector2[4]; // one tile's corners, filled per tile
    private MessySimHost? _host;
    private UnitsView? _units;
    private Isometric? _projection; // the map view's, read once ready
    private readonly MapCosts _costs = new(); // what each tile costs `_held`'s kind, as last answered (decision 517)
    private long _edits = -1; // the map's changes when the costs were last asked: -1 asks at the first frame shown
    private long _objectsAt = -1; // the map's changes when its objects were last asked
    private int _asked = -1; // the route kind they were last asked for
    private int _held = -1; // the route kind `_costs` holds, -1 for none
    private QueryHandle<TileCost> _answer; // the last ask, while its answer waits: default for none
    private readonly List<MapPlacement> _placed = []; // the objects standing on the map, as last answered
    private readonly Dictionary<int, ulong> _masks = []; // each tile their footprints cut, by y × width + x; looked up only
    private QueryHandle<MapPlacement> _objects; // the last ask of the objects, while its answer waits: default for none

    /// <summary>The route kind it last drew, by its place: what the smoke run checks; -1 before the first draw.</summary>
    public int Kind { get; private set; } = -1;

    /// <summary>True while it waits for the answers to its asks: what the smoke run waits on.</summary>
    internal bool Asking => _answer != default || _objects != default;

    /// <summary>How many cells a body's radius closes it hatched when last drawn (decision 474): what the smoke run counts.</summary>
    public int Closures { get; private set; }

    /// <summary>How many map objects it drew grown by a body's radius when last drawn (decision 474).</summary>
    public int GrownShapes { get; private set; }

    /// <inheritdoc/>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        _units = GetNode<UnitsView>(Units);
        var map = GetNode<MapView>(Map);
        _projection = map.Size > 0 ? map.Projection : null; // none when its sim or its tile set failed, saying so
        Visible = false; // F2 shows it
    }

    /// <inheritdoc/>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.F2 })
            return;
        Visible = !Visible;
        QueueRedraw(); // drawn once, as it's first shown
        GetViewport().SetInputAsHandled();
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        using var zone = FrameProfile.Zone(this);
        if (!Visible || _host is not { Running: true })
            return;
        var redraw = Take() | TakeObjects(); // the answers the step gave, before an edit asks again
        var walk = _host.KindOf(_units?.Selected ?? -1);
        var edits = _host.Session.Snapshot.Map.Edits;
        if (MapView.AskAgain(_host.Session.Snapshot.Map, ref _objectsAt, objects: true))
            _objects = _host.Session.PlacedOf(); // their footprints and shapes, when one was placed or taken off
        if (edits != _edits || walk != _asked)
        {
            // An edit changed what tiles cost, or another kind is selected: the last costs drawn until the answer
            // comes.
            (_edits, _asked) = (edits, walk);
            Ask();
        }
        if (Take() | TakeObjects() || redraw) // the answers given at once
            QueueRedraw();
    }

    // The objects kept once their answer has come, each tile's mask joined from their footprints, as the sim masks its
    // map: true when they were. Asked again when a step outside the frame let the ask go unread.
    private bool TakeObjects()
    {
        if (_objects == default || _objects.Waiting)
            return false;
        if (!_objects.Ready)
        {
            _objects = _host!.Session.PlacedOf(); // !: called once running
            if (!_objects.Ready)
                return false;
        }
        _ = _objects.TryGet(out var placed); // ready: it has its answer
        _objects = default;
        var map = _host!.Map;
        _placed.Clear();
        _masks.Clear();
        foreach (var each in placed)
        {
            _placed.Add(each);
            if (map.Footprint(each) is not { } footprint)
                continue;
            // Decisions 444 and 465: the tiles it cuts on the map, a tile cut by its centre alone kept with a mask of 0.
            for (var y = 0; y < footprint.Masks.Height; y++)
            {
                for (var x = 0; x < footprint.Masks.Width; x++)
                {
                    int tileX = footprint.From.X + x,
                        tileY = footprint.From.Y + y;
                    if (
                        !footprint.Cuts(tileX, tileY)
                        || tileX < 0
                        || tileY < 0
                        || tileX >= map.Width
                        || tileY >= map.Height
                    )
                    {
                        continue;
                    }
                    var tile = (tileY * map.Width) + tileX;
                    _masks[tile] = _masks.GetValueOrDefault(tile) | footprint.Masks[x, y];
                }
            }
        }
        return true;
    }

    // The sub-tiles of tile (x, y) the objects' footprints block, as last answered: 0 for none.
    private ulong Mask(int x, int y) => _masks.GetValueOrDefault((y * _host!.Map.Width) + x); // !: drawn once running

    // The costs of the kind last selected asked; none held for a kind the map hasn't, as when no unit walks.
    private void Ask()
    {
        if ((uint)_asked < (uint)_host!.Map.RouteKinds.Count) // !: called once running
        {
            _answer = _host.Session.CostsOf(_asked);
            return;
        }
        (_answer, _held) = (default, -1);
        QueueRedraw(); // nothing to show
    }

    // The costs kept once their answer has come, at once in most frames, by the next one where answers come late: true
    // when they were. Asked again when a step outside the frame let it go unanswered.
    private bool Take()
    {
        if (_answer == default || _answer.Waiting)
            return false;
        if (!_answer.Ready)
        {
            Ask();
            if (!_answer.Ready)
                return false;
        }
        _ = _answer.TryGet(out var tiles); // ready: it has its answer
        var map = _host!.Map; // !: called once running
        _costs.Read(map.Width, map.Height, tiles);
        (_answer, _held) = (default, _asked);
        return true;
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        using var zone = FrameProfile.Zone(this);
        if (_host is not { Running: true } || _projection is null)
            return;
        var map = _host.Map;
        var walk = _held;
        Kind = walk;
        if (walk < 0)
            return; // no unit walks: nothing to show
        var costs = _costs;
        var dearest = Math.Max(1, costs.Dearest);
        Masks = 0;
        Closures = 0;
        var font = ThemeDB.FallbackFont;
        var (width, height) = (_projection.TileWidth, _projection.TileHeight);
        var fontSize = Math.Max(6, height / 2);
        for (var y = 0; y < map.Height; y++)
        {
            for (var x = 0; x < map.Width; x++)
            {
                var cost = costs.Cost(x, y);
                if (cost == 0)
                {
                    Hatched(x, y);
                    Masked(x, y, map.SubTiles, Mask(x, y));
                    Closed(x, y, map.SubTiles, costs.Closed(x, y));
                    continue;
                }
                // The cheapest a light veil, the dearest nearly black: a shade the costs' range spreads over.
                DrawColoredPolygon(
                    Diamond(x, y),
                    new Color(0, 0, 0, 0.15f + (0.55f * (cost - 1) / Math.Max(1, dearest - 1)))
                );
                Masked(x, y, map.SubTiles, Mask(x, y)); // a cut tile crossed at its open sub-tiles
                Closed(x, y, map.SubTiles, costs.Closed(x, y));
                var text = cost.ToString(CultureInfo.InvariantCulture);
                var centre = _projection.TileCentre(x, y).ToVector2();
                var baseline = centre + new Vector2(-width / 2f, fontSize * 0.35f);
                DrawString(font, baseline, text, HorizontalAlignment.Center, width, fontSize, Text);
            }
        }
        GrownShapes = 0;
        var radius = map.Radius(walk) / 1000.0;
        if (radius > 0)
        {
            foreach (var placed in _placed)
            {
                if (map.Shapes(placed.Kind) is { } shapes)
                    GrownShape(shapes, placed.X / 1000.0, placed.Y / 1000.0, radius);
            }
        }
    }

    // A map object's shapes, standing at (x, y) tiles, grown by `radius` tiles (decision 474): each edge widened into a
    // band the radius each side, each vertex a disc of it, together the shapes' Minkowski sum with the body's disc,
    // drawn in the sim's space and projected.
    private void GrownShape(Shapes shapes, double x, double y, double radius)
    {
        var round = new Vector2[ArcPoints];
        for (var shape = 0; shape < shapes.Count; shape++)
        {
            foreach (var ring in shapes[shape])
            {
                for (var i = 0; i < ring.Count; i++)
                {
                    var (ax, ay) = (x + (ring[i].X / 1000.0), y + (ring[i].Y / 1000.0));
                    var next = ring[(i + 1) % ring.Count];
                    var (bx, by) = (x + (next.X / 1000.0), y + (next.Y / 1000.0));
                    var length = Math.Sqrt(((bx - ax) * (bx - ax)) + ((by - ay) * (by - ay)));
                    if (length > 0)
                    {
                        var (nx, ny) = (-(by - ay) / length * radius, (bx - ax) / length * radius);
                        DrawColoredPolygon(
                            [
                                Point(ax + nx, ay + ny),
                                Point(bx + nx, by + ny),
                                Point(bx - nx, by - ny),
                                Point(ax - nx, ay - ny),
                            ],
                            Grown
                        );
                    }
                    for (var p = 0; p < ArcPoints; p++)
                    {
                        var angle = p * Math.Tau / ArcPoints;
                        round[p] = Point(ax + (Math.Cos(angle) * radius), ay + (Math.Sin(angle) * radius));
                    }
                    DrawColoredPolygon(round, Grown);
                }
            }
        }
        GrownShapes++;
    }

    // The sub-tiles of tile (x, y), `n` a side, a body's radius closes (decision 474), `closed` as the map gives them,
    // every one of a whole tile it closes, none its mask blocks already: each lighter than a blocked one, with a stroke
    // across it.
    private void Closed(int x, int y, int n, ulong closed)
    {
        if (closed == 0)
            return;
        var sub = 1.0 / n;
        for (var sy = 0; sy < n; sy++)
        {
            for (var sx = 0; sx < n; sx++)
            {
                if ((closed & TileMasks.Bit(n, sx, sy)) == 0)
                    continue;
                double left = x + (sx * sub),
                    top = y + (sy * sub);
                DrawColoredPolygon(
                    [Point(left, top), Point(left + sub, top), Point(left + sub, top + sub), Point(left, top + sub)],
                    Closing
                );
                DrawLine(Point(left, top + sub), Point(left + sub, top), Text, -1);
                Closures++;
            }
        }
    }

    // The tile's diamond: its corners projected, top, right, bottom, left.
    private Vector2[] Diamond(int x, int y)
    {
        _diamond[0] = Point(x, y);
        _diamond[1] = Point(x + 1, y);
        _diamond[2] = Point(x + 1, y + 1);
        _diamond[3] = Point(x, y + 1);
        return _diamond;
    }

    // A point of the map in fractional tiles, projected: every shape here is drawn in the sim's space first.
    private Vector2 Point(double x, double y) => _projection!.TilesToScreen(x, y).ToVector2(); // !: drawn once ready

    /// <summary>How many blocked sub-tiles it hatched when last drawn: what the smoke run counts.</summary>
    public int Masks { get; private set; }

    // The sub-tiles of tile (x, y), `n` a side (decision 445), its mask blocks: each darker, with a stroke across it,
    // level on screen.
    private void Masked(int x, int y, int n, ulong mask)
    {
        var sub = 1.0 / n;
        for (var sy = 0; sy < n; sy++)
        {
            for (var sx = 0; sx < n; sx++)
            {
                if ((mask & TileMasks.Bit(n, sx, sy)) == 0)
                    continue;
                double left = x + (sx * sub),
                    top = y + (sy * sub);
                DrawColoredPolygon(
                    [Point(left, top), Point(left + sub, top), Point(left + sub, top + sub), Point(left, top + sub)],
                    new Color(Hatch, 0.8f)
                );
                DrawLine(Point(left, top + sub), Point(left + sub, top), Text, -1);
                Masks++;
            }
        }
    }

    // A tile no walker crosses: dark, with three strokes across it, level on screen (each of one x + y).
    private void Hatched(int x, int y)
    {
        DrawColoredPolygon(Diamond(x, y), new Color(Hatch, 0.45f));
        DrawLine(Point(x, y + 0.5), Point(x + 0.5, y), Hatch, -1);
        DrawLine(Point(x, y + 1), Point(x + 1, y), Hatch, -1);
        DrawLine(Point(x + 0.5, y + 1), Point(x + 1, y + 0.5), Hatch, -1);
    }
#endif
}
