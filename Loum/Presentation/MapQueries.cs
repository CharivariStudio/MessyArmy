#if LOUM_NAMES
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// Dev builds only: the waypoints <paramref name="Unit"/> will walk through from where it stands to its goal, for a
/// debug view of its route. Ask it with <c>session.RouteOf(unit)</c>; its answer is a <see cref="RoutePoint"/> per
/// waypoint, the next first and the goal last, none for a unit standing still or one the game doesn't walk. Each
/// waypoint costs a search: ask again for a unit that moved, not for every unit every frame.
/// </summary>
/// <remarks>
/// Decision 517, #381: it was <c>SimSession.Route</c> (#111). Each waypoint is asked as the walk will ask it on
/// reaching the one before (decision 416's next waypoint, a pure function of the map and the two points), so the route
/// is the one the unit walks while no order replaces it, and asking changes nothing.
/// </remarks>
/// <param name="Unit">The unit, by its id: the snapshot's <see cref="Snapshot.IdOf"/> of its slot.</param>
/// <example>
/// The selected unit's route, asked again when it moved and kept while the answer waits:
/// <code source="Docs/Presenter/Snippets/Queries/RouteOf.cs" region="Ask" lang="csharp"/>
/// </example>
[DevOnly]
public readonly record struct RouteOf(SimId Unit) : IQuery<RoutePoint>;

/// <summary>Dev builds only: a waypoint of a unit's route, <see cref="RouteOf"/>'s answer, in milli-tiles.</summary>
/// <param name="X">Along x, in milli-tiles: <see cref="Space.Tiles(int)"/> gives it in tiles.</param>
/// <param name="Y">Along y, in milli-tiles.</param>
public readonly record struct RoutePoint(int X, int Y);

/// <summary>
/// Dev builds only: what crossing each tile of the map costs one route kind, for a debug view that shades the tiles by
/// their cost. Ask it with <c>session.CostsOf(kind)</c>; its answer is a <see cref="TileCost"/> per tile, row by row,
/// none for a route kind the map hasn't. Keep it in a <see cref="MapCosts"/> to draw it in later frames, and ask again
/// when <see cref="SnapshotMap.Edits"/> changed.
/// </summary>
/// <remarks>
/// Decision 517, #381: it was <c>SimSession.Costs</c> (#111, decision 506). A tile the kind can't cross at all costs 0:
/// one a footprint or its body's radius closes every sub-tile of (decisions 460 and 474), or, under JPSW, one a
/// footprint cuts (decision 433).
/// </remarks>
/// <param name="Kind">
/// The route kind, a kind of movement with a body or a point, by its place in <see cref="MapFacts.RouteKinds"/>.
/// </param>
/// <example>
/// The costs asked again after an edit of the map, and kept to draw:
/// <code source="Docs/Presenter/Snippets/Queries/CostsOf.cs" region="Ask" lang="csharp"/>
/// </example>
[DevOnly]
public readonly record struct CostsOf(int Kind) : IQuery<TileCost>;

/// <summary>
/// Dev builds only: what crossing one tile costs a route kind, <see cref="CostsOf"/>'s answer, and the parts of it the
/// kind's body is too large to reach.
/// </summary>
/// <param name="X">The tile's column, from 0.</param>
/// <param name="Y">The tile's row, from 0.</param>
/// <param name="Cost">
/// What crossing it costs; 0 where the kind can't cross it at all: a terrain it doesn't cross, a tile the objects
/// standing on it, or the kind's body, leave no way through, and under the JPSW search any tile an object's footprint
/// cuts.
/// </param>
/// <param name="Closed">
/// The sub-tiles the kind's body is too large to reach, near what it can't cross, as a footprint's masks hold a tile's
/// sub-tiles (<see cref="MapFacts.Footprint"/>): every one of a tile it can't reach at all, and none that objects'
/// footprints block already; 0 when the body closes none of it.
/// </param>
public readonly record struct TileCost(int X, int Y, int Cost, ulong Closed);

