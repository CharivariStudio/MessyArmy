using Loum.Authoring;
using Loum.Values;

namespace Messy.Game.TraitData;

/// <summary>
/// Add footprint to an entity
/// </summary>
[TraitData("footprint", On = [typeof(BuildingEntry)])]
public partial struct FootprintData
{
    /// <summary>
    /// Represent the entity footprint
    /// </summary>
    public TileGrid Tiles;
}
