using Godot;
#if LOUM_NAMES
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Game;
#endif

namespace Messy.Presenter;

/// <summary>
/// The Mosaic's debug view (decision 434), dev builds only: F3 shows over the map the structure a walker's routes are
/// searched on, F3 again hides it. Every piece is tinted by what its region costs to cross, a colour a cost, and
/// outlined; the storage tiles' borders are faint lines; each portal is a short bar across the border between its two
/// tiles. The selected unit's route is a chain through the portals it crosses, the leg it walks now marked, or, when
/// it was searched in the box round its goal (decision 447), that route and the box's outline; and every piece it
/// can't reach is hatched. Under <c>--search jpsw</c> (decision 433) there's no piece, and it shows the
/// tile grid alone. The structure is asked of the session (<c>SimSession.Structure</c>, absent from a release
/// build, where this view draws nothing) when it's first shown, and again when an edit changed the map (decision
/// 432), so the view follows the pieces and portals as they are. The chain (<c>SimSession.Chain</c>) is asked after
/// the frame's steps, never during one, and again only when the selection changed, the selected unit moved or the
/// map was edited; asking changes nothing in the sim.
/// </summary>
public sealed partial class MosaicView : Node2D
{
    /// <summary>The host whose session it asks.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The units view: the selected unit, and the map's projection.</summary>
    [Export]
    public NodePath Units { get; set; } = new("../Units");

#if LOUM_NAMES
    private static readonly Color Outline = new(0.05f, 0.05f, 0.1f, 0.9f);
    private static readonly Color Border = new(1, 1, 1, 0.25f);
    private static readonly Color Bar = new(1, 1, 1, 0.95f);
    private static readonly Color Later = new(0.3f, 0.9f, 1, 0.8f);
    private static readonly Color Now = new(1, 0.4f, 0.9f);
    private static readonly Color Hatch = new(0.1f, 0.05f, 0.05f, 0.85f);
    private static readonly Color Boxed = new(1, 0.85f, 0.2f, 0.9f);
    private readonly Vector2[] _diamond = new Vector2[4]; // one tile's corners, filled per tile
    private readonly Vector2[] _outline = new Vector2[5]; // the box's corners and the first again, filled per draw
    private readonly MapChain _chain = new(); // the selected unit's, as last asked: empty for none
    private MessySimHost? _host;
    private UnitsView? _units;
    private MapStructure? _structure; // the walkers', as last read: none before F3 first shows it, or when there's none
    private bool _read; // whether the structure was asked since the map last changed
    private long _edits; // the map's edits when it was
    private int _askedFor = -2; // the selection the chain was asked for, -1 for none: -2 asks at the next frame
    private Position _askedAt; // where that unit stood then
    private float _zoom; // the map's pixels a screen pixel held when it was last drawn: the chain's width is in them

    /// <summary>
    /// What the last draw drew, for the smoke run, which sees no screen: nothing before the first, and nothing while
    /// hidden.
    /// </summary>
    internal Counts Drawn { get; private set; }

    /// <summary>What one draw of the view drew.</summary>
    /// <param name="Tinted">Tiles tinted by their region's cost.</param>
    /// <param name="Outlines">Tile edges between two pieces, each a line.</param>
    /// <param name="Borders">Storage tiles' border lines.</param>
    /// <param name="Bars">Portals, each a bar.</param>
    /// <param name="ChainPoints">Points of the selected unit's chain, 0 for a unit standing still and for none.</param>
    /// <param name="LegPoints">Those of the leg it walks now, where it stands among them.</param>
    /// <param name="Crossings">Portals its chain crosses.</param>
    /// <param name="Boxes">The box its route was searched in, outlined: 1, or 0 for a route through the portals and for none.</param>
    /// <param name="HatchedPieces">Pieces it can't reach, each hatched.</param>
    /// <param name="GridLines">Lines of the tile grid, drawn under JPSW alone.</param>
    internal readonly record struct Counts(
        int Tinted,
        int Outlines,
        int Borders,
        int Bars,
        int ChainPoints,
        int LegPoints,
        int Crossings,
        int Boxes,
        int HatchedPieces,
        int GridLines
    );