/// <summary>
/// Dev builds only: how the map is cut into pieces for route searches, for one route kind, for a debug view that draws
/// them. Under the default search, the Mosaic, the map is cut into pieces, each a stretch of tiles of one cost within a
/// square of <see cref="MapStructure.StorageSide"/> tiles a side, and a route goes from piece to piece through
/// portals (<see cref="PortalsOf"/>). Ask it with <c>session.PiecesOf(kind)</c>; its answer is a <see cref="MapLeaf"/>
/// per leaf, the least part of the map a piece holds: a tile, or each sub-tile of a tile an object's footprint cuts.
/// None under the JPSW search, which has the tile grid alone, and none for a route kind the map hasn't. Keep it in a
/// <see cref="MapStructure"/> to draw it in later frames, and ask again when <see cref="SnapshotMap.Edits"/> changed.
/// </summary>
/// <remarks>
/// Decision 517, #381: with <see cref="PortalsOf"/>, it was <c>SimSession.Structure</c> (decision 434). JPSW, decision
/// 433; sub-tiles, m5b and decision 445; a map edited in play, decision 432.
/// </remarks>
/// <param name="Kind">
/// The route kind, a kind of movement with a body or a point, by its place in <see cref="MapFacts.RouteKinds"/>.
/// </param>
/// <example>
/// The structure asked again after an edit of the map, its two answers kept together to draw:
/// <code source="Docs/Presenter/Snippets/Queries/PiecesOf.cs" region="Ask" lang="csharp"/>
/// </example>
[DevOnly]
public readonly record struct PiecesOf(int Kind) : IQuery<MapLeaf>;

/// <summary>
/// Dev builds only: one leaf of the map's pieces, <see cref="PiecesOf"/>'s answer: a whole tile, or one sub-tile of a
/// tile an object's footprint cuts, with the piece it's in and what crossing it costs.
/// </summary>
/// <param name="X">Its tile's column, from 0.</param>
/// <param name="Y">Its tile's row, from 0.</param>
/// <param name="Sub">
/// Its place among its tile's sub-tiles, row by row, from 0 below <see cref="MapFacts.SubTiles"/> squared; -1 for a
/// whole tile, its tile's one leaf.
/// </param>
/// <param name="Piece">The piece it's in, by its number, from 0; -1 where the kind doesn't cross it.</param>
/// <param name="Cost">What crossing it costs the kind, a piece being of one cost; 0 where it doesn't cross it.</param>
public readonly record struct MapLeaf(int X, int Y, int Sub, int Piece, int Cost);

/// <summary>
/// Dev builds only: the portals between the map's pieces (<see cref="PiecesOf"/>), for one route kind, for a debug view
/// that draws them: each the step a route takes from one piece to the next. Ask it with
/// <c>session.PortalsOf(kind)</c>, in the frame you ask <see cref="PiecesOf"/>; its answer is a
/// <see cref="MapPortal"/> per portal, none under the JPSW search and for a route kind the map hasn't.
/// </summary>
/// <remarks>Decision 517, #381: with <see cref="PiecesOf"/>, <c>SimSession.Structure</c>; decision 427.</remarks>
/// <param name="Kind">
/// The route kind, a kind of movement with a body or a point, by its place in <see cref="MapFacts.RouteKinds"/>.
/// </param>
/// <example>
/// Asked beside <see cref="PiecesOf"/>, both answers kept together:
/// <code source="Docs/Presenter/Snippets/Queries/PiecesOf.cs" region="Ask" lang="csharp"/>
/// </example>
[DevOnly]
public readonly record struct PortalsOf(int Kind) : IQuery<MapPortal>;

/// <summary>
/// Dev builds only: a portal of the map's routes, <see cref="PortalsOf"/>'s answer: the step a route takes from one
/// piece to the next, by the centres of the two leaves on either side, in milli-tiles. A leaf is a tile, or a sub-tile
/// of a tile an object's footprint cuts, its centre floored to the milli-tile.
/// </summary>
/// <remarks>Decision 427; sub-tiles, m5b. The from side is the lower leaf of the two, the to side the higher.</remarks>
/// <param name="FromX">The centre of the leaf on one side, along x.</param>
/// <param name="FromY">The centre of the leaf on one side, along y.</param>
/// <param name="ToX">The centre of the leaf on the other side, along x.</param>
/// <param name="ToY">The centre of the leaf on the other side, along y.</param>
public readonly record struct MapPortal(int FromX, int FromY, int ToX, int ToY);

