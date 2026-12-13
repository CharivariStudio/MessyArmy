using Loum.Core;

namespace Messy.Game.Commands;

/// <summary>
/// Takes a building off the map: its entity gone and its tiles free again. It runs at the start of the next tick. A
/// building placed on that same tick isn't one yet: it stands only once the tick's commands have run. A refused removal
/// comes back as a rejection whose reason is a <see cref="RemoveRefusal"/>, and changes nothing.
/// </summary>
/// <remarks>
/// #280. Sent through the session: <c>session.Send(new RemoveBuilding(building))</c>. Its map object is removed with
/// it, and the map's routes edited over its tiles, as a placement edits them. This summary and the parameter are the
/// console's help for <c>remove_building</c>.
/// </remarks>
/// <param name="Building">The building, by its entity's id, the one <see cref="PlaceBuilding"/> spawned.</param>
[Refusals(typeof(RemoveRefusal))]
public readonly record struct RemoveBuilding(SimId Building);

/// <summary>
/// Why the sim refused a <see cref="RemoveBuilding"/>: its rejection's <see cref="CommandRejected.Reason"/>, as an int.
/// A map that can't be edited is told before the rest.
/// </summary>
/// <remarks><see cref="ReadOnlyMap"/> is decision 490's: a map read from a file, <c>run --map</c>.</remarks>
public enum RemoveRefusal
{
    /// <summary>
    /// No building stands with that id: none was placed, it's gone already or asked to go on this tick, or the id is a
    /// unit's.
    /// </summary>
    NoSuchBuilding = 1,

    /// <summary>The map can't be edited: it was read from a file, as a dev build's <c>--map</c> plays.</summary>
    ReadOnlyMap,
}
