using Godot;
#if LOUM_NAMES
using Loum;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Game;
#endif

namespace Messy.Presenter;

/// <summary>
/// The Mosaic's debug view (decision 434), dev builds only: F3 shows over the map the structure a walker's routes are
/// searched on, F3 again hides it. Every piece is tinted by what its region costs to cross, a colour a cost, and
/// outlined, leaf by leaf: a tile, or each sub-tile of a tile a footprint cuts (m5b, decision 445), those it blocks
/// left bare and outlined; the storage tiles' borders are faint lines; each portal is a short bar across the border
/// between its two leaves. The selected unit's route is a chain through the portals it crosses, the leg it walks now marked, or, when
/// it was searched in the box round its goal (decision 447), that route and the box's outline; and every piece it
/// can't reach is hatched. Under <c>--search jpsw</c> (decision 433) there's no piece, and it shows the
/// tile grid alone. The structure is asked of the session by the <c>PiecesOf</c> and <c>PortalsOf</c> queries (absent
/// from a release build, where this view draws nothing) when it's first shown, and again when an edit changed the map
/// (decision 432), so the view follows the pieces and portals as they are. The chain, by <c>ChainOf</c>,
/// <c>ReachOf</c> and <c>BoxOf</c>, is asked after the frame's steps, and again only when the selection changed, the
/// selected unit moved or the map was edited; asking changes nothing in the sim. While an answer hasn't come, what was
/// last answered is drawn (decision 517). The structure is the selected unit's route kind's, its kind of movement and
/// its body (decision 474), a walker with no body's when none is selected, its name written over the map's first
/// corner.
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
    private readonly MapChain _chain = new(); // the selected unit's, as last answered: empty for none
    private readonly MapStructure _structure = new(); // the walkers', as last answered, when `_held`
    private MessySimHost? _host;
    private UnitsView? _units;
    private bool _held; // whether it holds a structure: none before the first answer, nor for a kind the map hasn't
    private bool _read; // whether the structure was asked since the map last changed
    private QueryHandle<MapLeaf> _pieces; // the structure's asks, while their answers wait: default for none
    private QueryHandle<MapPortal> _portals;
    private QueryHandle<ChainPoint> _chainAsked; // the chain's asks, the same
    private QueryHandle<bool> _reachAsked;
    private QueryHandle<MapBox> _boxAsked;
    private int _kind = -1; // the route kind it was asked for
    private long _edits; // the map's edits when it was
    private int _askedFor = -2; // the selection the chain was asked for, -1 for none: -2 asks at the next frame
    private Position _askedAt; // where that unit stood then
    private float _zoom; // the map's pixels a screen pixel held when it was last drawn: the chain's width is in them

    /// <summary>
    /// The name of the route kind whose structure it shows (decision 474), as <see cref="MapFacts.RouteName"/> gives
    /// it: written over the map's first corner, and read by the smoke run. Empty before it first reads one.
    /// </summary>
    internal string KindName { get; private set; } = "";

    /// <summary>
    /// What the last draw drew, for the smoke run, which sees no screen: nothing before the first, and nothing while
    /// hidden.
    /// </summary>
    internal Counts Drawn { get; private set; }

    /// <summary>How many chains it took from answers: the smoke run checks they come with answers delayed.</summary>
    internal int Taken { get; private set; }

    /// <summary>True while it waits for the answers to its asks: what the smoke run waits on.</summary>
    internal bool Asking => _pieces != default || _chainAsked != default;

    /// <summary>What one draw of the view drew.</summary>
    /// <param name="Tinted">Tiles tinted by their region's cost, a cut tile when one of its sub-tiles is.</param>
    /// <param name="Outlines">Tile edges between two pieces, each a line.</param>
    /// <param name="Borders">Storage tiles' border lines.</param>
    /// <param name="Bars">Portals, each a bar.</param>
    /// <param name="ChainPoints">Points of the selected unit's chain, 0 for a unit standing still and for none.</param>
    /// <param name="LegPoints">Those of the leg it walks now, where it stands among them.</param>
    /// <param name="Crossings">Portals its chain crosses.</param>
    /// <param name="Boxes">The box its route was searched in, outlined: 1, or 0 for a route through the portals and for none.</param>
    /// <param name="HatchedPieces">Pieces it can't reach, each hatched.</param>
    /// <param name="GridLines">Lines of the tile grid, drawn under JPSW alone.</param>
    /// <param name="SubTiles">Sub-tiles tinted, on the tiles a footprint cuts.</param>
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
        int GridLines,
        int SubTiles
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
        using var zone = FrameProfile.Zone(this);
        if (!Visible || _host is not { Running: true } || _units is not { Shown: true })
            return;
        // The answers the step gave first, before what changed is asked again: asked each tick, a chain would otherwise
        // never be taken where answers come a frame late.
        var redraw = TakeStructure();
        redraw |= TakeChain();
        var kind = _host.KindOf(_units.Selected);
        if (!_read || _host.Session.Snapshot.Map.Edits != _edits || kind != _kind)
        {
            // When first shown, after an edit of the map (decision 432), and when the selection's route kind changed
            // (decision 474): the last structure drawn until the answer comes.
            _kind = kind;
            KindName = _host.Map.RouteName(kind);
            _read = true;
            _edits = _host.Session.Snapshot.Map.Edits;
            AskStructure();
        }
        redraw |= TakeStructure(); // those answered at once
        var zoom = GetGlobalTransformWithCanvas().X.Length();
        redraw |= Ask(_units.Selected);
        redraw |= TakeChain();
        if (redraw || !Mathf.IsEqualApprox(zoom, _zoom))
        {
            _zoom = zoom;
            QueueRedraw(); // only when what it shows changed: a map's worth of tiles each time
        }
    }

    // The structure of the route kind shown asked; none held for a kind the map hasn't.
    private void AskStructure()
    {
        if ((uint)_kind < (uint)_host!.Map.RouteKinds.Count) // !: called once running
        {
            (_pieces, _portals) = (_host.Session.PiecesOf(_kind), _host.Session.PortalsOf(_kind));
            return;
        }
        (_pieces, _portals) = (default, default);
        _held = false;
        _askedFor = -2; // drawn again, empty
    }

    // The structure kept once its two answers have come, at once in most frames, by the next one where answers come
    // late: true when it was. Asked again when a step outside the frame let them go unanswered.
    private bool TakeStructure()
    {
        if (_pieces == default || _pieces.Waiting || _portals.Waiting)
            return false;
        if (!_pieces.Ready || !_portals.Ready)
        {
            AskStructure();
            if (!_pieces.Ready || !_portals.Ready)
                return false;
        }
        _ = _pieces.TryGet(out var leaves); // ready: both have their answers
        _ = _portals.TryGet(out var portals);
        var map = _host!.Map; // !: called once running
        _structure.Read(map.Width, map.Height, map.SubTiles, leaves, portals);
        (_pieces, _portals, _held) = (default, default, true);
        _askedFor = -2; // the chain and what the unit reaches asked again, of the map as it now is
        return true;
    }

    // The selected unit's chain asked again, after the frame's steps, if the selection changed or the unit moved
    // since it was last asked: true when it was, or when there's none to ask and none is drawn. None under JPSW,
    // which has no piece to chain.
    private bool Ask(int selected)
    {
        var positions = _host!.Positions; // !: called once running
        var unit = selected >= 0 && positions.Has(selected) ? selected : -1;
        var at = unit >= 0 ? positions.Current(unit) : default;
        if (unit == _askedFor && at == _askedAt)
            return false;
        (_askedFor, _askedAt) = (unit, at);
        AskChain();
        return true;
    }

    // The chain of the unit asked for, what it reaches and its box asked, the last answered drawn until they come; none
    // for no unit or no piece.
    private void AskChain()
    {
        if (_askedFor >= 0 && _held && _structure.Pieced)
        {
            var session = _host!.Session; // !: called once running
            var unit = session.Snapshot.IdOf(_askedFor);
            (_chainAsked, _reachAsked, _boxAsked) = (session.ChainOf(unit), session.ReachOf(unit), session.BoxOf(unit));
            return;
        }
        (_chainAsked, _reachAsked, _boxAsked) = (default, default, default);
        _chain.Clear();
    }

    // The chain kept once its three answers have come, as the structure's: true when it was.
    private bool TakeChain()
    {
        if (_chainAsked == default || _chainAsked.Waiting || _reachAsked.Waiting || _boxAsked.Waiting)
            return false;
        if (!_chainAsked.Ready || !_reachAsked.Ready || !_boxAsked.Ready)
        {
            AskChain();
            if (!_chainAsked.Ready || !_reachAsked.Ready || !_boxAsked.Ready)
                return false;
        }
        _ = _chainAsked.TryGet(out var chain); // ready: all three have their answers
        _ = _reachAsked.TryGet(out var reached);
        _ = _boxAsked.TryGet(out var box);
        _chain.Read(chain, reached, box);
        Taken++;
        (_chainAsked, _reachAsked, _boxAsked) = (default, default, default);
        return true;
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        using var zone = FrameProfile.Zone(this);
        Drawn = default;
        if (!_held || _units is not { Shown: true })
            return;
        var structure = _structure;
        if (!structure.Pieced)
        {
            Drawn = new Counts(0, 0, 0, 0, 0, 0, 0, 0, 0, GridLines: Lines(structure, 1, Outline), SubTiles: 0);
            return;
        }
        Named(structure);
        var hatched = Tints(structure, out var tinted, out var subTiles);
        var borders = Lines(structure, MapStructure.StorageSide, Border);
        var outlines = Outlines(structure);
        var bars = Bars(structure);
        var (points, leg) = Chain();
        var boxes = Box();
        Drawn = new Counts(
            tinted,
            outlines,
            borders,
            bars,
            points,
            leg,
            _chain.Crossings.Count,
            boxes,
            hatched,
            0,
            subTiles
        );
    }

    // The route kind's name over the map's first corner, what the pieces drawn are of (decision 474).
    private void Named(MapStructure structure)
    {
        var font = ThemeDB.FallbackFont;
        var size = Math.Max(12, (int)(16 / Math.Max(_zoom, 0.0001f)));
        var corner = _units!.Projection.TilesToScreen(0, 0).ToVector2(); // !: drawn once shown
        var text = $"routes: {KindName}{(structure.Pieced ? "" : " (grid)")}";
        DrawString(font, corner - new Vector2(0, size), text, HorizontalAlignment.Center, -1, size, Bar);
    }

    // Every leaf of a piece tinted by what its region costs to cross, so a piece is of one colour, and hatched if the
    // selected unit can't reach its piece: how many pieces are hatched, how many tiles tinted, and how many sub-tiles
    // of the tiles a footprint cuts.
    private int Tints(MapStructure structure, out int tinted, out int subTiles)
    {
        (tinted, subTiles) = (0, 0);
        var reached = _chain.Reached.Count == structure.PieceCount ? _chain.Reached : null; // none with no unit
        var n = structure.SubTiles;
        for (var y = 0; y < structure.Height; y++)
        {
            for (var x = 0; x < structure.Width; x++)
            {
                var leaves = structure.Leaves(x, y);
                var side = leaves == 1 ? 1.0 : 1.0 / n;
                var any = false;
                for (var sub = 0; sub < leaves; sub++)
                {
                    var piece = structure.LeafPiece(x, y, sub);
                    if (piece < 0)
                        continue; // a leaf no walker crosses, or a footprint blocks, is of no piece
                    var (left, top) =
                        leaves == 1 ? ((double)x, (double)y) : (x + (sub % n * side), y + (sub / n * side));
                    DrawColoredPolygon(Diamond(left, top, side), Tint(structure.LeafCost(x, y, sub)));
                    any = true;
                    subTiles += leaves == 1 ? 0 : 1;
                    if (reached is not null && !reached[piece])
                        Hatched(left, top, side);
                }
                tinted += any ? 1 : 0;
            }
        }
        var pieces = 0;
        foreach (var reaches in _chain.Reached)
            pieces += reached is null || reaches ? 0 : 1;
        return pieces;
    }

    // A cost's colour: the hues a golden step apart, so two costs next to each other are told apart.
    private static Color Tint(int cost) => Color.FromHsv(cost * 0.618034f % 1, 0.65f, 0.95f, 0.3f);

    // A line on every edge between two leaves of different pieces, the map's edge among them: how many. Between two
    // whole tiles, one line a tile edge; where a tile a footprint cuts is on either side, one a sub-tile's side.
    private int Outlines(MapStructure structure)
    {
        var count = 0;
        for (var y = 0; y <= structure.Height; y++)
        {
            for (var x = 0; x <= structure.Width; x++)
            {
                if (y < structure.Height)
                    count += Edge(structure, x, y, upright: true);
                if (x < structure.Width)
                    count += Edge(structure, x, y, upright: false);
                if (structure.Leaves(x, y) > 1)
                    count += Inner(structure, x, y);
            }
        }
        return count;
    }

    // The edge between tile (x, y) and the one before it, along x when `upright`, else along y, outlined: how many
    // lines.
    private int Edge(MapStructure structure, int x, int y, bool upright)
    {
        var (beforeX, beforeY) = upright ? (x - 1, y) : (x, y - 1);
        if (structure.Leaves(x, y) <= 1 && structure.Leaves(beforeX, beforeY) <= 1)
        {
            // Two whole tiles, or one off the map: -1 past the map's last row and column.
            if (structure.Piece(x, y) == structure.Piece(beforeX, beforeY))
                return 0;
            DrawLine(Point(x, y), upright ? Point(x, y + 1) : Point(x + 1, y), Outline, -1);
            return 1;
        }
        var n = structure.SubTiles;
        var count = 0;
        for (var along = 0; along < n; along++)
        {
            int fineX = (x * n) + (upright ? 0 : along),
                fineY = (y * n) + (upright ? along : 0);
            var before = upright ? Fine(structure, fineX - 1, fineY) : Fine(structure, fineX, fineY - 1);
            if (Fine(structure, fineX, fineY) == before)
                continue;
            var (from, to) = ((double)along / n, (double)(along + 1) / n);
            if (upright)
                DrawLine(Point(x, y + from), Point(x, y + to), Outline, -1);
            else
                DrawLine(Point(x + from, y), Point(x + to, y), Outline, -1);
            count++;
        }
        return count;
    }

    // The edges between the sub-tiles of tile (x, y), which a footprint cuts, outlined where their pieces differ:
    // how many lines.
    private int Inner(MapStructure structure, int x, int y)
    {
        var n = structure.SubTiles;
        var count = 0;
        for (var across = 1; across < n; across++)
        {
            var line = (double)across / n;
            for (var along = 0; along < n; along++)
            {
                var (from, to) = ((double)along / n, (double)(along + 1) / n);
                var (row, column) = (along * n, along);
                if (structure.LeafPiece(x, y, row + across - 1) != structure.LeafPiece(x, y, row + across))
                {
                    DrawLine(Point(x + line, y + from), Point(x + line, y + to), Outline, -1);
                    count++;
                }
                if (
                    structure.LeafPiece(x, y, ((across - 1) * n) + column)
                    != structure.LeafPiece(x, y, (across * n) + column)
                )
                {
                    DrawLine(Point(x + from, y + line), Point(x + to, y + line), Outline, -1);
                    count++;
                }
            }
        }
        return count;
    }

    // The piece of the leaf at (fineX, fineY), in sub-tiles from the map's origin: a whole tile's for every one of
    // its places; -1 off the map.
    private static int Fine(MapStructure structure, int fineX, int fineY)
    {
        var n = structure.SubTiles;
        if (fineX < 0 || fineY < 0)
            return -1;
        var (x, y) = (fineX / n, fineY / n);
        return structure.Leaves(x, y) > 1
            ? structure.LeafPiece(x, y, (fineY % n * n) + (fineX % n))
            : structure.Piece(x, y);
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

    // The diamond of the square `side` tiles a side from (x, y), in tiles: its corners projected, top, right, bottom,
    // left.
    private Vector2[] Diamond(double x, double y, double side)
    {
        _diamond[0] = Point(x, y);
        _diamond[1] = Point(x + side, y);
        _diamond[2] = Point(x + side, y + side);
        _diamond[3] = Point(x, y + side);
        return _diamond;
    }

    // A point of the map in fractional tiles, projected: every shape here is drawn in the sim's space first.
    private Vector2 Point(double x, double y) => _units!.Projection.TilesToScreen(x, y).ToVector2(); // !: drawn once shown

    // A point of the map in milli-tiles, projected.
    private Vector2 Pixels(int x, int y) => _units!.Projection.MilliTilesToScreen(x, y).ToVector2(); // !: as above

    // A leaf of a piece the unit can't reach, the square `side` tiles a side from (x, y): three strokes across it,
    // level on screen, as the costs' overlay hatches.
    private void Hatched(double x, double y, double side)
    {
        var half = side / 2;
        DrawLine(Point(x, y + half), Point(x + half, y), Hatch, -1);
        DrawLine(Point(x, y + side), Point(x + side, y), Hatch, -1);
        DrawLine(Point(x + half, y + side), Point(x + side, y + half), Hatch, -1);
    }
#endif
}
