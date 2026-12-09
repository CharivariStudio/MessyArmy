using Loum.Authoring;
using Messy.Game.Tables;

namespace Messy.Game;

/// <summary>
/// The data's rules a placement checks against (#280, decision 506 amended): which terrains a building may stand on,
/// and each building's footprint tiles. The sim's handler makes its own from its map's tables, and a presenter makes
/// one from the baked data for its ghost, as it reads <see cref="MapRules"/>: the same rules either side. Its terrains
/// are by their place in the table it was made on: its map's for the sim's, the data's key order for <see cref="Of"/>.
/// Holds no object of the sim's. Read-only once made.
/// </summary>
public sealed class PlacementRules
{
    private readonly bool[] _buildable; // by terrain place, copied: a presenter's never holds the sim's terrains

    /// <summary>
    /// The rules of <paramref name="buildings"/> on <paramref name="terrains"/>, its places theirs: the sim's, from its
    /// map's tables, and a test's own.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal PlacementRules(BuildingIndices buildings, MessyTerrains terrains)
        : this(buildings, BuildableIn(terrains)) { }

    private PlacementRules(BuildingIndices buildings, bool[] buildable)
    {
        ArgumentNullException.ThrowIfNull(buildings);
        Buildings = buildings;
        _buildable = buildable;
    }

    /// <summary>
    /// The rules of <paramref name="data"/>, its terrains by their place in the data's key order: what a presenter's
    /// ghost checks against, its map's terrains matched to them by key.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> is null.</exception>
    public static PlacementRules Of(GameData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new PlacementRules(BuildingIndices.Of(data), MessyTerrains.BuildableOf(data));
    }

    /// <summary>The most tiles a building covers: what a <c>PlaceAnswer</c> is made to hold.</summary>
    public int MostTiles => Buildings.MostTiles;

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
}
