#if LOUM_NAMES
namespace Loum.Core;

/// <summary>
/// A game's system that can say a unit's route (#111): dev builds only, for a presenter's debug view, so a release
/// presenter can't depend on it. A route is what the unit's walk will ask, asked now: its next waypoint first and its
/// goal last, each the answer the walk will get at the one before, the search being a pure function of the map and
/// the two points (decision 416). Asking changes nothing in the sim. A game has one system giving routes: the sim asks
/// the first in Add order.
/// </summary>
/// <remarks>Decision 517: Loum's <c>RouteOf</c> query answers from it, so its points are the map's.</remarks>
public interface IRouteSource
{
    /// <summary>
    /// Adds to <paramref name="waypoints"/> the route <paramref name="unit"/> walks from where it stands, in
    /// milli-tiles: its next waypoint first, its goal last; nothing when it stands still. Between two ticks, on the
    /// sim's thread; writes nothing.
    /// </summary>
    /// <returns>False when no unit the system walks has that id: nothing added.</returns>
    bool Route(SimId unit, List<MapPoint> waypoints);
}

/// <summary>
/// A game's system that walks units on a <see cref="Map"/> and can show it (decision 434): dev builds only, for a
/// presenter's view of the routes' structure, so a release presenter can't depend on it. Asking changes nothing in
/// the sim. A game has one such system: the sim asks the first in Add order.
/// </summary>
public interface IMapSource
{
    /// <summary>The map its units' routes are searched on; null when it has none, its data listing no kind of movement.</summary>
    Map? Routes { get; }

    /// <summary>
    /// How <paramref name="unit"/> walks: its kind of movement, by its place among the map's, where it stands, the
    /// point its route goes on from, its next waypoint, and its goal, each where it stands when it stands still.
    /// Between two ticks, on the sim's thread; writes nothing.
    /// </summary>
    /// <returns>False when no unit the system walks has that id.</returns>
    bool Walker(SimId unit, out int kind, out MapPoint at, out MapPoint waypoint, out MapPoint goal);

    /// <summary>
    /// What crossing each tile of <see cref="Routes"/> costs the route kind at place <paramref name="kind"/>, one of its
    /// kinds, for a debug view of the costs (#111, decision 506): each tile's cost, row by row, into
    /// <paramref name="costs"/>, 0 where it can't cross it; each tile whose sub-tiles its body's radius closes, by its
    /// place row by row, with them, into <paramref name="closed"/> (decision 474). Between two ticks, on the sim's
    /// thread; writes nothing.
    /// </summary>
    void Costs(int kind, Span<byte> costs, List<(int Tile, ulong Closed)> closed);
}

public sealed partial class Sim
{
    /// <summary>
    /// The game's system that walks units on a map (<see cref="IMapSource"/>), for a presenter's debug view (decision
    /// 434): the first in Add order. Dev builds only. Read from a query's handler, which the sim calls between two
    /// ticks, on its thread (decision 517).
    /// </summary>
    /// <exception cref="InvalidOperationException">No system of the game walks units on a map.</exception>
    internal IMapSource MapSource =>
        FirstSystem<IMapSource>()
        ?? throw new InvalidOperationException(
            "No system of the game walks units on a map: implement IMapSource on the one that does."
        );

    /// <summary>
    /// The game's system that gives units' routes (<see cref="IRouteSource"/>, #111): the first in Add order. Dev
    /// builds only. Read from a query's handler, as <see cref="MapSource"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">No system of the game gives routes.</exception>
    internal IRouteSource RouteSource =>
        FirstSystem<IRouteSource>()
        ?? throw new InvalidOperationException(
            "No system of the game gives routes: implement IRouteSource on the one that walks units."
        );

    // The first system that is a T, in Add order; none when no system is.
    private T? FirstSystem<T>()
        where T : class
    {
        foreach (var system in _systems)
        {
            if (system is T found)
                return found;
        }
        return null;
    }
}
#endif
