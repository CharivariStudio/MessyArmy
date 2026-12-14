using System.Globalization;
using Loum.Core;

namespace Messy.Game.Commands;

/// <summary>
/// What stands on tile (<paramref name="X"/>, <paramref name="Y"/>): its terrain, the tree or boulder covering it, and
/// the building on it, a site still to build or one built. Ask it with <c>session.At(x, y)</c> to find what a click
/// is on: its answer is one <see cref="OnTile"/>, or none for a tile off the map.
/// </summary>
/// <remarks>
/// Decision 517, #382: Messy's own question, answered by its map's system from the map as the last tick left it. A
/// footprint covers a tile when it cuts it into its sub-tiles, a sub-tile blocked or the tile's centre inside it, as
/// the routes have it; a tile two trees cover answers the first of them in the map's order, by row, then column, then
/// kind. This summary and the parameters are the console's help for <c>at</c>.
/// </remarks>
/// <param name="X">The tile's column, from 0: the projection's tile under the pointer, floored.</param>
/// <param name="Y">The tile's row, from 0.</param>
/// <example>
/// What a click is on, asked once and read in the frame its answer comes:
/// <code source="Docs/Presenter/Snippets/Queries/At.cs" region="Ask" lang="csharp"/>
/// </example>
public readonly record struct At(int X, int Y) : IQuery<OnTile>;

/// <summary>
/// What stands on the tile <see cref="At"/> asked about: its terrain, the map object covering it if any, the building
/// on it if any, and whether that building is a site still to build.
/// </summary>
/// <param name="Terrain">
/// The tile's terrain, by its place among the map's terrains, the data's order: the session's map facts give a
/// terrain's place, <c>session.Map.TerrainOf(Terrains.Grass)</c>, the number <c>TilesOf</c> answers for its tiles.
/// </param>
/// <param name="MapObject">
/// The tree or boulder covering the tile, by its kind's place among the map's kinds, the data's order,
/// <c>session.Map.KindOf(MapObjects.Tree)</c>; -1 for none. Never a building: that's <see cref="Building"/>.
/// </param>
/// <param name="MapObjectAt">Where that map object stands, in milli-tiles; the default when there's none.</param>
/// <param name="Building">
/// The building covering the tile, by its id, to send a <see cref="RemoveBuilding"/> or an
/// <see cref="AssignBuilder"/> for it; the default, which is no entity's, when there's none (<see cref="HasBuilding"/>).
/// <c>session.EntryOf(building)</c> says which building it is.
/// </param>
/// <param name="Site">
/// True when that building is a site still to build: it holds a <see cref="Construction"/>. False once built, and
/// when there's no building.
/// </param>
public readonly record struct OnTile(int Terrain, int MapObject, Position MapObjectAt, SimId Building, bool Site)
{
    /// <summary>True when a tree or a boulder covers the tile: <see cref="MapObject"/> is its kind.</summary>
    public bool HasMapObject => MapObject >= 0;

    /// <summary>True when a building covers the tile: <see cref="Building"/> is its id.</summary>
    public bool HasBuilding => Building.Value != 0;

    /// <summary>
    /// The tile's contents as numbers, <c>terrain 0, object 2 at 12500,3400, building 42, a site</c>, for a log or
    /// the console.
    /// </summary>
    public override string ToString()
    {
        // D7: the console's line for an answer, and a log's; never read by the sim, in the invariant culture.
        var mapObject = HasMapObject
            ? string.Create(CultureInfo.InvariantCulture, $", object {MapObject} at {MapObjectAt.X},{MapObjectAt.Y}")
            : "";
        var building = HasBuilding
            ? string.Create(CultureInfo.InvariantCulture, $", building {Building.Value}{(Site ? ", a site" : "")}")
            : "";
        return string.Create(CultureInfo.InvariantCulture, $"terrain {Terrain}{mapObject}{building}");
    }
}
