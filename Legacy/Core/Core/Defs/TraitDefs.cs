namespace Messy.Core.Defs;

/// <summary>
/// A host's `traits` map: one definition per trait (keyed by type), plus its `on_<event>` lists.
/// </summary>
public sealed class TraitSet
{
    private readonly Dictionary<Type, TraitDef> _traits;

    public TraitSet(IEnumerable<TraitDef> traits, IReadOnlyDictionary<EventKey, IReadOnlyList<EffectDef>> events)
    {
        _traits = traits.ToDictionary(t => t.GetType());
        Events = events;
    }

    public static TraitSet Empty { get; } = new([], new Dictionary<EventKey, IReadOnlyList<EffectDef>>());

    public IReadOnlyCollection<TraitDef> All => _traits.Values;

    public IReadOnlyDictionary<EventKey, IReadOnlyList<EffectDef>> Events { get; }

    public T? Get<T>() where T : TraitDef => _traits.TryGetValue(typeof(T), out var t) ? (T)t : null;

    public bool Has<T>() where T : TraitDef => _traits.ContainsKey(typeof(T));
}

/// <summary>One trait's authored configuration, in sim units. Shared; never holds runtime state.</summary>
public abstract record TraitDef;

public sealed record ModifiersDef(IReadOnlyList<ModifierDef> Items) : TraitDef;

public sealed record WhileListDef(IReadOnlyList<WhileDef> Items) : TraitDef;

public sealed record DestructibleDef(int Health, int Defense) : TraitDef;

public sealed record CombatantDef(int Attack) : TraitDef;

/// <summary>Speed in milli-tiles per tick.</summary>
public sealed record MobileDef(int Speed) : TraitDef;

/// <summary>Construction and production points per second.</summary>
public sealed record BuilderDef(int Rate) : TraitDef;

/// <summary>Harvest points per second.</summary>
public sealed record HarvesterDef(int Rate) : TraitDef;

public sealed record CarrierDef(int Weight) : TraitDef;

/// <summary>A need: start value and decay, in basis points (0-10000).</summary>
public sealed record NeedDef(string Need, int Start, RateDef? Decay);

public sealed record NeedsDef(IReadOnlyList<NeedDef> Items) : TraitDef
{
    public NeedDef? Find(string need) => Items.FirstOrDefault(n => n.Need == need);
}

public sealed record RespawnDef(int MaxDeaths) : TraitDef;

public sealed record DigestsDef(int AfterTicks, Id<MapObjectDef> Waste) : TraitDef;

public sealed record SlotsDef(IReadOnlyDictionary<Id<CategoryDef>, int> Counts) : TraitDef;

/// <summary>Capacity is a total weight; null: holds exactly `Start`.</summary>
public sealed record StorageDef(
    int? Capacity,
    IReadOnlyDictionary<Id<ResourceDef>, int> Start,
    RateDef? Refill,
    int? GrowsTicks,
    bool Camp) : TraitDef;

public sealed record ConstructibleDef(
    int Points,
    int? Builders,
    IReadOnlyDictionary<Id<FamilyDef>, int> RequiredFamilies,
    IReadOnlyDictionary<Id<ResourceDef>, int> RequiredResources) : TraitDef;

/// <summary>`AnyWorkers` for a plain count; otherwise `Workers` by chain id. Radius in milli-tiles.</summary>
public sealed record WorkplaceDef(
    int AnyWorkers,
    IReadOnlyDictionary<ChainRef, int> Workers,
    IReadOnlyList<Id<MapObjectDef>> Gathers,
    bool Hauls,
    int Radius) : TraitDef;

public sealed record RecipeDef(ThingRef Output, int Points, IReadOnlyDictionary<Id<ResourceDef>, int> Inputs);

/// <summary>Recipes in file order; a new building starts on the first.</summary>
public sealed record ProducerDef(IReadOnlyList<RecipeDef> Recipes) : TraitDef;

/// <summary>Basis points restored per second, per need.</summary>
public sealed record RestoresDef(IReadOnlyDictionary<string, int> Needs, int Users) : TraitDef;

public sealed record DrainItem(StatPath Stat, long Amount, int EveryTicks);

public sealed record DrainDef(IReadOnlyList<DrainItem> Items) : TraitDef;

/// <summary>Radius in milli-tiles.</summary>
public sealed record AuraDef(int Radius, ConditionDef? OnlyIf, TraitSet Grants) : TraitDef;

public sealed record HarvestableDef(int Points, ConditionDef? OnlyIf) : TraitDef;

/// <summary>Nutrition in basis points.</summary>
public sealed record EdibleDef(int Nutrition) : TraitDef;

public sealed record UseDef(IReadOnlyList<Id<MapObjectDef>> Targets, int Points) : TraitDef;

/// <summary>`unlocks`: ids not designed yet, kept as written.</summary>
public sealed record UnlocksDef(IReadOnlyList<string> Ids) : TraitDef;

/// <summary>`unlocks_meta` (meta-progression): ids not designed yet, kept as written.</summary>
public sealed record UnlocksMetaDef(IReadOnlyList<string> Ids) : TraitDef;

public sealed record LuckyExpeditionDef(int Percent) : TraitDef;

public sealed record LuckyLootDef(string Source, int Percent) : TraitDef;
