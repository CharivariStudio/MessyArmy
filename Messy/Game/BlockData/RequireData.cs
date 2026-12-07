using Loum.Authoring;

namespace Messy.Game.BlockData;

/// <summary>
/// This block enable to specify requirement
/// </summary>
[BlockData]
public partial struct RequiresBlock
{
    /// <summary>
    /// Required families optional
    /// </summary>
    [Count(Min = 1)]
    public IdQuota<FamilyEntry>? Families;

    /// <summary>
    /// Requires resources optional
    /// </summary>
    [Count(Min = 1)]
    public NameMap? Resources;
}
