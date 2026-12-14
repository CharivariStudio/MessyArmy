using Loum.Interop;

namespace Loum.Core;

/// <summary>
/// A point of a map, in milli-tiles (<see cref="Map.PerTile"/> a tile): on the tile <c>(X / 1000, Y / 1000)</c>.
/// What a route is asked and answered in (decision 429): a position, never a tile's index.
/// </summary>
/// <param name="X">Milli-tiles along the map's x.</param>
/// <param name="Y">Milli-tiles along the map's y.</param>
public readonly record struct MapPoint(int X, int Y);

/// <summary>Which search answers a <see cref="Map"/>'s routes (decision 433): the switch <c>--search</c> sets.</summary>
public enum Search
{
    /// <summary>The Mosaic (decision 434), the default: the map cut into pieces of one cost, searched over their portals.</summary>
    Mosaic,

    /// <summary>JPSW on the tile grid (decision 420), kept frozen beside the Mosaic to compare the two.</summary>
    Jpsw,
}

/// <summary>
/// A map's routes for each kind of movement (decisions 429 and 433): what a game's walk asks the way on of. A system
/// makes one from its map's costs with <see cref="SystemSetup.Map(int, int, int, ReadOnlySpan{byte}, MapGround, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject}, Search)"/>; the sim owns it and frees it when it's
/// disposed. Two searches answer the same calls, so no game code knows which did: the Mosaic (<see cref="Mosaic"/>)
/// and JPSW (<see cref="GridMap"/>), chosen when the map is made (<see cref="Core.Search"/>). The map is a copy of
/// the costs, and changes only by an edit (decision 432), which a game makes through
/// <see cref="PathSearches.Edit(Map, int, int, int, int, ReadOnlySpan{byte})"/>, in turn with the searches.
/// </summary>
/// <remarks>
/// <para>
/// Positions are points in milli-tiles (<see cref="MapPoint"/>), floored to the tile they're on. A unit steps to any
/// of a tile's eight neighbours, never onto a tile its kind doesn't cross, and never diagonally past one. A straight
/// step costs its two tiles' costs added, times <see cref="Straight"/>; a diagonal step its four tiles' costs added,
/// the two it joins and the two beside it, times <see cref="Diagonal"/>. Whole numbers only: the same map gives the
/// same answer on every build and machine, whatever was searched before.
/// </para>
/// <para>
/// What stands on the map (m5b, <see cref="Ground"/>): under the Mosaic a tile a footprint's mask is set on is its
/// sub-tiles, its blocked ones holes, a point floored to its sub-tile, a step between leaves of two sizes priced by
/// its octile length and each leaf's part at its cost (decision 458), and no step touches a map object's shape grown
/// by its kind's radius (decision 454); under JPSW such a tile is crossed by nothing, whole (decision 433).
/// </para>
/// <para>
/// Any thread may search, <see cref="Searches"/> of them at once (decision 415), each on a state of its own that
/// changes nothing it finds: one more waits for one to end. A refused call throws <see cref="LoumNativeException"/>,
/// as a search does once the map is freed.
/// </para>
/// </remarks>
public abstract class Map : IDisposable
{
    /// <summary>Milli-tiles a tile.</summary>
    public const int PerTile = Native.MosaicMilli;

    /// <summary>The most tiles a map has a side.</summary>
    public const int MaxSide = Native.MosaicMaxSide;

    /// <summary>The most kinds of movement a map holds routes for.</summary>
    public const int MaxKinds = Native.MosaicMaxKinds;

    /// <summary>The most a tile costs to cross; 0 is a tile a kind doesn't cross.</summary>
    public const int MaxCost = Native.PathMaxCost;

    /// <summary>What a straight step's two costs, added, are multiplied by.</summary>
    public const int Straight = Native.PathStraight;

    /// <summary>What a diagonal step's four costs, added, are multiplied by.</summary>
    public const int Diagonal = Native.PathDiagonal;

    /// <summary>
    /// Tiles a side of the squares the Mosaic cuts a map into, its storage tiles (decision 426), what an edit
    /// rebuilds one at a time (decision 432): a game that edits a large rectangle in bands makes them of whole
    /// squares' rows, so each square's tables are rebuilt once.
    /// </summary>
    public const int StorageSide = Native.MosaicTile;

    /// <summary>The most searches of one map that run at once.</summary>
    internal const int MaxSearches = Native.MosaicMaxSearches;

    private protected Map(int width, int height, int kinds, int searches, MapGround ground)
    {
        Width = width;
        Height = height;
        Kinds = kinds;
        Searches = searches;
        Ground = ground;
    }

    /// <summary>What the map's objects are (m5b): their kinds' shapes and the sub-tiles a tile is cut into.</summary>
    public MapGround Ground { get; }

    /// <summary>Tiles a row.</summary>
    public int Width { get; }

    /// <summary>Rows.</summary>
    public int Height { get; }

