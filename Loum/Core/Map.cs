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
/// makes one from its map's costs with <see cref="SystemSetup.Map"/>; the sim owns it and frees it when it's
/// disposed. Two searches answer the same calls, so no game code knows which did: the Mosaic (<see cref="Mosaic"/>)
/// and JPSW (<see cref="GridMap"/>), chosen when the map is made (<see cref="Core.Search"/>). The map is a copy of
/// the costs and never changes: a map that changes makes another, until the Mosaic's edits (m5c).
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

    /// <summary>The most searches of one map that run at once.</summary>
    internal const int MaxSearches = Native.MosaicMaxSearches;

    private protected Map(int width, int height, int kinds, int searches)
    {
        Width = width;
        Height = height;
        Kinds = kinds;
        Searches = searches;
    }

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
    /// True when a route leads from <paramref name="from"/> to <paramref name="goal"/> for kind
    /// <paramref name="kind"/>: what a search would find, known without one, so an order is refused the tick it runs
    /// (decision 374) though its route comes later (decision 415).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A point is off the map, or <paramref name="kind"/> isn't one of the map's.</exception>
    public abstract bool Reaches(int kind, MapPoint from, MapPoint goal);

    /// <summary>
    /// A hash of the tables a route of kind <paramref name="kind"/> depends on (decision 428): what a save holds of
    /// them, and a load compares with what it built. 0 under a search that keeps no such tables
    /// (<see cref="Core.Search.Jpsw"/>, whose grid is its costs): nothing is saved or compared then.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's.</exception>
    public abstract ulong TablesHash(int kind);

    /// <summary>Frees the map, once: its sim's call when it's disposed. A search after it is refused.</summary>
    public abstract void Dispose();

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

    /// <summary>Refuses sides, kinds, costs or searches a map can't be made of: what both searches check alike.</summary>
    private protected static void Check(int width, int height, int kinds, ReadOnlySpan<byte> costs, int searches)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, MaxSide);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, MaxSide);
        ArgumentOutOfRangeException.ThrowIfLessThan(kinds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(kinds, MaxKinds);
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, (long)width * height * kinds, nameof(costs));
        ArgumentOutOfRangeException.ThrowIfLessThan(searches, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(searches, MaxSearches);
    }
}
