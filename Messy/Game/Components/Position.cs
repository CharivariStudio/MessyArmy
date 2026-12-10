using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// Where a unit is, in milli-tiles ("Space and the map"): integers only, its tile <c>(X / 1000, Y / 1000)</c>. Every
/// <c>mobile</c> unit has one. A presenter reads it through a watcher's query, with the unit's <see cref="SimId"/>.
/// </summary>
/// <param name="X">Milli-tiles along the map's x.</param>
/// <param name="Y">Milli-tiles along the map's y.</param>
[State]
public record struct Position(int X, int Y)
{
    /// <summary>
    /// Where a <c>mobile</c> unit is before it's placed (#108): off every map, so never where a placed unit stands.
    /// Messy's start places the units it begins with (decision 412); the walk's pass places one spawned in play on its
    /// first tick, as a starting unit is placed, on one of the two tiles any unit can stand on nearest the centre, drawn
    /// by its id and the tick; on a map with no such tile it stays here, and its orders are refused.
    /// </summary>
    public static Position Nowhere => new(-1, -1);
}
