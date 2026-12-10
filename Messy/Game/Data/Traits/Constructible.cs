using Loum.Authoring;
using Messy.Game.Blocks;

namespace Messy.Game.Traits;

/// <summary>
/// This enables an entity to be constructible
/// </summary>
[TraitData("constructible", On = [typeof(BuildingEntry)])]
public partial struct ConstructibleData
{
    /// <summary>
    /// Construction points required to build the entity
    /// </summary>
    [Count]
    public long Points;

    /// <summary>
    /// Requirements for the constructible to start
    /// </summary>
    public RequiresBlock? Requires;
}
