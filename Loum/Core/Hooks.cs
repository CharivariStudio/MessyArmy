using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The data's hooks as the effects pass reads them (decisions 248, 270, 271 and 339 to 342),
/// built with the sim. Each event answered somewhere has a <see cref="HookSet"/>: the carriers of
/// its hooks a unit may hold, one bit each where its <c>while</c>s are carried (a named trait's
/// bit, an entry's, a section block's: decision 216), and each type's own, its <c>shared</c>
/// blocks', by companion. A unit's hooks for an event are those of its own and template bits under
/// the mask; a type's, its <c>shared</c> blocks' then those of the named traits it holds through
/// <c>shared</c> (decision 331). Read-only once built; every effect numbered for what the pass
/// publishes.
/// </summary>
internal sealed class HookTable
{
    /// <summary>One event's hooks.</summary>
    /// <param name="Carriers">The carrier bits holding a hook for it, <see cref="TraitBits.Template"/>'s words.</param>
    /// <param name="ByCarrier">By carrier bit: its hook's effects, in order; null where it has none.</param>
    /// <param name="ByCompanion">By companion place: its type's <c>shared</c> hooks' effects, its section's block's then its entry's; null where it has none.</param>
    internal sealed record HookSet(ulong[] Carriers, CompiledEffect[]?[] ByCarrier, CompiledEffect[]?[] ByCompanion)
    {
        /// <summary>
        /// Whether a hook a unit fires aims at something shared (decision 405): a scope that isn't the
        /// unit itself, where the order of two units' firings can matter. A hook on the unit itself
        /// reads and writes only that unit's stat, bits and stacks, whatever other units do.
        /// </summary>
        public bool AimsAtShared { get; } =
            ByCarrier
                .AsValueEnumerable()
                .Any(static effects =>
                    effects is not null
                    && effects.AsValueEnumerable().Any(static e => e.Scope != WhileScope.ScopeKind.Self)
                );
    }

    /// <summary>The events answered, each with its hooks: looked up only (D2).</summary>
    public required Dictionary<HookKey, HookSet> Events { get; init; }

    /// <summary>Every effect, by its number.</summary>
    public required CompiledEffect[] Effects { get; init; }

    /// <summary>
    /// Every effect's identity in a save, by its number (decisions 391 and 398): its owner, hook and what
    /// it changes, its amount left out, so a value edited keeps it and a line inserted moves no other.
    /// </summary>
    public required SavedText[] EffectNames { get; init; }

    /// <summary>
    /// Every stack's source with its identity in a save (decision 391): a permanent line's, as its effect's;
    /// a traits' add's by its owner and hook and the one trait, a twin by order.
    /// </summary>
    public required (Entity Source, SavedText Name)[] SourceNames { get; init; }

    /// <summary>Each of those names with the block writing it: what tells a real twin from a collision (decision 391).</summary>
    public required IReadOnlyList<SavedName> Written { get; init; }

    /// <summary>Every companion, in the data's order: a companion's place is its index here.</summary>
    public required Entity[] Companions { get; init; }

    /// <summary>By companion: its place.</summary>
    public required Dictionary<Entity, int> Places { get; init; }

    /// <summary>By companion place: its chain's places, its own first.</summary>
    public required int[][] Chains { get; init; }

    /// <summary>By companion place: its section.</summary>
    public required Type[] Sections { get; init; }

    /// <summary>By companion place: the places of the unit types whose chain holds it, its own when it is one (decision 338).</summary>
    public required int[][] UnitTypesBelow { get; init; }

    /// <summary>By prefab: the place of its own entry's companion, the type a unit spawned from it reads (decision 255).</summary>
    public required Dictionary<Entity, int> TypeOf { get; init; }

    /// <summary>By companion place: its key for draws (decision 340), from its entry's name.</summary>
    public required ulong[] Subjects { get; init; }

    /// <summary>The stats a one-shot names: each one's units, reached from a type, by a query of their own.</summary>
    public required Entity[] TypeStats { get; init; }

    /// <summary>
    /// By trait bit: the sources an entity counts its stacks from (decision 350), one per
    /// <c>add: { traits }</c> line naming it, in the effects' order, a permanent modifier's line its
    /// one (decision 253); empty for a trait no effect adds.
    /// </summary>
    public required Entity[][] SourcesOf { get; init; }

    /// <summary>By trait bit, as <see cref="SourcesOf"/>: each source's hook as written, <c>on_enter_starving</c>, for what's shown.</summary>
    public required string[][] SourceHooks { get; init; }

    /// <summary>By trait bit: its <c>stacks</c> cap (decision 264), 0 for none, a permanent modifier's line's among them (decision 355).</summary>
    public required int[] Caps { get; init; }
}

/// <summary>What an effect the pass runs does (decision 337).</summary>
internal enum EffectKind
{
    /// <summary>The one-shot <c>add: { stat, amount }</c> (decision 248).</summary>
    Amount,

    /// <summary><c>add: { traits }</c> (decision 249).</summary>
    AddTraits,

    /// <summary><c>remove: { traits }</c> (decision 249).</summary>
    RemoveTraits,
}

/// <summary>
/// One effect as the pass runs it (decision 337): the one-shot <c>add</c> (decision 248), or a
/// named traits' <c>add</c> or <c>remove</c> (decision 249).
/// </summary>
/// <param name="Number">Its place among the data's effects.</param>
/// <param name="Kind">What it does.</param>
/// <param name="Stat">The one-shot's stat's key entity; <see cref="Entity.None"/> for another kind.</param>
/// <param name="Min">The one-shot's amount's least, in sim units.</param>
/// <param name="Max">Its most: the same for a number (decision 340).</param>
/// <param name="Traits">The named traits a traits' effect gives or takes, by bit; empty for a one-shot.</param>
/// <param name="Sources">An <c>add: { traits }</c>'s source for each of its traits (decision 350), the entity its stacks pair with; empty for another kind.</param>
/// <param name="Scope">Where it applies.</param>
/// <param name="Named">For a named template's scope, its companion's place; -1 otherwise.</param>
/// <param name="Section">For a relative scope, its section; null otherwise.</param>
/// <param name="Chance">A whole percent, 100 for always.</param>
/// <param name="Line">The line's key for draws (decision 340): its block, event and place, hashed.</param>
/// <param name="Text">The effect as written, for what's shown.</param>
internal sealed record CompiledEffect(
    int Number,
    EffectKind Kind,
    Entity Stat,
    long Min,
    long Max,
    int[] Traits,
    Entity[] Sources,
    WhileScope.ScopeKind Scope,
    int Named,
    Type? Section,
    long Chance,
    ulong Line,
    string Text
);
