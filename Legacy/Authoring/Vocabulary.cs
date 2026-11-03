namespace Messy.Authoring;

public enum WordKind
{
    Trait,
    Effect,
    Condition,
    Event,
}

/// <summary>Whether the sim implements a word yet. Planned words load and check, but do nothing.</summary>
public enum WordStatus
{
    Implemented,
    Planned,
}

/// <summary>
/// One word of the data vocabulary. `Fields` lists the keys its map may hold (null: free keys,
/// like `needs` or `producer`). `Stateful` traits hold per-entity state, so only instance hosts
/// (units, buildings, map objects) may carry them.
/// </summary>
public sealed record Word(
    string Name,
    WordKind Kind,
    WordStatus Status,
    bool Stateful = false,
    IReadOnlyList<string>? Fields = null);

/// <summary>
/// Every word GD.yaml may use. A word missing here is a load error; a planned one is backlog for
/// developers. Mark a word Implemented when its trait or system lands in Core.
/// </summary>
public static class Vocabulary
{
    private const WordStatus Planned = WordStatus.Planned;
    private const WordStatus Implemented = WordStatus.Implemented;

    public static readonly IReadOnlyDictionary<string, Word> Traits = Index(WordKind.Trait,
        new Word("modifiers", WordKind.Trait, Implemented),
        new Word("while", WordKind.Trait, Implemented),
        new Word("destructible", WordKind.Trait, Planned, Stateful: true, Fields: ["health", "defense"]),
        new Word("combatant", WordKind.Trait, Planned, Fields: ["attack"]),
        new Word("mobile", WordKind.Trait, Planned, Fields: ["speed"]),
        new Word("builder", WordKind.Trait, Planned, Fields: ["rate"]),
        new Word("harvester", WordKind.Trait, Planned, Stateful: true, Fields: ["rate"]),
        new Word("carrier", WordKind.Trait, Planned, Stateful: true, Fields: ["weight"]),
        new Word("needs", WordKind.Trait, Planned, Stateful: true),
        new Word("respawn", WordKind.Trait, Planned, Stateful: true, Fields: ["max_deaths"]),
        new Word("digests", WordKind.Trait, Planned, Stateful: true, Fields: ["after", "waste"]),
        new Word("slots", WordKind.Trait, Planned, Stateful: true),
        new Word("storage", WordKind.Trait, Planned, Stateful: true,
            Fields: ["capacity", "start", "refill", "grows", "camp"]),
        new Word("constructible", WordKind.Trait, Planned, Stateful: true, Fields: ["points", "builders", "requires"]),
        new Word("workplace", WordKind.Trait, Planned, Stateful: true,
            Fields: ["workers", "gathers", "hauls", "radius"]),
        new Word("producer", WordKind.Trait, Planned, Stateful: true),
        new Word("restores", WordKind.Trait, Planned, Stateful: true, Fields: ["needs", "users"]),
        new Word("drain", WordKind.Trait, Planned, Stateful: true),
        new Word("aura", WordKind.Trait, Planned, Fields: ["radius", "only_if", "grants"]),
        new Word("harvestable", WordKind.Trait, Planned, Fields: ["points", "only_if"]),
        new Word("edible", WordKind.Trait, Planned, Fields: ["nutrition"]),
        new Word("use", WordKind.Trait, Planned, Fields: ["targets", "points"]),
        new Word("unlocks", WordKind.Trait, Planned),
        new Word("unlocks_meta", WordKind.Trait, Planned),
        new Word("lucky_expedition", WordKind.Trait, Planned, Fields: ["percent"]),
        new Word("lucky_loot", WordKind.Trait, Planned, Fields: ["source", "percent"]));

    public static readonly IReadOnlyDictionary<string, Word> Effects = Index(WordKind.Effect,
        new Word("add", WordKind.Effect, Planned,
            Fields: ["stat", "resource", "relation", "amount", "flat", "percent", "scope", "chance"]),
        new Word("drop", WordKind.Effect, Planned, Fields: ["resource", "map_object", "amount", "scope", "chance"]),
        new Word("kill", WordKind.Effect, Planned, Fields: ["unit", "building", "count", "pick", "scope", "chance"]),
        new Word("leave", WordKind.Effect, Planned, Fields: ["unit", "building", "count", "pick", "scope", "chance"]),
        new Word("unlock", WordKind.Effect, Planned, Fields: ["units", "buildings", "factions", "chance"]),
        new Word("offer", WordKind.Effect, Planned, Fields: ["request", "after", "chance"]),
        new Word("game_over", WordKind.Effect, Planned, Fields: ["chance"]));

    public static readonly IReadOnlyDictionary<string, Word> Conditions = Index(WordKind.Condition,
        new Word("level", WordKind.Condition, Implemented),
        new Word("zone", WordKind.Condition, Implemented),   // the new loader's `level` (decision 174)
        new Word("has", WordKind.Condition, Implemented),    // a zone's trait, as this checker reads it (decision 176)
        new Word("min", WordKind.Condition, Implemented),
        new Word("max", WordKind.Condition, Implemented),
        new Word("recruited", WordKind.Condition, Implemented),
        new Word("is", WordKind.Condition, Implemented),
        new Word("held", WordKind.Condition, Planned),
        new Word("not", WordKind.Condition, Implemented),
        new Word("scope", WordKind.Condition, Implemented));

    /// <summary>Events on hosts. Level events (enter_happy, faction_exit_fed...) are built per level.</summary>
    public static readonly IReadOnlyDictionary<string, Word> HostEvents = Index(WordKind.Event,
        new Word("die", WordKind.Event, Planned),
        new Word("shit", WordKind.Event, Planned),
        new Word("eaten", WordKind.Event, Planned),
        new Word("used", WordKind.Event, Planned),
        new Word("empty", WordKind.Event, Planned),
        new Word("harvested", WordKind.Event, Planned));

    /// <summary>Events on requests and templates.</summary>
    public static readonly IReadOnlyDictionary<string, Word> RequestEvents = Index(WordKind.Event,
        new Word("success", WordKind.Event, Planned),
        new Word("fail", WordKind.Event, Planned),
        new Word("decline", WordKind.Event, Planned),
        new Word("ignore", WordKind.Event, Planned));

    /// <summary>Prefixes of the events every state level gets.</summary>
    public static readonly IReadOnlyList<string> LevelEventPrefixes =
        ["enter_", "exit_", "faction_enter_", "faction_exit_"];

    /// <summary>Status of level events (enter_/exit_ and their faction_ forms).</summary>
    public static readonly WordStatus LevelEvents = Implemented;

    private static Dictionary<string, Word> Index(WordKind kind, params Word[] words)
    {
        foreach (var w in words)
            if (w.Kind != kind)
                throw new InvalidOperationException($"{w.Name} is not a {kind}");
        return words.ToDictionary(w => w.Name);
    }
}
