using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// A point of the map, in milli-tiles, a thousand to a tile: where a unit or a building stands, or where a
/// <see cref="MoveUnit"/> sends a unit. Its tile is <c>(X / 1000, Y / 1000)</c>. Every <c>mobile</c> unit and every
/// placed building has one; a presenter reads each unit's through a channel of the snapshot,
/// <c>Snapshot.Component&lt;Position&gt;()</c>, and turns it into a point of the screen with <c>Isometric</c>.
/// </summary>
/// <remarks>
/// "Space and the map" in Docs/Architecture.md: integers only, so every machine computes the same points. A building's
/// is the centre of the tile it stands on (decision 508).
/// </remarks>
/// <param name="X">Milli-tiles along the map's x.</param>
/// <param name="Y">Milli-tiles along the map's y.</param>
[State]
public record struct Position(int X, int Y)
{
    /// <summary>
    /// Where a <c>mobile</c> unit is before it's placed: off every map, so never where a placed unit stands. A unit
    /// spawned in play is placed on its first tick; on a map where no tile is one every unit can stand on, it stays
    /// here, and its orders are refused.
    /// </summary>
    /// <remarks>
    /// #108. Messy's start places the units it begins with (decision 412); the walk's pass places one spawned in play
    /// on its first tick, as a starting unit is placed, on one of the two tiles any unit can stand on nearest the
    /// centre, drawn by its id and the tick.
    /// </remarks>
    public static Position Nowhere => new(-1, -1);
}
