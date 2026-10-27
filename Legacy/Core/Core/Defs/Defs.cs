using Messy.Core.Data;
using Messy.Core.Enums;
using Messy.Core.Fields;

namespace Messy.Core.Defs;

/// <summary>A definition: its id as written in GD.yaml (`Key`) and its index in its section.</summary>
public abstract class Def
{
    public required string Key { get; init; }
    public required ushort Index { get; init; }

    public override string ToString() => $"{GetType().Name}:{Key}";
}

/// <summary>A definition shown to the player, with traits.</summary>
public abstract class HostDef : Def
{
    public AuthoredText Name { get; init; } = AuthoredText.Empty;
    public AuthoredText Description { get; init; } = AuthoredText.Empty;
    public AssetPath Icon { get; init; } = AssetPath.Empty;
    public TraitSet Traits { get; init; } = TraitSet.Empty;
}

public sealed class FamilyDef : HostDef, IFamilyData
{
    public Rgba32 Color { get; init; }
    public FamilyType FamilyType { get; init; }

    ILocalizedText IFamilyData.Name => Name;
    ILocalizedText IFamilyData.Description => Description;
    IAssetRef IFamilyData.Icon => Icon;
}

public sealed class FactionDef : HostDef, IFactionData
{
    public Rgba32 Color { get; init; }

    /// <summary>`is`: the parent in the trait chain.</summary>
    public Id<FamilyDef> Family { get; init; }

    ILocalizedText IFactionData.Name => Name;
    ILocalizedText IFactionData.Description => Description;
    IAssetRef IFactionData.Icon => Icon;
}

public sealed class UnitDef : HostDef
{
    /// <summary>`is`: the parent in the trait chain.</summary>
    public Id<FactionDef> Faction { get; init; }

    public ConditionDef? UnlockWhen { get; init; }
}

public sealed class BuildingDef : HostDef
{
    /// <summary>The owner (a faction's special building), not a parent: no traits are inherited.</summary>
    public Id<FactionDef>? Faction { get; init; }

    public ConditionDef? UnlockWhen { get; init; }
}

public sealed class MapObjectDef : HostDef;

public sealed class CategoryDef : HostDef;

public sealed class ResourceDef : HostDef
{
    /// <summary>`is`: the parent in the trait chain.</summary>
    public Id<CategoryDef> Category { get; init; }

    public int Weight { get; init; }
    public int Rarity { get; init; }
}

public sealed class LevelDef
{
    public required string Key { get; init; }

    /// <summary>Lower bound, in basis points.</summary>
    public required int From { get; init; }
}

public sealed class StateDef : Def
{
    public required StatPath Stat { get; init; }

    /// <summary>Hysteresis, in basis points.</summary>
    public int Margin { get; init; }

    /// <summary>Ascending; the first starts at 0.</summary>
    public required IReadOnlyList<LevelDef> Levels { get; init; }

    public IReadOnlyList<WhileDef> While { get; init; } = [];
}

/// <summary>The settings no section owns.</summary>
public sealed class SimDef
{
    public required int TicksPerSecond { get; init; }
}

public sealed class StartDef
{
    public IReadOnlyList<Id<FactionDef>> Factions { get; init; } = [];
    public IReadOnlyDictionary<Id<ResourceDef>, int> Resources { get; init; } = new Dictionary<Id<ResourceDef>, int>();
}

public sealed class DirectorDef
{
    public TickRange OfferEvery { get; init; }
    public int PressureBase { get; init; }
    public int PressurePerFaction { get; init; }
    public (int Min, int Max) Options { get; init; }
    public int DecisionTicks { get; init; }
    public int PreferCompeting { get; init; }
    public int ForgetAfterTicks { get; init; }
    public IReadOnlyList<EffectDef> OnIgnore { get; init; } = [];
}