    /// <inheritdoc/>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        _units = GetNode<UnitsView>(Units);
        Visible = false; // F3 shows it
    }

    /// <inheritdoc/>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.F3 })
            return;
        Visible = !Visible;
        _askedFor = -2; // the chain asked, and all of it drawn, at the next frame it shows
        if (!Visible)
            Drawn = default;
        GetViewport().SetInputAsHandled();
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (!Visible || _host is not { Running: true } || _units is not { Shown: true })
            return;
        if (!_read || _host.Map.Edits != _edits)
        {
            // When first shown, and after an edit of the map (decision 432): between two steps, as the session asks.
            var walk = _host.Map.Terrains.Kind(MessyTerrains.Walk);
            _structure = walk < 0 ? null : _host.Session.Structure(walk);
            _read = true;
            _edits = _host.Map.Edits;
            _askedFor = -2; // the chain and what the unit reaches are of the map as it now is
        }
        var zoom = GetGlobalTransformWithCanvas().X.Length();
        var asked = Ask(_units.Selected);
        if (asked || !Mathf.IsEqualApprox(zoom, _zoom))
        {
            _zoom = zoom;
            QueueRedraw(); // only when what it shows changed: a map's worth of tiles each time
        }
    }

    // The selected unit's chain asked again, after the frame's steps, if the selection changed or the unit moved
    // since it was last asked: true when it was. None under JPSW, which has no piece to chain.
    private bool Ask(int selected)
    {
        var positions = _host!.Positions; // !: called once running
        var unit = selected >= 0 && positions.Has(selected) ? selected : -1;
        var at = unit >= 0 ? positions.Current(unit) : default;
        if (unit == _askedFor && at == _askedAt)
            return false;
        (_askedFor, _askedAt) = (unit, at);
        _chain.Clear();
        if (unit >= 0 && _structure is { Pieced: true } structure)
            _ = _host.Session.Chain(_host.Session.Snapshot.IdOf(unit), structure, _chain); // empty for one not walked
        return true;
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        Drawn = default;
        if (_structure is not { } structure || _units is not { Shown: true })
            return;
        if (!structure.Pieced)
        {
            Drawn = new Counts(0, 0, 0, 0, 0, 0, 0, 0, 0, GridLines: Lines(structure, 1, Outline));
            return;
        }
        var hatched = Tints(structure, out var tinted);
        var borders = Lines(structure, MapStructure.StorageSide, Border);
        var outlines = Outlines(structure);
        var bars = Bars(structure);
        var (points, leg) = Chain();
        var boxes = Box();
        Drawn = new Counts(tinted, outlines, borders, bars, points, leg, _chain.Crossings.Count, boxes, hatched, 0);
    }

    // Every tile of a piece tinted by what its region costs to cross, so a piece is of one colour, and hatched if
    // the selected unit can't reach its piece: how many pieces are hatched, and how many tiles tinted.
    private int Tints(MapStructure structure, out int tinted)
    {
        tinted = 0;
        var reached = _chain.Reached.Count == structure.PieceCount ? _chain.Reached : null; // none with no unit
        for (var y = 0; y < structure.Height; y++)
        {
            for (var x = 0; x < structure.Width; x++)
            {
                var piece = structure.Piece(x, y);
                if (piece < 0)
                    continue; // a tile no walker crosses is of no piece
                DrawColoredPolygon(Diamond(x, y), Tint(structure.Cost(x, y)));
                tinted++;
                if (reached is not null && !reached[piece])
                    Hatched(x, y);
            }
        }
        var pieces = 0;
        foreach (var reaches in _chain.Reached)
            pieces += reached is null || reaches ? 0 : 1;
        return pieces;
    }

    // A cost's colour: the hues a golden step apart, so two costs next to each other are told apart.
    private static Color Tint(int cost) => Color.FromHsv(cost * 0.618034f % 1, 0.65f, 0.95f, 0.3f);

    // A line on every tile edge whose two tiles are of different pieces, the map's edge among them: how many.
    private int Outlines(MapStructure structure)
    {
        var count = 0;
        for (var y = 0; y <= structure.Height; y++)
        {
            for (var x = 0; x <= structure.Width; x++)
            {
                var piece = structure.Piece(x, y); // -1 past the map's last row and column
                if (y < structure.Height && piece != structure.Piece(x - 1, y))
                {
                    DrawLine(Point(x, y), Point(x, y + 1), Outline, -1);
                    count++;
                }
                if (x < structure.Width && piece != structure.Piece(x, y - 1))
                {
                    DrawLine(Point(x, y), Point(x + 1, y), Outline, -1);
                    count++;
                }
            }
        }
        return count;
    }

    // The grid's lines every `every` tiles, both ways, across the whole map: how many.
    private int Lines(MapStructure structure, int every, Color color)
    {
        var count = 0;
        for (var x = 0; x <= structure.Width; x += every, count++)
            DrawLine(Point(x, 0), Point(x, structure.Height), color, -1);
        for (var y = 0; y <= structure.Height; y += every, count++)
            DrawLine(Point(0, y), Point(structure.Width, y), color, -1);
        return count;
    }

    // Each portal a short bar across the border between its two tiles, the middle half of the step from one's centre
    // to the other's: how many.
    private int Bars(MapStructure structure)
    {
        var width = 3 / _zoom; // three screen pixels at any zoom
        foreach (var portal in structure.Portals)
        {
            var (dx, dy) = (portal.ToX - portal.FromX, portal.ToY - portal.FromY);
            DrawLine(
                Pixels(portal.FromX + (dx / 4), portal.FromY + (dy / 4)),
                Pixels(portal.ToX - (dx / 4), portal.ToY - (dy / 4)),
                Bar,
                width,
                true
            );
        }
        return structure.Portals.Count;
    }

    // The selected unit's chain: a line from where it stands through every turn of its route to its goal, the leg it
    // walks now (the points before the first portal it crosses) marked, each portal crossed ringed. How many points
    // it goes through, and how many of them are that leg's; none for a unit standing still.
    private (int Points, int Leg) Chain()
    {
        var points = _chain.Points;
        if (points.Count < 2)
            return (0, 0);
        var first = _chain.Crossings.Count > 0 ? _chain.Crossings[0] : points.Count;
        var from = Pixels(points[0].X, points[0].Y);
        for (var i = 1; i < points.Count; i++)
        {
            var to = Pixels(points[i].X, points[i].Y);
            if (i < first)
                DrawLine(from, to, Now, 4 / _zoom, true);
            else
                DrawLine(from, to, Later, 2 / _zoom, true);
            from = to;
        }
        var ring = _units!.Projection.TileHeight * 0.2f; // !: drawn once shown
        foreach (var crossing in _chain.Crossings)
        {
            var (near, far) = (points[crossing - 1], points[crossing]);
            DrawArc(Pixels((near.X + far.X) / 2, (near.Y + far.Y) / 2), ring, 0, Mathf.Tau, 12, Later, 2 / _zoom, true);
        }
        return (points.Count, first);
    }

    // The box the selected unit's route was searched in, outlined round its tiles: how many, 1 or 0.
    private int Box()
    {
        if (_chain.Box is not { } box)
            return 0;
        _outline[0] = Point(box.Left, box.Top);
        _outline[1] = Point(box.Right + 1, box.Top);
        _outline[2] = Point(box.Right + 1, box.Bottom + 1);
        _outline[3] = Point(box.Left, box.Bottom + 1);
        _outline[4] = _outline[0];
        DrawPolyline(_outline, Boxed, 3 / _zoom, true); // three screen pixels at any zoom
        return 1;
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
    private Vector2 Point(double x, double y) => _units!.Projection.TilesToScreen(x, y).ToVector2(); // !: drawn once shown

    // A point of the map in milli-tiles, projected.
    private Vector2 Pixels(int x, int y) => _units!.Projection.MilliTilesToScreen(x, y).ToVector2(); // !: as above

    // A tile of a piece the unit can't reach: three strokes across it, level on screen, as the costs' overlay hatches.
    private void Hatched(int x, int y)
    {
        DrawLine(Point(x, y + 0.5), Point(x + 0.5, y), Hatch, -1);
        DrawLine(Point(x, y + 1), Point(x + 1, y), Hatch, -1);
        DrawLine(Point(x + 0.5, y + 1), Point(x + 1, y + 0.5), Hatch, -1);
    }
#endif
}