/// <summary>
/// Dev builds only: <paramref name="Unit"/>'s whole route over the map's pieces, for a debug view: where it stands, its
/// next waypoint, then each turn of its route to its goal, each point saying whether the route crosses a portal to
/// reach it. Ask it with <c>session.ChainOf(unit)</c>, with <see cref="ReachOf"/> and <see cref="BoxOf"/> for the rest
/// of the picture; its answer is a <see cref="ChainPoint"/> per point, the goal last: only where it stands for a unit
/// standing still, none for one the game doesn't walk. It costs a search: ask again when the unit moved, not every
/// frame.
/// </summary>
/// <remarks>
/// Decision 517, #381: with <see cref="ReachOf"/> and <see cref="BoxOf"/>, it was <c>SimSession.Chain</c> (decision
/// 434). The route past the next waypoint is every leg the map's search gives from there. Under the JPSW search, and
/// on a map a load made smaller than where the unit stands, no point crosses a portal.
/// </remarks>
/// <param name="Unit">The unit, by its id: the snapshot's <see cref="Snapshot.IdOf"/> of its slot.</param>
/// <example>
/// The selected unit's chain, what it reaches and its box, asked again when it moved and kept together:
/// <code source="Docs/Presenter/Snippets/Queries/ChainOf.cs" region="Ask" lang="csharp"/>
/// </example>
[DevOnly]
public readonly record struct ChainOf(SimId Unit) : IQuery<ChainPoint>;

/// <summary>Dev builds only: a point of a unit's chain, <see cref="ChainOf"/>'s answer, in milli-tiles.</summary>
/// <param name="X">Along x, in milli-tiles.</param>
/// <param name="Y">Along y, in milli-tiles.</param>
/// <param name="Crosses">
/// True when the route crosses a portal from the point before to this one. The points before the first such one are the
/// leg the unit walks now.
/// </param>
public readonly record struct ChainPoint(int X, int Y, bool Crosses);

/// <summary>
/// Dev builds only: whether <paramref name="Unit"/> can reach each of the map's pieces, of its own route kind, for a
/// debug view that marks those it can't. Ask it with <c>session.ReachOf(unit)</c>, in the frame you ask
/// <see cref="PiecesOf"/> for the unit's route kind; its answer is a <see cref="bool"/> per piece, by the piece's
/// number, from 0, true where the unit reaches it. None under the JPSW search, which has no piece, and for a unit the
/// game doesn't walk.
/// </summary>
/// <remarks>
/// Decision 517, #381: with <see cref="ChainOf"/> and <see cref="BoxOf"/>, it was <c>SimSession.Chain</c> (decision
/// 434). A piece is asked by a point inside it, its first leaf's centre.
/// </remarks>
/// <param name="Unit">The unit, by its id: the snapshot's <see cref="Snapshot.IdOf"/> of its slot.</param>
/// <example>
/// Asked beside the unit's chain, the answers kept together:
/// <code source="Docs/Presenter/Snippets/Queries/ChainOf.cs" region="Ask" lang="csharp"/>
/// </example>
[DevOnly]
public readonly record struct ReachOf(SimId Unit) : IQuery<bool>;

/// <summary>
/// Dev builds only: the box of tiles <paramref name="Unit"/>'s route from its next waypoint was searched in, when, near
/// its goal, it took the cheapest route in that box rather than one through the portals
/// (<see cref="MapStructure.BoxHalf"/>). Ask it with <c>session.BoxOf(unit)</c>; its answer is that one
/// <see cref="MapBox"/>, or none: a route through the portals, a unit whose next waypoint is its goal, the JPSW
/// search, and a unit the game doesn't walk.
/// </summary>
/// <remarks>
/// Decision 517, #381: with <see cref="ChainOf"/> and <see cref="ReachOf"/>, it was <c>SimSession.Chain</c>. Decisions
/// 436 and 447.
/// </remarks>
/// <param name="Unit">The unit, by its id: the snapshot's <see cref="Snapshot.IdOf"/> of its slot.</param>
/// <example>
/// Asked beside the unit's chain, the answers kept together:
/// <code source="Docs/Presenter/Snippets/Queries/ChainOf.cs" region="Ask" lang="csharp"/>
/// </example>
[DevOnly]
public readonly record struct BoxOf(SimId Unit) : IQuery<MapBox>;

/// <summary>
/// Dev builds only: a box of the map's tiles, its first and last column and row, both inside it: where a short route
/// was searched, <see cref="BoxOf"/>'s answer.
/// </summary>
/// <param name="Left">Its first column.</param>
/// <param name="Top">Its first row.</param>
/// <param name="Right">Its last column.</param>
/// <param name="Bottom">Its last row.</param>
public readonly record struct MapBox(int Left, int Top, int Right, int Bottom);
#endif
