using Loum.Authoring;
using Loum.Core;

namespace Messy.Game.Commands;

/// <summary>
/// A building placed on the map (decisions 497, 498 and 503), a site from the tick it runs: it stands on the centre of
/// tile (<paramref name="X"/>, <paramref name="Y"/>), its footprint's center tile, the lower middle for an even size,
/// and every tile its footprint covers must be on the map, buildable and free, or it's rejected with a
/// <see cref="PlaceRefusal"/>.
/// </summary>
/// <param name="Building">The building, an entry of the data's <c>buildings:</c>: <c>data.Id(Buildings.Warehouse).AsRef</c>.</param>
/// <param name="X">The column of the tile it stands on.</param>
/// <param name="Y">The row of that tile.</param>
[Refusals(typeof(PlaceRefusal))]
public readonly record struct PlaceBuilding(Ref<BuildingEntry> Building, int X, int Y)
{
    /// <summary>The command for a building named by its handle (decision 117), <c>PlaceBuilding.Of(data, Buildings.Warehouse, 30, 30)</c>.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The data has no such building.</exception>
    public static PlaceBuilding Of(GameData data, EntryKey<BuildingEntry> building, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new PlaceBuilding(data.Id(building).AsRef, x, y);
    }
}

/// <summary>
/// Why a <see cref="PlaceBuilding"/> was rejected: a <see cref="CommandRejected.Reason"/>, as an int. The first three
/// are a tile's <see cref="TileStatus"/> of the same number, in the order the worst is told: keep them in step.
/// </summary>
public enum PlaceRefusal
{
    /// <summary>A tile the building would cover is off the map.</summary>
    OffMap = 1,

    /// <summary>A tile the building would cover isn't <c>buildable</c>.</summary>
    NotBuildable = 2,

    /// <summary>
    /// A tile the building would cover has a sub-tile blocked, by a map object or another building.
    /// </summary>
    Blocked = 3,

    /// <summary>
    /// The value names no constructible building of the data: none at all, or one without <c>constructible</c>.
    /// </summary>
    NoSuchBuilding = 4,

    /// <summary>
    /// The map was read from a file (<c>run --map</c>, decision 490): it takes no edit.
    /// </summary>
    ReadOnlyMap = 5,
}
