#if LOUM_NAMES
using System.Diagnostics.CodeAnalysis;
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// Answers the debug views' questions of the map and its walkers (decision 517, #381): <see cref="RouteOf"/> from the
/// game's <see cref="IRouteSource"/>, and <see cref="CostsOf"/>, <see cref="PiecesOf"/>, <see cref="PortalsOf"/>,
/// <see cref="ChainOf"/>, <see cref="ReachOf"/> and <see cref="BoxOf"/> from its <see cref="IMapSource"/> and the map
/// it searches. Loum's own, added by the session as it starts, since the questions are the presenter's and the map and
/// its searches are Loum's. Dev builds only, as the views that ask. Its buffers grow to the largest answer and are
/// kept, so answering allocates nothing once grown.
/// </summary>
internal sealed class MapAnswers(Sim sim)
    : IQueryHandler<RouteOf, RoutePoint>,
        IQueryHandler<CostsOf, TileCost>,
        IQueryHandler<PiecesOf, MapLeaf>,
        IQueryHandler<PortalsOf, MapPortal>,
        IQueryHandler<ChainOf, ChainPoint>,
        IQueryHandler<ReachOf, bool>,
        IQueryHandler<BoxOf, MapBox>
{
    private readonly List<MapPoint> _waypoints = [];
    private readonly List<(int Tile, ulong Closed)> _closedTiles = [];
    private readonly List<(MapPoint From, MapPoint To)> _portals = [];
    private readonly List<MapPoint> _chain = [];
    private readonly List<bool> _crosses = []; // by the chain's points: whether a portal is crossed to each
    private readonly MapStructure _structure = new(); // the map's, filled for each ask that needs its pieces
    private byte[] _costs = [];
    private ulong[] _closed = [];
    private MapPoint[] _route = new MapPoint[64]; // a leg's turns, grown once to the longest asked
    private int[] _numbers = new int[129]; // the search's own numbers for them, twice as many and one
    private (Map? Map, int Kind, long Tick) _filled = (null, -1, -1); // what `_structure` holds the pieces of

    /// <summary>Adds every one of its answers to <paramref name="sim"/>, but those it has already.</summary>
    public static void AddTo(Sim sim)
    {
        var answers = new MapAnswers(sim);
        Add<RouteOf, RoutePoint>(sim, answers);
        Add<CostsOf, TileCost>(sim, answers);
        Add<PiecesOf, MapLeaf>(sim, answers);
        Add<PortalsOf, MapPortal>(sim, answers);
        Add<ChainOf, ChainPoint>(sim, answers);
        Add<ReachOf, bool>(sim, answers);
        Add<BoxOf, MapBox>(sim, answers);
    }

    // The handler of TQuery, unless the sim has one.
    private static void Add<TQuery, TAnswer>(Sim sim, IQueryHandler<TQuery, TAnswer> handler)
        where TQuery : unmanaged, IQuery<TAnswer>
        where TAnswer : unmanaged
    {
        if (!sim.Answers<TQuery>())
            sim.AddAnswer(handler);
    }

    /// <inheritdoc/>
    public void Answer(in RouteOf query, Answer<RoutePoint> answer)
    {
        _waypoints.Clear();
        if (!sim.RouteSource.Route(query.Unit, _waypoints))
            return;
        foreach (var waypoint in _waypoints)
            answer.Add(new RoutePoint(waypoint.X, waypoint.Y));
    }

    /// <inheritdoc/>
    public void Answer(in CostsOf query, Answer<TileCost> answer)
    {
        var source = sim.MapSource;
        if (source.Routes is not { } map || (uint)query.Kind >= (uint)map.Kinds)
            return;
        var tiles = map.Width * map.Height;
        if (_costs.Length < tiles)
            (_costs, _closed) = (new byte[tiles], new ulong[tiles]);
        _closedTiles.Clear();
        source.Costs(query.Kind, _costs.AsSpan(0, tiles), _closedTiles);
        _closed.AsSpan(0, tiles).Clear();
        foreach (var (tile, closed) in _closedTiles)
            _closed[tile] = closed;
        for (var tile = 0; tile < tiles; tile++)
            answer.Add(new TileCost(tile % map.Width, tile / map.Width, _costs[tile], _closed[tile]));
    }

    /// <inheritdoc/>
    public void Answer(in PiecesOf query, Answer<MapLeaf> answer)
    {
        if (sim.MapSource.Routes is not Mosaic map || (uint)query.Kind >= (uint)map.Kinds)
            return; // none under JPSW, which has no piece
        Fill(map, query.Kind);
        for (var y = 0; y < map.Height; y++)
        {
            for (var x = 0; x < map.Width; x++)
            {
                var leaves = _structure.Leaves(x, y);
                if (leaves == 1)
                {
                    answer.Add(new MapLeaf(x, y, -1, _structure.Piece(x, y), _structure.Cost(x, y)));
                    continue;
                }
                for (var sub = 0; sub < leaves; sub++)
                    answer.Add(new MapLeaf(x, y, sub, _structure.LeafPiece(x, y, sub), _structure.LeafCost(x, y, sub)));
            }
        }
    }

    /// <inheritdoc/>
    public void Answer(in PortalsOf query, Answer<MapPortal> answer)
    {
        if (sim.MapSource.Routes is not Mosaic map || (uint)query.Kind >= (uint)map.Kinds)
            return;
        map.Portals(query.Kind, _portals);
        foreach (var (from, to) in _portals)
            answer.Add(new MapPortal(from.X, from.Y, to.X, to.Y));
    }

    /// <inheritdoc/>
    public void Answer(in ChainOf query, Answer<ChainPoint> answer)
    {
        if (!Walker(query.Unit, out var map, out var kind, out var at, out var next, out var goal))
            return;
        _chain.Clear();
        _crosses.Clear();
        _chain.Add(at);
        // A kind the map hasn't, or off a map a load made smaller: it stands where it is.
        if (Holds(map, kind, at, next, goal))
        {
            if (next != at)
                _chain.Add(next);
            if (next != goal)
                Route(map, kind, next, goal);
            if (map is Mosaic mosaic)
                Cross(mosaic, kind, at, next, goal);
        }
        for (var i = 0; i < _chain.Count; i++)
            answer.Add(new ChainPoint(_chain[i].X, _chain[i].Y, i < _crosses.Count && _crosses[i]));
    }

    /// <inheritdoc/>
    public void Answer(in ReachOf query, Answer<bool> answer)
    {
        if (
            !Walker(query.Unit, out var map, out var kind, out var at, out var next, out var goal)
            || map is not Mosaic mosaic
            || !Holds(map, kind, at, next, goal)
        )
        {
            return; // none under JPSW, which has no piece
        }
        Fill(mosaic, kind);
        for (var piece = 0; piece < _structure.PieceCount; piece++)
        {
            var (x, y) = _structure.Inside(piece);
            answer.Add(map.Reaches(kind, at, new MapPoint(x, y)));
        }
    }

    /// <inheritdoc/>
    public void Answer(in BoxOf query, Answer<MapBox> answer)
    {
        if (
            Walker(query.Unit, out var map, out var kind, out var at, out var next, out var goal)
            && Holds(map, kind, at, next, goal)
            && Box(map, kind, next, goal) is { } box
        )
        {
            answer.Add(box);
        }
    }

    // How `unit` walks, and the map it walks on: false when the game has no map, or walks no unit with that id.
    private bool Walker(
        SimId unit,
        [NotNullWhen(true)] out Map? map,
        out int kind,
        out MapPoint at,
        out MapPoint next,
        out MapPoint goal
    )
    {
        var source = sim.MapSource;
        map = source.Routes;
        (kind, at, next, goal) = (0, default, default, default);
        return map is not null && source.Walker(unit, out kind, out at, out next, out goal);
    }

    // `_structure` filled with the pieces of `map`'s route kind `kind`, unless it holds them already: a map changes in
    // a tick alone, and a load or a reload makes another, so the same map, kind and tick are the same pieces. A unit's
    // chain and its reach, asked together each tick it moves, read the map's pieces once.
    private void Fill(Map map, int kind)
    {
        var tick = sim.Tick;
        if (_filled == (map, kind, tick))
            return;
        _structure.Fill(map, kind);
        _filled = (map, kind, tick);
    }

    // True when the map has the kind and holds the three points: a load may have made it smaller.
    private static bool Holds(Map map, int kind, MapPoint at, MapPoint next, MapPoint goal) =>
        (uint)kind < (uint)map.Kinds && map.Holds(at) && map.Holds(next) && map.Holds(goal);

    // The route from `next` to `goal`, every leg's turns, added to the chain.
    private void Route(Map map, int kind, MapPoint next, MapPoint goal)
    {
        var count = map.Route(kind, next, goal, _route, _numbers, out _);
        if (count > _route.Length)
        {
            (_route, _numbers) = (new MapPoint[count], new int[(count * 2) + 1]);
            count = map.Route(kind, next, goal, _route, _numbers, out _);
        }
        foreach (var point in _route.AsSpan(0, count))
            _chain.Add(point);
    }

    // The box the route from the next waypoint was searched in (decision 447), when it was: asked as the route was, so
    // the same answer. None for the leg walked now alone, whose answer was asked from wherever the unit last asked,
    // which the walk doesn't keep.
    private static MapBox? Box(Map map, int kind, MapPoint next, MapPoint goal) =>
        next != goal && map is Mosaic mosaic && mosaic.Box(kind, next, goal) is { } box
            ? new MapBox(box.Left, box.Top, box.Right, box.Bottom)
            : null;

    // Which of the chain's points a portal is crossed to. A portal is crossed between two turns of two pieces: its two
    // sides are turns whichever way the route goes on (loum_mosaic.h). The box's route crosses none, going from leaf to
    // leaf, from the next waypoint on. The leg walked now, to it, was answered from wherever the unit last asked: it
    // crosses a portal when it's a portal's step, from one of its sides to the other.
    private void Cross(Mosaic map, int kind, MapPoint at, MapPoint next, MapPoint goal)
    {
        Fill(map, kind);
        var boxed = Box(map, kind, next, goal) is not null;
        for (var i = 0; i < _chain.Count; i++)
            _crosses.Add(false);
        for (var i = 1; i < _chain.Count; i++)
        {
            if (Piece(_chain[i - 1]) == Piece(_chain[i]))
                continue;
            var walkedNow = i == 1 && next != at;
            if (!boxed || (walkedNow && IsPortal(_chain[0], _chain[1])))
                _crosses[i] = true;
            else if (!walkedNow)
                break; // the box's route, past the leg walked now
        }
    }

    // The piece of the leaf a point is on.
    private int Piece(MapPoint point) => _structure.PieceAt(point.X, point.Y);

    // True when the leaves of two points in milli-tiles are a portal's two, either way: a tile, or a sub-tile on a
    // tile a footprint cuts (m5b).
    private bool IsPortal(MapPoint one, MapPoint other)
    {
        var (a, b) = (_structure.LeafAt(one.X, one.Y), _structure.LeafAt(other.X, other.Y));
        var portals = _structure.Portals;
        for (var i = 0; i < portals.Count; i++) // by place: a foreach over the list's interface would allocate
        {
            var portal = portals[i];
            var (from, to) = (_structure.LeafAt(portal.FromX, portal.FromY), _structure.LeafAt(portal.ToX, portal.ToY));
            if ((from, to) == (a, b) || (from, to) == (b, a))
                return true;
        }
        return false;
    }
}
#endif
