using Loum.Authoring;
using Loum.Core;

namespace Messy.Game.Commands;

/// <summary>
/// Places a building on the map, a site for builders to build from the tick it runs (built at once when it takes no
/// work): the player's build order. Its footprint's centre tile stands on tile (<paramref name="X"/>,
/// <paramref name="Y"/>), the lower middle one for an even size, and every tile it covers must be on the map,
/// buildable and free. It runs at the start of the next tick. Walkers whose way it cuts go round it, and units
/// standing on it are moved off. To show the player beforehand whether it may stand there, and which tile is wrong,
/// check it on the client with <c>Placement.Check</c>: the same rule the sim runs. A refused placement comes back as a
/// rejection whose reason is a <see cref="PlaceRefusal"/>, and changes nothing.
/// </summary>
/// <remarks>
/// Sent through the session: <c>session.Send(PlaceBuilding.Of(data, Buildings.Warehouse, x, y))</c>; checked on the
/// client with
/// <see cref="Placement.Check(IPlacementGround, PlacementRules, Ref{BuildingEntry}, int, int, PlaceAnswer)"/>.
/// Decisions 497, 498 and 503; a building's entity is spawned standing at its point (decision 508), its construction
/// added when its entry has work to do (decision 510). It edits the map as <see cref="SetTerrain"/> does: the routes,
/// the walkers and the units on it follow alike. This summary and the parameters are the console's help for
/// <c>place_building</c>, which is why the summary names <c>Placement.Check</c> as text.
/// </remarks>
/// <param name="Building">
/// The building, an entry of the data's <c>buildings:</c>: <c>data.Id(Buildings.Warehouse).AsRef</c>; typed by its key
/// in the console (<c>warehouse</c>).
/// </param>
/// <param name="X">The column of the tile it stands on.</param>
/// <param name="Y">The row of that tile.</param>
[Refusals(typeof(PlaceRefusal))]
public readonly record struct PlaceBuilding(Ref<BuildingEntry> Building, int X, int Y)
{
    /// <summary>
    /// The command for a building named by its handle: <c>PlaceBuilding.Of(data, Buildings.Warehouse, 30, 30)</c>
    /// places a warehouse on tile (30, 30).
    /// </summary>
    /// <remarks>Decision 117: code names an entry by its handle, never by a string.</remarks>
    /// <param name="data">The game's data: <c>BakedContent.Data</c>.</param>
    /// <param name="building">The building, by its handle: <c>Buildings.Warehouse</c>.</param>
    /// <param name="x">The column of the tile it stands on.</param>
    /// <param name="y">The row of that tile.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The data has no such building.</exception>
    public static PlaceBuilding Of(GameData data, EntryKey<BuildingEntry> building, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new PlaceBuilding(data.Id(building).AsRef, x, y);
    }
}

/// <summary>
/// Why a building may not stand where it was asked: the sim's refusal of a <see cref="PlaceBuilding"/>, its
/// rejection's <see cref="CommandRejected.Reason"/> as an int, and the client's answer
/// (<see cref="PlaceAnswer.Refusal"/>). When several apply, the first told is <see cref="ReadOnlyMap"/>, then
/// <see cref="NoSuchBuilding"/>, then the worst of the tiles': <see cref="OffMap"/>, <see cref="NotBuildable"/>,
/// <see cref="Blocked"/>.
/// </summary>
/// <remarks>
/// The first three are a tile's <see cref="TileStatus"/> of the same number, in the order the worst is told: keep them
/// in step. <see cref="ReadOnlyMap"/> is decision 490's: a map read from a file, <c>run --map</c>.
/// </remarks>
public enum PlaceRefusal
{
    /// <summary>A tile the building would cover, or the tile it stands on, is off the map.</summary>
    OffMap = 1,

    /// <summary>A tile the building would cover isn't buildable: its terrain isn't <c>buildable</c>.</summary>
    NotBuildable = 2,

    /// <summary>
    /// Something stands in the way: a tile the building would cover is partly or wholly taken, by a tree, a boulder or
    /// another building.
    /// </summary>
    Blocked = 3,

    /// <summary>
    /// The building can't be placed: it's none of the data's, or the data doesn't make it <c>constructible</c>.
    /// </summary>
    NoSuchBuilding = 4,

    /// <summary>The map can't be edited: it was read from a file, as a dev build's <c>--map</c> plays.</summary>
    ReadOnlyMap = 5,
}
