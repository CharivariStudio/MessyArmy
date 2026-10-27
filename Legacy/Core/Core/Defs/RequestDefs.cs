namespace Messy.Core.Defs;

public enum Tone : byte
{
    None,
    Bonus,
    Malus,
}

public enum FromKind : byte
{
    /// <summary>No `from`: an event trigger's subject, or only reached through `options`/`offer`.</summary>
    None,
    Camp,
    World,

    /// <summary>`{ is: ... }`: the factions or families named.</summary>
    Chain,
}

public sealed record FromDef(FromKind Kind, IReadOnlyList<ChainRef> Chain)
{
    public static FromDef None { get; } = new(FromKind.None, []);
}

public abstract record TriggerDef;

/// <summary>`{ event }`: issued when a host event fires; the issuer is its subject.</summary>
public sealed record EventTrigger(EventKey Event) : TriggerDef;

/// <summary>`{ every, chance }`: rolled every `EveryTicks` ticks.</summary>
public sealed record TimerTrigger(int EveryTicks, int Chance) : TriggerDef;

public abstract record GoalDef;

/// <summary>Met when camp storage holds the amounts (ground food counts for edible food).</summary>
public sealed record DeliverGoal(IReadOnlyDictionary<ResourceOrCategory, Amount> Amounts) : GoalDef;

public sealed record BuildGoal(IReadOnlyDictionary<Id<BuildingDef>, int> Counts) : GoalDef;

public sealed record ReachGoal(ConditionDef Condition) : GoalDef;

/// <summary>A request with its template chain already merged in. Templates don't exist at runtime.</summary>
public sealed class RequestDef : Def
{
    public AuthoredText Name { get; init; } = AuthoredText.Empty;
    public AuthoredText Description { get; init; } = AuthoredText.Empty;
    public FromDef From { get; init; } = FromDef.None;
    public Tone Tone { get; init; }
    public TriggerDef? Trigger { get; init; }
    public ConditionDef? OnlyIf { get; init; }

    /// <summary>Null: done the moment it is picked.</summary>
    public GoalDef? Goal { get; init; }

    public int? DeadlineTicks { get; init; }
    public IReadOnlyList<string> CompetesFor { get; init; } = [];
    public ConditionDef? EndsIf { get; init; }
    public bool Forced { get; init; }

    /// <summary>A dilemma: these requests are always offered together.</summary>
    public IReadOnlyList<Id<RequestDef>> Options { get; init; } = [];

    public IReadOnlyDictionary<RequestEvent, IReadOnlyList<EffectDef>> Events { get; init; } =
        new Dictionary<RequestEvent, IReadOnlyList<EffectDef>>();
}
