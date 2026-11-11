#if LOUM_NAMES
using Loum.Core;

namespace Messy.Game;

/// <summary>
/// The walk's routes for a presenter's debug view (#111), dev builds only: a unit's waypoints asked now, from its
/// next to its goal, each as the walk will ask it on reaching the one before (<see cref="NextWaypoint"/>, a pure
/// function of the map and the two points), so the route is the one it walks while no order replaces it. Nothing is
/// written.
/// </summary>
internal sealed partial class Walking : IRouteSource<Position>
{
    /// <inheritdoc/>
    public bool Route(SimId unit, List<Position> waypoints)
    {
        ArgumentNullException.ThrowIfNull(waypoints);
        foreach (var chunk in _walkers)
        {
            var units = chunk.SimId;
            for (var row = 0; row < units.Length; row++)
            {
                if (units[row] != unit)
                    continue;
                Trace(chunk.Walk[row], chunk.Mobile[row].Moves, waypoints);
                return true;
            }
        }
        return false;
    }

    // The waypoints of `walk`, a unit's of the kind at `moves`: its next, then each the walk asks at the one before,
    // pulled straight as the walk pulls it (decision 420's note), until its goal; until a waypoint no route leaves,
    // where the walk would stand. None when it stands on its goal; waiting on a waypoint for the way on (decision
    // 415), that point first, then the way it will be given.
    private void Trace(in Walk walk, int moves, List<Position> waypoints)
    {
        if (walk.Left == 0 && walk.Next == walk.Goal)
            return; // standing
        var at = walk.Next;
        waypoints.Add(at);
        // A waypoint is a tile the route stops or turns at, and a cheapest route crosses a tile once: a bound, not a
        // limit any route reaches.
        var most = _map.Size * _map.Size;
        while (at != walk.Goal && waypoints.Count <= most)
        {
            if (NextWaypoint(at, walk.Goal, moves) is not { } next || next == at)
                return;
            waypoints.Add(next);
            at = next;
        }
    }
}
#endif
