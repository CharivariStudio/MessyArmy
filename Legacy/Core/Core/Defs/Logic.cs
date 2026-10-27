namespace Messy.Core.Defs;

// Scopes, conditions, effects, modifiers and events, as baked from GD.yaml.

public enum ScopeKind : byte
{
    Self,

    /// <summary>The subject's own faction.</summary>
    Faction,

    Camp,

    /// <summary>A faction named by id (`scope: goblin`).</summary>
    NamedFaction,
}

public readonly record struct ScopeDef(ScopeKind Kind, ushort Faction = 0)
{
    public static ScopeDef Self => default;
}

// ------------------------------------------------------------------ events

public enum EventKind : byte
{
    Die,
    Shit,
    Eaten,
    Used,
    Empty,
    Harvested,
    Enter,
    Exit,
    FactionEnter,
    FactionExit,
}

/// <summary>A host event. `Level` is only meaningful for the enter/exit kinds.</summary>
public readonly record struct EventKey(EventKind Kind, LevelRef Level = default)
{
    public bool IsLevelEvent => Kind >= EventKind.Enter;
}

public enum RequestEvent : byte
{
    Success,
    Fail,
    Decline,
    Ignore,
}

// ------------------------------------------------------------------ conditions

public abstract record ConditionDef;

/// <summary>A list of conditions, or a condition map with several keys: all must hold.</summary>
public sealed record AllOf(IReadOnlyList<ConditionDef> Items) : ConditionDef;

/// <summary>`level`, or a `min`/`max` range of levels of one state, read on `Scope`.</summary>
public sealed record LevelIn(ushort State, byte MinLevel, byte MaxLevel, ScopeDef Scope) : ConditionDef;

/// <summary>`recruited`: any of these factions is in the camp.</summary>
public sealed record Recruited(IReadOnlyList<Id<FactionDef>> AnyOf) : ConditionDef;

/// <summary>`is`: any of these ids is in the subject's chain.</summary>
public sealed record IsInChain(IReadOnlyList<ChainRef> AnyOf) : ConditionDef;

/// <summary>`held: true`: the resource is in a slot.</summary>
public sealed record Held : ConditionDef;

public sealed record Not(ConditionDef Inner) : ConditionDef;

// ------------------------------------------------------------------ modifiers

/// <summary>`{ stat, flat }` or `{ stat, percent }`. A need flat is in basis points.</summary>
public sealed record ModifierDef(StatPath Stat, long Flat, int Percent, bool IsPercent, ScopeDef Scope);

// ------------------------------------------------------------------ effects

public abstract record EffectDef
{
    /// <summary>% chance that the effect happens (100: always).</summary>
    public int Chance { get; init; } = 100;

    public ScopeDef Scope { get; init; }
}

/// <summary>`add: { stat, amount }`: a one-shot change of the stat's current value.</summary>
public sealed record AddToStat(StatPath Stat, Amount Amount) : EffectDef;

/// <summary>`add: Modifier`: a permanent modifier.</summary>
public sealed record AddModifier(ModifierDef Modifier) : EffectDef;

/// <summary>`add: { resource, amount }`: to or from camp storage.</summary>
public sealed record AddResource(Id<ResourceDef> Resource, Amount Amount) : EffectDef;

/// <summary>`add: { relation, amount }`. No faction: `chosen`, the issuer of the option picked instead.</summary>
public sealed record AddRelation(Id<FactionDef>? Faction, Amount Amount) : EffectDef;

/// <summary>`drop`: puts a resource or a map object on the map at the subject's position.</summary>
public sealed record Drop(ThingRef Thing, Amount Amount) : EffectDef;

public enum TargetKind : byte
{
    /// <summary>No unit or building given: the subject itself.</summary>
    Subject,
    Unit,
    Building,
}

public enum Pick : byte
{
    Random,
    Weakest,
}

/// <summary>`kill` or `leave`. `Index` is null for `any`.</summary>
public sealed record RemoveTarget(bool Leaves, TargetKind Target, ushort? Index, int Count, Pick Pick) : EffectDef;

public sealed record Unlock(
    IReadOnlyList<Id<UnitDef>> Units,
    IReadOnlyList<Id<BuildingDef>> Buildings,
    IReadOnlyList<Id<FactionDef>> Factions) : EffectDef;

/// <summary>`offer`: proposes a request, `AfterTicks` later.</summary>
public sealed record Offer(Id<RequestDef> Request, int AfterTicks) : EffectDef;

public sealed record GameOver : EffectDef;

// ------------------------------------------------------------------ while

/// <summary>`while`: `Grants` is added while `When` holds, on `Scope`.</summary>
public sealed record WhileDef(ConditionDef When, ScopeDef Scope, TraitSet Grants);
