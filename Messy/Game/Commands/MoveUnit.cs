using Loum.Core;

namespace Messy.Game;

/// <summary>
/// Sends a unit walking to a point of the map, by the cheapest route there: the player's move order, what a right click
/// sends. It runs at the start of the next tick, and the unit sets off a few ticks later, once its route is found. A
/// point the unit can't stand on (water, a tree's trunk) is moved to the nearest one it can. The order replaces what
/// the unit was doing; a unit busy with something more pressing, as seeing to a need, finishes that first and then
/// walks. An order the sim refuses comes back as a rejection whose reason is a <see cref="MoveRefusal"/>: the unit
/// walks on as it was, though a refusal for the unit itself (<see cref="MoveRefusal.NotMobile"/>,
/// <see cref="MoveRefusal.Unreachable"/>, or <see cref="MoveRefusal.NoWalkableTile"/> when its own kind crosses no
/// tile) has still ended its task, as the last order given. A busy unit's order, followed later, is dropped without a
/// rejection if it can't be followed then.
/// </summary>
/// <remarks>
/// Messy's first command (decision 374), sent through the session: <c>session.Send(new MoveUnit(unit, point))</c>. The
/// point is converted to milli-tiles once, on the clicking machine, so every machine runs the same order. A point on a
/// tile the unit can't cross, a footprint's among them, goes to the nearest one it can (decision 440); the route's
/// first waypoint comes a few ticks later, searched meanwhile (decision 415). A move order is a job on the task layer,
/// replacing the unit's task and waiting under a need (decision 513); one that waited is given when the need ends, as a
/// walk a system sends, whose refusal no one is told. This summary and the parameters are the console's help for
/// <c>move_unit</c>.
/// </remarks>
/// <param name="Unit">The unit, by its id.</param>
/// <param name="To">
/// The point, in milli-tiles, a thousand to a tile; typed in tiles in the console (<c>40,30.5</c>).
/// </param>
[Refusals(typeof(MoveRefusal))]
public readonly record struct MoveUnit(SimId Unit, Position To);

/// <summary>
/// Why the sim refused a <see cref="MoveUnit"/>: its rejection's <see cref="CommandRejected.Reason"/>, as an int. A
/// point off the map is told before any other.
/// </summary>
/// <remarks>
/// <see cref="Unreachable"/> is decision 425's. For <see cref="NotMobile"/>, <see cref="Unreachable"/>, and
/// <see cref="NoWalkableTile"/> when the unit's own kind crosses no tile, the move job the order gave, which replaced
/// the unit's task, ends cancelled (decision 513); the handler's own refusals, <see cref="OffMap"/> and a map no kind
/// crosses, come before any job is given.
/// </remarks>
public enum MoveRefusal
{
    /// <summary>The point is off the map.</summary>
    OffMap = 1,

    /// <summary>
    /// The unit can walk nowhere on this map: no tile is one any unit's kind of movement crosses, or none is one this
    /// unit's crosses (a map all water for a walker).
    /// </summary>
    NoWalkableTile = 2,

    /// <summary>No living unit has that id: it died, or never was.</summary>
    NoSuchUnit = 3,

    /// <summary>The unit can't move: it isn't <c>mobile</c> in the data.</summary>
    NotMobile = 4,

    /// <summary>
    /// No route leads from where the unit stands to the point: it's across water, say, or walled off. The unit walks
    /// on as it was.
    /// </summary>
    Unreachable = 5,
}