    /// <summary>How many kinds of movement it holds routes for: a kind is named by its place among them, from 0.</summary>
    public int Kinds { get; }

    /// <summary>Which search answers it.</summary>
    public abstract Search Search { get; }

    /// <summary>How many searches of it run at once (decision 415): the sim's thread's and its path workers'.</summary>
    internal int Searches { get; }

    /// <summary>True when <paramref name="point"/> is on the map.</summary>
    public bool Holds(MapPoint point) =>
        point.X >= 0 && point.Y >= 0 && point.X / PerTile < Width && point.Y / PerTile < Height;

    /// <summary>
    /// The way on for a unit of kind <paramref name="kind"/> at <paramref name="from"/> going to
    /// <paramref name="goal"/> (decision 415): the route's next turns into <paramref name="turns"/>, each a point to
    /// walk straight to from the one before, along a row, a column or a diagonal, the first from the centre of the
    /// tile the unit is on. Each is a tile's centre, but the last of the whole route, which is
    /// <paramref name="goal"/> itself. Returns how many were written: 0 when no route leads there, a tile the kind
    /// doesn't cross at either end among the reasons; 1, the goal, when both points are on one tile. A pure function
    /// of the map, the kind, the two points and how many turns <paramref name="turns"/> holds: a unit that asks again
    /// from a turn it was given walks on, whichever state searched and whatever was searched before.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A point is off the map, or <paramref name="kind"/> isn't one of the map's.</exception>
    /// <exception cref="LoumNativeException">The map is freed.</exception>
    public abstract int WayOn(int kind, MapPoint from, MapPoint goal, Span<MapPoint> turns);

    /// <summary>
    /// The whole route <see cref="WayOn"/> answers the start of, for a debug view and for tests: a walker asks
    /// <see cref="WayOn"/>. Returns how many turns it has, 0 when there's none, <paramref name="goal"/> the last;
    /// <paramref name="points"/> takes the first of them, as many as it holds, so a caller that wants them all asks
    /// again with that much room.
    /// </summary>
    /// <param name="cost">What the route costs, from the centre of the tile it starts on to the centre of the one it ends on; 0 when there's none.</param>
    /// <exception cref="ArgumentOutOfRangeException">A point is off the map, or <paramref name="kind"/> isn't one of the map's.</exception>
    /// <exception cref="LoumNativeException">The map is freed.</exception>
    public abstract int Route(int kind, MapPoint from, MapPoint goal, Span<MapPoint> points, out long cost);

    /// <summary>
    /// <see cref="Route(int, MapPoint, MapPoint, Span{MapPoint}, out long)"/>, its search's numbers in the caller's
    /// <paramref name="numbers"/>, at least twice <paramref name="points"/>' length and one more: a debug view's query
    /// asking long routes again and again allocates nothing (decision 517, #381).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A point is off the map, <paramref name="kind"/> isn't one of the map's, or <paramref name="numbers"/> is too
    /// short.
    /// </exception>
    /// <exception cref="LoumNativeException">The map is freed.</exception>
    internal abstract int Route(
        int kind,
        MapPoint from,
        MapPoint goal,
        Span<MapPoint> points,
        Span<int> numbers,
        out long cost
    );

    /// <summary>
    /// The box the route <see cref="Route(int, MapPoint, MapPoint, Span{MapPoint}, out long)"/> gives was found in
    /// (decisions 436 and 447), its first and last tile each way; null when the route is the portals', or there's none,
    /// and under a search that has no box. A search, as
    /// <see cref="Route(int, MapPoint, MapPoint, Span{MapPoint}, out long)"/>'s: a debug view's and a tool's
    /// (<c>run --orders</c>, decision 491), never the walk's.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A point is off the map, or <paramref name="kind"/> isn't one of the map's.</exception>
    /// <exception cref="LoumNativeException">The map is freed.</exception>
    public virtual (int Left, int Top, int Right, int Bottom)? Box(int kind, MapPoint from, MapPoint goal) => null;

    /// <summary>
    /// True when a route leads from <paramref name="from"/> to <paramref name="goal"/> for kind
    /// <paramref name="kind"/>: what a search would find, known without one, so an order is refused the tick it runs
    /// (decision 374) though its route comes later (decision 415).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A point is off the map, or <paramref name="kind"/> isn't one of the map's.</exception>
    public abstract bool Reaches(int kind, MapPoint from, MapPoint goal);

    /// <summary>
    /// True when a unit of kind <paramref name="kind"/> walks the straight line from <paramref name="from"/> to
    /// <paramref name="onto"/> clear (decision 459): through tiles or, under the Mosaic, leaves its kind crosses alone,
    /// those its two ends are on among them, a line along an edge passing both sides of it and one through a corner
    /// every one round it; and, under the Mosaic, clear of every map object's shape grown by the kind's radius,
    /// touching counting as a cut (decision 454). Exact, in whole numbers. What a walker pulling its route straight
    /// asks of each line; what walking it costs is the walk's own to add up. Allocates nothing.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A point is off the map, or <paramref name="kind"/> isn't one of the map's.</exception>
    /// <exception cref="LoumNativeException">The map is freed.</exception>
    public abstract bool Clear(int kind, MapPoint from, MapPoint onto);

