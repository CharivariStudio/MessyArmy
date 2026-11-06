using Loum.Authoring;

namespace Loum.Benchmarks;

// The least data a sim of templates needs: families, factions and units, each type with its
// shared side (decision 327), for the benchmarks that load YAML.

/// <summary>A family.</summary>
[SectionData("families", Scope = "family")]
public partial struct FamilyEntry
{
    /// <summary>What every unit of the family holds.</summary>
    public TraitBlock Traits;

    /// <summary>The family's own side.</summary>
    public TraitBlock? Shared;
}

/// <summary>A faction.</summary>
[SectionData("factions", Scope = "faction")]
public partial struct FactionEntry
{
    /// <summary>Its family.</summary>
    public Id<FamilyEntry> Is;

    /// <summary>What every unit of the faction holds.</summary>
    public TraitBlock Traits;

    /// <summary>The faction's own side.</summary>
    public TraitBlock? Shared;
}

/// <summary>A unit type.</summary>
[SectionData("units", Spawns = true)]
public partial struct UnitEntry
{
    /// <summary>Its faction.</summary>
    public Id<FactionEntry> Is;

    /// <summary>What every unit of the type holds.</summary>
    public TraitBlock Traits;
}
