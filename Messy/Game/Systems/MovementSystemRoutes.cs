#if LOUM_NAMES
using Loum.Core;

namespace Messy.Game.Systems;

/// <summary>
/// The walk's routes for a presenter's debug view (#111), dev builds only: a unit's waypoints asked now, from its
/// next to its goal, each as the walk will ask it on reaching the one before (a pure function of the map and the two
/// points), its turns' wraps and cuts among them (decisions 468, 470 and 471), so the route is the one it walks while no
/// order replaces it,
/// under either search (decision 433). And the map those routes are searched on, with how a unit walks it, for the view
/// of its structure (decision 434, <see cref="IMapSource"/>). Nothing is written.
/// </summary>
internal sealed partial class MovementSystem : IRouteSource<Position>, IMapSource
{
    /// <inheritdoc/>
    public Map? Routes => _ways;

    /// <inheritdoc/>
    public bool Walker(SimId unit, out int kind, out MapPoint at, out MapPoint waypoint, out MapPoint goal)
    {
        foreach (var chunk in _walkers.Chunks)
        {
            var units = chunk.SimId;
            for (var row = 0; row < units.Length; row++)
            {
                if (units[row] != unit)
                    continue;
                var walk = chunk.Walk[row];
                kind = chunk.Mobile[row].Kind;
                at = Point(chunk.Position[row]);
                // Standing, every point of its walk is where it stands (`Standing`).
                waypoint = Point(walk.Next);
                goal = Point(walk.Goal);
                return true;
            }
        }
        (kind, at, waypoint, goal) = (0, default, default, default);
        return false;
    }

    /// <inheritdoc/>
    public int Costs(int kind, Span<byte> costs, List<(int Tile, ulong Closed)> closed)
    {
        ArgumentNullException.ThrowIfNull(closed);
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, _map.Size * _map.Size, nameof(costs));
        for (var y = 0; y < _map.Size; y++)
        {
            for (var x = 0; x < _map.Size; x++)
            {
                costs[(y * _map.Size) + x] = (byte)_map.Cost(kind, x, y);
                if (_map.Closed(kind, x, y) is var mask and not 0)
                    closed.Add(((y * _map.Size) + x, mask));
            }
        }
        var dearest = 0;
        for (var terrain = 0; terrain < _map.Terrains.Count; terrain++)
            dearest = Math.Max(dearest, _map.Terrains.Cost(kind, terrain));
        return dearest;
    }

    /// <inheritdoc/>
    public bool Route(SimId unit, List<Position> waypoints)
    {
        ArgumentNullException.ThrowIfNull(waypoints);
        foreach (var chunk in _walkers.Chunks)
        {
            var units = chunk.SimId;
            for (var row = 0; row < units.Length; row++)
            {
                if (units[row] != unit)
                    continue;
                Trace(chunk.Walk[row], chunk.Mobile[row], waypoints);
                return true;
            }
        }
        return false;
    }

    // The waypoints of `walk`, a unit's of `mobile`'s kind and speed: its next and the points it holds after it
    // (decision 469), then each the walk asks at the one before, pulled straight as the walk pulls it (decision 420's
    // note), its turns wrapped and cut as the walk wraps and cuts them (decisions 468, 470 and 471), until its goal; until a waypoint no route leaves, where the walk
    // would stand. None when it stands on its goal; waiting on a waypoint for the way on (decision 415), that point
    // first, then the way it will be given.
    private void Trace(in Walk walk, in Mobile mobile, List<Position> waypoints)
    {
        if (walk.Left == 0 && walk.Next == walk.Goal)
            return; // standing
        waypoints.Add(walk.Next);
        for (var place = 1; place <= Math.Min(walk.CutsLeft, 3); place++)
            waypoints.Add(CutPoint(walk, place));
        var at = AskedFrom(walk);
        // A waypoint is a tile the route stops or turns at, a cut's points at most four for a turn, and a cheapest
        // route crosses a tile once: a bound, not a limit any route reaches.
        var most = (long)_map.Size * _map.Size * TurnCuts.MostPoints;
        Span<MapPoint> turns = stackalloc MapPoint[MostTurns];
        Span<Position> way = stackalloc Position[TurnCuts.MostPoints];
        while (at != walk.Goal && waypoints.Count <= most)
        {
            var count = Turns(default, at, walk.Goal, mobile.Kind, turns);
            var points = count == 0 ? 0 : Way(at, walk.Goal, mobile, turns[..count], way);
            if (points == 0 || way[0] == at)
                return;
            for (var i = 0; i < points; i++)
                waypoints.Add(way[i]);
            at = way[points - 1];
        }
    }
}
#endif
