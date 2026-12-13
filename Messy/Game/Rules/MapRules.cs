using Loum.Authoring;

namespace Messy.Game;

/// <summary>
/// The map's rules that come from the game's data alone, for an engine's editor tools and a presenter: how a map
/// object is named in the data, whether the map places it, and how many sub-tiles a side a tile is cut into. Each
/// reads the data or the game's code, never a running sim.
/// </summary>
/// <remarks>Decision 506: a presenter never reads the sim's map, so what it needs of the map's rules is here.</remarks>
public static class MapRules
{
    /// <summary>The data's section of map objects, as an element's name starts and a handle prints it.</summary>
    internal const string MapObjectSection = "map_objects";

    /// <summary>The data's section of terrains, as a handle prints it: <c>terrains.grass</c>.</summary>
    private const string TerrainSection = "terrains";

    /// <summary>A terrain's name as a map's state gives it, and a presenter's handle prints it: <c>terrains.grass</c> for <c>grass</c>.</summary>
    internal static string TerrainName(string key) => $"{TerrainSection}.{key}";

    /// <summary>
    /// Whether the map's generator places the map object named <paramref name="element"/>: the data's <c>check</c> then
    /// refuses it without a footprint, so an engine's editor warns when its footprint goes.
    /// </summary>
    /// <remarks>Decision 437; the editor's warning is #149's.</remarks>
    /// <param name="element">
    /// The map object, by its name in the data, as <see cref="Element"/> gives it: <c>map_objects.tree</c>.
    /// </param>
    /// <returns>True when the generator places it; false for any other name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="element"/> is null.</exception>
    public static bool Placed(string element)
    {
        ArgumentNullException.ThrowIfNull(element);
        foreach (var (placed, _) in MessyMap.Placing)
        {
            if (string.Equals(element, $"{MapObjectSection}.{placed}", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>
    /// How many sub-tiles a side the data's map cuts a tile into where a footprint stands (2, 4, 5 or 8): what an
    /// engine's editor draws a scene's footprint at.
    /// </summary>
    /// <remarks>Decision 445; the editor's drawing is #149's. The data is read as the sim's map reads it.</remarks>
    /// <param name="data">The game's data.</param>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The data's map sets no sub-tiles a tile is cut into: its <c>check</c> says so first.</exception>
    public static int SubTilesOf(GameData data) => MessyObjects.SubTilesOf(data); // the map objects' own reading

    /// <summary>
    /// How the data names a map object, from its handle: <c>map_objects.tree</c> for <c>MapObjects.Tree</c>. The name
    /// an editor tool writes its footprint under, which a presenter can't read off the handle itself.
    /// </summary>
    /// <remarks>#143.</remarks>
    /// <param name="mapObject">The map object, by its handle.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mapObject"/> is null.</exception>
    public static string Element(EntryKey<MapObjectEntry> mapObject)
    {
        ArgumentNullException.ThrowIfNull(mapObject);
        return mapObject.ToString();
    }
}
