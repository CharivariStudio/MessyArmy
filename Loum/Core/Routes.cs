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

public sealed partial class Sim
{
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
