using Loum.Authoring;

namespace Messy.Game;

/// <summary>A family (<c>families:</c>): the root of a faction's chain, shared by everything below it.</summary>
[SectionData("families", Scope = "family")]
public partial struct FamilyEntry
{
    /// <summary>The traits that apply to every faction of the family and their units.</summary>
    public TraitBlock Traits;

    /// <summary>The family's own side, one for the whole family (decisions 271 and 327): its averages.</summary>
    public TraitBlock? Shared;
}
