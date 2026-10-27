using Messy.Core.Defs;
using SoftwareBrewer.Traits;

namespace Messy.Core.Sim;

public enum HostKind : byte
{
    Camp,
    Family,
    Faction,
    Category,
    Resource,
    Unit,
    Building,
    MapObject,
}

/// <summary>
/// Anything the sim runs effects, conditions and modifiers on. Hosts form the same chain as the
/// definitions (unit -> faction -> family -> camp, resource -> category): authored events and
/// `while` are looked up along it, and modifiers on a host reach every host below it.
/// </summary>
public abstract class SimHost : ITraitHost
{
    private readonly List<(int Grant, TraitDef Trait)> _granted = new();

    protected SimHost(SimHost? parent, TraitSet authored)
    {
        Parent = parent;
        Authored = authored;
        Traits = new TraitContainer(this, parent?.Traits);
    }

    public abstract HostKind Kind { get; }

    public SimHost? Parent { get; }

    /// <summary>Runtime traits (per-entity state); queries fall through to the parent's.</summary>
    public TraitContainer Traits { get; }

    /// <summary>The traits and events written in GD.yaml for this host.</summary>
    public TraitSet Authored { get; }

    public ModifierSet Modifiers { get; } = new();

    /// <summary>This host's own id in `is` chains, if it has one.</summary>
    public virtual ChainRef? ChainId => null;

    /// <summary>The faction a `faction` scope means here: its own for a unit, the owner for a building.</summary>
    public virtual FactionHost? Faction => null;

    /// <summary>Traits granted by `while` or `aura` (drain...), with the grant that added them.</summary>
    public IEnumerable<T> Granted<T>() where T : TraitDef
    {
        foreach (var (_, trait) in _granted)
            if (trait is T match)
                yield return match;
    }

    internal void Grant(int grant, TraitDef trait) => _granted.Add((grant, trait));

    internal void Ungrant(int grant) => _granted.RemoveAll(g => g.Grant == grant);

    /// <summary>True if any id of this host's chain is in `refs`.</summary>
    public bool IsInChain(IReadOnlyList<ChainRef> refs)
    {
        for (var h = this; h is not null; h = h.Parent)
            if (h.ChainId is { } id && refs.Contains(id))
                return true;
        return false;
    }
}

public sealed class CampHost() : SimHost(null, TraitSet.Empty)
{
    public override HostKind Kind => HostKind.Camp;
}

public sealed class FamilyHost(FamilyDef def, CampHost camp) : SimHost(camp, def.Traits)
{
    public FamilyDef Def { get; } = def;
    public override HostKind Kind => HostKind.Family;
    public override ChainRef? ChainId => new ChainRef(DefKind.Family, Def.Index);
    public override string ToString() => $"family {Def.Key}";
}

public sealed class FactionHost(FactionDef def, FamilyHost family) : SimHost(family, def.Traits)
{
    public FactionDef Def { get; } = def;
    public FamilyHost Family { get; } = family;

    /// <summary>In the camp: started there or recruited.</summary>
    public bool Recruited { get; internal set; }

    public override HostKind Kind => HostKind.Faction;
    public override ChainRef? ChainId => new ChainRef(DefKind.Faction, Def.Index);
    public override FactionHost Faction => this;
    public override string ToString() => $"faction {Def.Key}";
}

public sealed class CategoryHost(CategoryDef def) : SimHost(null, def.Traits)
{
    public CategoryDef Def { get; } = def;
    public override HostKind Kind => HostKind.Category;
    public override ChainRef? ChainId => new ChainRef(DefKind.Category, Def.Index);
    public override string ToString() => $"category {Def.Key}";
}

/// <summary>A resource type. Its events (eaten, harvested, used) run on another subject.</summary>
public sealed class ResourceHost(ResourceDef def, CategoryHost category) : SimHost(category, def.Traits)
{
    public ResourceDef Def { get; } = def;
    public override HostKind Kind => HostKind.Resource;
    public override ChainRef? ChainId => new ChainRef(DefKind.Resource, Def.Index);
    public override string ToString() => $"resource {Def.Key}";
}

/// <summary>A unit, building or map object in the world: it has its own stats and state.</summary>
public sealed class SimEntity : SimHost
{
    private readonly Dictionary<StatId, StatValue> _stats = new();
    private readonly FactionHost? _faction;

    internal SimEntity(int id, HostKind kind, HostDef def, SimHost? parent, FactionHost? faction)
        : base(parent, def.Traits)
    {
        Id = id;
        Kind = kind;
        Def = def;
        _faction = faction;
    }

    /// <summary>Unique for the run, increasing in spawn order.</summary>
    public int Id { get; }

    public override HostKind Kind { get; }

    public HostDef Def { get; }

    public bool Alive { get; internal set; } = true;

    public override FactionHost? Faction => _faction;

    public override ChainRef? ChainId => Kind == HostKind.Unit ? new ChainRef(DefKind.Unit, Def.Index) : null;

    public IEnumerable<StatId> StatIds => _stats.Keys;

    public bool HasStat(StatId stat) => _stats.ContainsKey(stat);

    public StatValue? Stat(StatId stat) => _stats.GetValueOrDefault(stat);

    internal void SetStat(StatId stat, StatValue value) => _stats[stat] = value;

    /// <summary>
    /// The value everyone reads: raw stacked with the modifiers of this entity and its chain.
    /// A gauge stays within its range. A stat the entity doesn't have is 0.
    /// </summary>
    public long Effective(StatId stat)
    {
        if (!_stats.TryGetValue(stat, out var value)) return 0;
        long flat = 0, percent = 0;
        for (SimHost? h = this; h is not null; h = h.Parent)
            h.Modifiers.Sum(stat, ref flat, ref percent);
        var result = Stacking.Apply(value.Raw, flat, percent);
        return value.IsGauge ? Math.Clamp(result, value.Min, value.Max) : result;
    }

    public override string ToString() => $"{Kind.ToString().ToLowerInvariant()} {Def.Key}#{Id}";
}
