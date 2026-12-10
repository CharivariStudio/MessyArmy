using Loum.Core;

namespace Messy.Game;

/// <summary>
/// Messy's first command (decision 374): the player sends <paramref name="Unit"/> to <paramref name="To"/>, the point
/// clicked, in milli-tiles, converted once on the clicking machine. Sent with <c>sim.Send(player, new MoveUnit(...))</c>,
/// it runs first in the next tick: a point on a tile the unit can't cross, a footprint's among them (decision 440),
/// goes to the nearest one it can, and the unit takes the cheapest route there, its first waypoint coming a few ticks
/// later (decision 415); a unit that isn't a
/// living <c>mobile</c> one, a point off the map or one no route leads to is a <see cref="CommandRejected"/> with a
/// <see cref="MoveRefusal"/>, and changes nothing.
/// </summary>
/// <param name="Unit">The unit, by its stable id.</param>
/// <param name="To">The point, in milli-tiles.</param>
[Refusals(typeof(MoveRefusal))]
public readonly record struct MoveUnit(SimId Unit, Position To);

/// <summary>Why a <see cref="MoveUnit"/> was rejected: a <see cref="CommandRejected.Reason"/>, as an int.</summary>
public enum MoveRefusal
{
    /// <summary>The point is off the map.</summary>
    OffMap = 1,

    /// <summary>No tile of the map is walkable: none any kind of movement in use crosses, or none the unit's kind does.</summary>
    NoWalkableTile = 2,

    /// <summary>No living unit has that id.</summary>
    NoSuchUnit = 3,

    /// <summary>The unit isn't <c>mobile</c>.</summary>
    NotMobile = 4,

    /// <summary>No route leads from where the unit stands to the point (decision 425): the unit stays as it was.</summary>
    Unreachable = 5,
}
