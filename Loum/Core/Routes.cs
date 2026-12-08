#if LOUM_NAMES
namespace Loum.Core;

/// <summary>
/// A game's system that can say a unit's route (#111): dev builds only, for a presenter's debug view, so a release
/// presenter can't depend on it. A route is what the unit's walk will ask, asked now: its next waypoint first and its
/// goal last, each the answer the walk will get at the one before, the search being a pure function of the map and
/// the two points (decision 416). Asking changes nothing in the sim. A game has one system giving routes of a kind
/// of point: the sim asks the first in Add order.
/// </summary>
/// <typeparam name="TPoint">The game's point, a <c>Position</c> in milli-tiles for Messy.</typeparam>
public interface IRouteSource<TPoint>
    where TPoint : unmanaged
{
    /// <summary>
    /// Adds to <paramref name="waypoints"/> the route <paramref name="unit"/> walks from where it stands: its next
    /// waypoint first, its goal last; nothing when it stands still. Between two ticks, on the sim's thread; writes
    /// nothing.
    /// </summary>
    /// <returns>False when no unit the system walks has that id: nothing added.</returns>
    bool Route(SimId unit, List<TPoint> waypoints);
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
    /// place row by row, with them, into <paramref name="closed"/> (decision 474); and the dearest any terrain costs it,
    /// returned. Between two ticks, on the sim's thread; writes nothing.
    /// </summary>
    int Costs(int kind, Span<byte> costs, List<(int Tile, ulong Closed)> closed);
}

public sealed partial class Sim
{
    /// <summary>
    /// Runs <paramref name="read"/> on the game's system that walks units on a map (<see cref="IMapSource"/>), for a
    /// presenter's debug view (decision 434). Dev builds only. Between two ticks, on the sim's thread, like
    /// <see cref="Send{T}"/>: never during one.
    /// </summary>
    /// <exception cref="InvalidOperationException">No system of the game walks units on a map; or the sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    internal TResult Mapped<TResult>(Func<IMapSource, TResult> read)
    {
        Claim();
        try
        {
            foreach (var system in _systems)
            {
                if (system is IMapSource source)
                    return read(source);
            }
            throw new InvalidOperationException(
                "No system of the game walks units on a map: implement IMapSource on the one that does."
            );
        }
        finally
        {
            Release();
        }
    }

    /// <summary>
    /// Fills <paramref name="waypoints"/> with <paramref name="unit"/>'s route (#111), asked of the game's system that
    /// gives routes of <typeparamref name="TPoint"/> (<see cref="IRouteSource{TPoint}"/>). Dev builds only. Between
    /// two ticks, on the sim's thread, like <see cref="Send{T}"/>: never during one.
    /// </summary>
    /// <returns>False when the system walks no unit with that id: <paramref name="waypoints"/> left empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="waypoints"/> is null.</exception>
    /// <exception cref="InvalidOperationException">No system of the game gives such routes; or the sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    internal bool Route<TPoint>(SimId unit, List<TPoint> waypoints)
        where TPoint : unmanaged
    {
        ArgumentNullException.ThrowIfNull(waypoints);
        Claim();
        try
        {
            waypoints.Clear();
            foreach (var system in _systems)
            {
                if (system is IRouteSource<TPoint> source)
                    return source.Route(unit, waypoints);
            }
            throw new InvalidOperationException(
                $"No system of the game gives routes of {typeof(TPoint).Name}: implement IRouteSource<{typeof(TPoint).Name}> on the one that walks units."
            );
        }
        finally
        {
            Release();
        }
    }
}
#endif
