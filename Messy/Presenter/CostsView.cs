using Godot;
#if LOUM_NAMES
using System.Globalization;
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
/// radius, the room the unit's centre keeps off; F2 again hides it. The costs are the session's answer
/// (<c>SimSession.Costs</c>), the footprints and shapes its copy of the map's (decision 506), asked and drawn again when
/// an edit changed the map (decision 432) or the selection its kind. Nothing here reaches the sim.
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
    private long _edits; // the map's edits when it was last drawn
    private int _kind = -1; // the route kind it was last drawn for
    private MapCosts? _costs; // what each tile costs that kind, as the session last answered (decision 506)

    /// <summary>The route kind it last drew, by its place: what the smoke run checks; -1 before the first draw.</summary>
    public int Kind => _kind;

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
        if (!Visible || _host is not { Running: true })
            return;
        if (_host.Map.Edits != _edits || _host.KindOf(_units?.Selected ?? -1) != _kind)
            QueueRedraw(); // an edit changed what tiles cost, or another kind is selected
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        if (_host is not { Running: true } || _projection is null)
            return;
        var map = _host.Map;
        var walk = _host.KindOf(_units?.Selected ?? -1);
        // Asked of the session (decision 506) when the map or the kind changed: a frame draws after its steps, between
        // two of them, as a query asks.
        if (_costs is null || map.Edits != _edits || walk != _kind)
            _costs = _host.Session.Costs(walk);
        (_edits, _kind) = (map.Edits, walk);
        if (_costs is not { } costs)
            return; // no unit walks: nothing to show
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
                    Masked(x, y, map.SubTiles, map.Mask(x, y));
                    Closed(x, y, map.SubTiles, costs.Closed(x, y));
                    continue;
                }
                // The cheapest a light veil, the dearest nearly black: a shade the costs' range spreads over.
                DrawColoredPolygon(
                    Diamond(x, y),
                    new Color(0, 0, 0, 0.15f + (0.55f * (cost - 1) / Math.Max(1, dearest - 1)))
                );
                Masked(x, y, map.SubTiles, map.Mask(x, y)); // a cut tile crossed at its open sub-tiles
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
            foreach (var placed in map.Placed)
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
