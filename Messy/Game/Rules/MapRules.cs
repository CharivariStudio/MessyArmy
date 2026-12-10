using Loum.Authoring;

namespace Messy.Game;

/// <summary>
/// The map's rules read from the data alone (decision 506): how its map objects are named and placed, and the sub-tiles
/// a tile is cut into. Pure functions of the data, no state of the sim's, so an engine's editor and a presenter ask
/// them here rather than of the sim's map.
/// </summary>
public static class MapRules
{
    /// <summary>The data's section of map objects, as an element's name starts and a handle prints it.</summary>
    internal const string MapObjectSection = "map_objects";

    /// <summary>The data's section of terrains, as a handle prints it: <c>terrains.grass</c>.</summary>
    private const string TerrainSection = "terrains";

    /// <summary>A terrain's name as a map's state gives it, and a presenter's handle prints it: <c>terrains.grass</c> for <c>grass</c>.</summary>
    internal static string TerrainName(string key) => $"{TerrainSection}.{key}";

    /// <summary>
    /// Whether the map's generator places the map object named <paramref name="element"/> (<c>map_objects.tree</c>, as
    /// <see cref="Element"/> names it): the data's <c>check</c> then refuses it without a footprint (decision 437), so an
    /// engine's editor says so when one goes (#149).
    /// </summary>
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
    /// The sub-tiles a side <paramref name="data"/>'s map cuts a tile into (decision 445): what an engine's editor draws
    /// a scene's footprint at (#149), the data read as the map reads it.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The data's map sets no sub-tiles a tile is cut into: its <c>check</c> says so first.</exception>
    public static int SubTilesOf(GameData data) => MessyObjects.SubTilesOf(data); // the map objects' own reading

    /// <summary>
    /// How the data names a map object, <c>map_objects.tree</c>, from its handle: the name an editor tool writes its
    /// footprint under (#143), which a presenter can't read off the handle itself.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="mapObject"/> is null.</exception>
    public static string Element(EntryKey<MapObjectEntry> mapObject)
    {
        ArgumentNullException.ThrowIfNull(mapObject);
        return mapObject.ToString();
    }
}
