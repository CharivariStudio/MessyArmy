using Loum.Core;
using Loum.Values;

namespace Messy.Game;

/// <summary>
/// The map as a presenter sees it (decision 506, "How the map gets there"): when a session opens its door, the map
/// pushes its whole state into it, as it is now, its route kinds and whether it's read-only among it, each terrain and kind of object named as the
/// data names it (<c>terrains.grass</c>, <c>map_objects.tree</c>), as a presenter's handle does; from then on each edit
/// records its change there as it happens (<see cref="Set"/>). Before a door is opened nothing is recorded. The door is
/// no state of the map's: the sim never reads it, and no save holds it.
/// </summary>
public sealed partial class MessyMap : IShownMap
{
    private MapDoor? _door; // the last door opened on it, where each change is recorded; none before

    /// <inheritdoc/>
    void IShownMap.Open(MapDoor door)
    {
        ArgumentNullException.ThrowIfNull(door);
        var terrains = new string[Terrains.Count];
        for (var terrain = 0; terrain < terrains.Length; terrain++)
            terrains[terrain] = MapRules.TerrainName(Terrains.Keys[terrain]);
        var kinds = new (string Name, Shapes? Shapes)[Objects.Count];
        for (var kind = 0; kind < kinds.Length; kind++)
        {
            // A building's kind is keyed by its own section already (`buildings.warehouse`, MessyObjects).
            var name = Objects.IsBuilding(kind)
                ? Objects.Keys[kind]
                : $"{MapRules.MapObjectSection}.{Objects.Keys[kind]}";
            kinds[kind] = (name, Objects.Shapes(kind));
        }
        var routeKinds = new (string Name, int Radius)[Terrains.Kinds];
        for (var kind = 0; kind < routeKinds.Length; kind++)
            routeKinds[kind] = (Terrains.Name(kind), Terrains.Radius(kind));
        door.Whole(
            Size,
            Size,
            SubTiles,
            terrains,
            _tiles,
            kinds,
            MapObjects(),
            routeKinds,
            Terrains.Kind(MessyTerrains.Walk),
            ReadOnly
        );
        _door = door;
    }
}