    /// <summary>
    /// A hash of the tables a route of kind <paramref name="kind"/> depends on (decision 428): what a save holds of
    /// them, and a load compares with what it built. 0 under a search that keeps no such tables
    /// (<see cref="Core.Search.Jpsw"/>, whose grid is its costs): nothing is saved or compared then.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's.</exception>
    public abstract ulong TablesHash(int kind);

    /// <summary>
    /// Edits the map (decision 432): the tiles of the rectangle <paramref name="width"/> by <paramref name="height"/>
    /// whose first tile is (<paramref name="left"/>, <paramref name="top"/>) are given <paramref name="costs"/>, a
    /// kind's rectangle after another's, each row by row, as the map was made from a kind's tiles after another's.
    /// From then on every call answers for the map as it now is, as a map made anew from the edited costs would
    /// (decision 430). Loum's alone: a game edits through <see cref="PathSearches.Edit(Map, int, int, int, int, ReadOnlySpan{byte})"/>, which lets no search
    /// asked before run after, nor one asked after run before. No search runs meanwhile: its caller's to see to.
    /// </summary>
    /// <param name="masks">The rectangle's tiles' masks, one a tile, row by row, or none for none of them masked: the rectangle covers every tile whose mask changes (decision 457).</param>
    /// <param name="objects">The map objects standing in the rectangle, by their points, which replace those there.</param>
    /// <exception cref="ArgumentOutOfRangeException">The rectangle isn't whole on the map, the costs aren't one a tile of it and kind, the masks aren't none or one a tile with no bit past <see cref="MapGround.SubTiles"/> squared, or an object stands outside the rectangle or is of no kind of <see cref="Ground"/>'s.</exception>
    /// <exception cref="InsufficientMemoryException">The memory can't be had: the map is then only to be disposed, under the Mosaic every later call that reads its tables throwing this too (<c>loum_mosaic.h</c>), under JPSW no route answered.</exception>
    /// <exception cref="ArgumentException">Under the Mosaic, two route kinds of one kind of movement are given different costs (#228): a map made by <see cref="SystemSetup.Map(int, int, int, ReadOnlySpan{byte}, ReadOnlySpan{int}, MapGround, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject}, Search)"/> crosses each tile at its kind of movement's cost.</exception>
    /// <exception cref="LoumNativeException">The map is freed.</exception>
    internal abstract void Edit(
        int left,
        int top,
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects
    );

    /// <summary>
    /// <see cref="Edit(int, int, int, int, ReadOnlySpan{byte}, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject})"/> of a
    /// rectangle where nothing stands: no mask, no object.
    /// </summary>
    internal void Edit(int left, int top, int width, int height, ReadOnlySpan<byte> costs) =>
        Edit(left, top, width, height, costs, [], []);

    /// <summary>Frees the map, once: its sim's call when it's disposed. A search after it is refused.</summary>
    public abstract void Dispose();

    /// <summary>
    /// Refuses a rectangle that isn't whole on the map, costs that aren't one a tile of it and kind, or masks that
    /// aren't none or one a tile of it as <see cref="Ground"/> has them.
    /// </summary>
    private protected void Check(
        int left,
        int top,
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<ulong> masks
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegative(left);
        ArgumentOutOfRangeException.ThrowIfNegative(top);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, Width - left);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, Height - top);
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, (long)width * height * Kinds, nameof(costs));
        Ground.Check(masks, (long)width * height);
    }

    /// <summary>Refuses a kind that isn't the map's, or a point off it.</summary>
    private protected void Check(int kind, MapPoint from, MapPoint goal)
    {
        Check(kind);
        if (!Holds(from))
            throw new ArgumentOutOfRangeException(nameof(from), from, "The point is off the map.");
        if (!Holds(goal))
            throw new ArgumentOutOfRangeException(nameof(goal), goal, "The point is off the map.");
    }

    /// <summary>Refuses a kind that isn't the map's.</summary>
    private protected void Check(int kind)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(kind);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(kind, Kinds);
    }

    /// <summary>Refuses sides, kinds, costs, masks or searches a map can't be made of: what both searches check alike.</summary>
    private protected static void Check(
        int width,
        int height,
        int kinds,
        ReadOnlySpan<byte> costs,
        int searches,
        MapGround ground,
        ReadOnlySpan<ulong> masks
    )
    {
        ArgumentNullException.ThrowIfNull(ground);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, MaxSide);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, MaxSide);
        ArgumentOutOfRangeException.ThrowIfLessThan(kinds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(kinds, MaxKinds);
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, (long)width * height * kinds, nameof(costs));
        ArgumentOutOfRangeException.ThrowIfLessThan(searches, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(searches, MaxSearches);
        ground.Check(masks, (long)width * height);
    }
}
