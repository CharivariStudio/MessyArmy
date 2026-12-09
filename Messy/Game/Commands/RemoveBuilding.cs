using Loum.Core;

namespace Messy.Game.Commands;

/// <summary>
/// A building taken off the map (#280): its object removed, its tiles freed, its entity gone, on its tick. A building
/// placed on the same tick is no building yet: its entity stands once the commands ran.
/// </summary>
/// <param name="Building">The building's entity, as <c>PlaceBuilding</c> spawned it.</param>
[Refusals(typeof(RemoveRefusal))]
public readonly record struct RemoveBuilding(SimId Building);

/// <summary>
/// Why a <see cref="RemoveBuilding"/> was rejected: a <c>CommandRejected.Reason</c>, as an int, named by the console.
/// </summary>
public enum RemoveRefusal
{
    /// <summary>No building stands with that id: none was placed, it's gone already, or it's a unit.</summary>
    NoSuchBuilding = 1,

    /// <summary>The map was read from a file (decision 490): it takes no edit.</summary>
    ReadOnlyMap,
}
