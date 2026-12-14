using Loum.Authoring;
using Messy.Game.Tables;

namespace Messy.Game;

/// <summary>
/// The data's rules a building's placement is checked against: which terrains a building may stand on, and the tiles
/// each building covers: the rules the sim checks a <c>PlaceBuilding</c> and answers a <c>CanPlace</c> against, with
/// <see cref="Commands.Placement"/>. A presenter asks <c>CanPlace</c>; a test checking a map of its own
/// makes one from the game's data with <see cref="Of"/>, once. Read-only once made.
/// </summary>
/// <remarks>
/// #280; decision 517, amended, has the sim answer the ghost (#383). The sim's handler makes its own from its map's
/// tables; <see cref="Of"/> reads the baked data, as <see cref="MapRules"/> do: the same rules either way. Its terrains
/// are by their place in the table it was made on: its map's for the sim's, the data's key order for <see cref="Of"/>;
/// each named as a map's facts name it, so another map matches its own to them (<see cref="TerrainPlace"/>). It holds
/// no object of the sim's.
/// </remarks>
internal sealed class PlacementRules
{
    private readonly bool[] _buildable; // by terrain place, copied: never the sim's terrains held
    private readonly string[] _terrains; // each terrain's name by place, `terrains.grass`, as a map's facts name it

    /// <summary>
    /// The rules of <paramref name="buildings"/> on <paramref name="terrains"/>, its places theirs: the sim's, from its
    /// map's tables, and a test's own.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal PlacementRules(BuildingIndices buildings, MessyTerrains terrains)
        : this(buildings, BuildableIn(terrains), NamesOf(terrains.Keys)) { }

    private PlacementRules(BuildingIndices buildings, bool[] buildable, string[] terrains)
    {
        ArgumentNullException.ThrowIfNull(buildings);
        Buildings = buildings;
        _buildable = buildable;
        _terrains = terrains;
    }

    /// <summary>
    /// The rules of <paramref name="data"/>: what a test checks a map of its own against, its map's terrains
    /// matched to them by name (<see cref="TerrainPlace"/>).
    /// </summary>
    /// <remarks>Its terrains are by their place in the data's key order.</remarks>
    /// <param name="data">The game's data: <c>BakedContent.Data</c>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> is null.</exception>
    public static PlacementRules Of(GameData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var ids = data.Ids<TerrainEntry>();
        var keys = new string[ids.Length];
        for (var i = 0; i < ids.Length; i++)
            keys[i] = data.Key(ids[i]);
        return new PlacementRules(BuildingIndices.Of(data), MessyTerrains.BuildableOf(data), NamesOf(keys));
    }

    /// <summary>The most tiles a building covers: what a <c>PlaceAnswer</c> is made to hold.</summary>
    public int MostTiles => Buildings.MostTiles;

    /// <summary>
    /// The place of the terrain named <paramref name="name"/> in these rules: what a map's
    /// <see cref="Commands.IPlacementGround.Terrain"/> gives for a tile of that terrain.
    /// </summary>
    /// <param name="name">The terrain's name, as a map's facts name it: <c>terrains.grass</c>.</param>
    /// <returns>Its place; -1 for a terrain these rules don't know, never buildable.</returns>
    public int TerrainPlace(string name) => Array.IndexOf(_terrains, name);

    /// <summary>The buildings, by their numbers, each with its footprint's tiles.</summary>
    internal BuildingIndices Buildings { get; }

    /// <summary>True when a building may stand on the terrain at <paramref name="terrain"/> (decision 497); false for a place that's no terrain's.</summary>
    internal bool Buildable(int terrain) => (uint)terrain < (uint)_buildable.Length && _buildable[terrain];

    // Each of `terrains`' buildable flags, by its place.
    private static bool[] BuildableIn(MessyTerrains terrains)
    {
        ArgumentNullException.ThrowIfNull(terrains);
        var buildable = new bool[terrains.Count];
        for (var place = 0; place < buildable.Length; place++)
            buildable[place] = terrains.Buildable(place);
        return buildable;
    }

    // Each key's name as a map's state gives it, by place.
    private static string[] NamesOf(IReadOnlyList<string> keys)
    {
        var names = new string[keys.Count];
        for (var place = 0; place < names.Length; place++)
            names[place] = MapRules.TerrainName(keys[place]);
        return names;
    }
}
