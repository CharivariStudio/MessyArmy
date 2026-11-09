using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The templates' companions (decisions 228, 238 and 244): one plain entity per entry with a
/// prefab, a gauge's aside, made when the sim is built, holding the template's state in play in
/// <see cref="Live"/> (from its <c>shared</c> blocks, its <c>while</c>s, <see cref="Effects"/> and
/// <see cref="Removed"/>) and its composed view in <see cref="View"/>; and the relationships from a
/// prefab to them (decision 255), copied to its units at spawn: <see cref="Type"/> to its own
/// entry's companion, and one per scope the game declares (decision 208) to the nearest entry of
/// that section up its chain, none when the chain has none (decision 241). Each relationship is
/// exclusive (decision 266): a unit has one type, one faction, one family. The pairs hold Flecs
/// ids, so they're static, rebuilt with the prefabs whenever a sim is made: a save names a
/// companion by its entry's key, never by an id (decision 72). Made before the world's components
/// are sealed.
/// </summary>
internal sealed class Companions
{
    private readonly Relationship[] _scopes; // by place in Scopes

    /// <summary>Registers the components and makes the relationships, sized for these counts.</summary>
    /// <param name="world">The world, its components not sealed yet.</param>
    /// <param name="traits">How many traits a unit's bits hold, thresholds' included: <see cref="TraitBits.TraitCount"/>.</param>
    /// <param name="view">A template's view's words: <see cref="TraitBits.Template"/>'s.</param>
    /// <param name="scopes">The sections declaring a scope word, in the data's order, each with its word.</param>
    /// <param name="whiles">How many bits a type's <c>while</c>s take: <see cref="WhileRegistry.TypeCount"/>.</param>
    /// <param name="stats">How many stats the data declares: <see cref="PassedMods"/> holds a sum for each.</param>
    /// <param name="ownable">How many of them a type may hold as its own: <see cref="Passed"/> says for each what still reaches the units.</param>
    public Companions(
        World world,
        int traits,
        int view,
        IReadOnlyList<(Type Section, string Word)> scopes,
        int whiles = 0,
        int stats = 0,
        int ownable = 0
    )
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentOutOfRangeException.ThrowIfNegative(traits);
        ArgumentOutOfRangeException.ThrowIfLessThan(view, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(whiles);
        ArgumentOutOfRangeException.ThrowIfNegative(stats);
        ArgumentOutOfRangeException.ThrowIfNegative(ownable);
        Scopes = [.. scopes.AsValueEnumerable().Select(static s => s.Section)];
        Live = world.RegisterWords("Loum::LiveTraits", TraitBits.WordsFor(traits), ComponentKind.State);
        View = world.RegisterWords("Loum::TemplateView", 2 * view, ComponentKind.State);
        Holds = world.RegisterWords("Loum::TypeHolds", TraitBits.WordsFor(whiles), ComponentKind.State);
        // Decisions 272, 332, 333 and 353: what passes down, what flipped since the units read it,
        // then for every stat and for each stat a type may own what the type counts of it.
        Passed = world.RegisterWords(
            "Loum::PassedTraits",
            PassedAt(1 + ownable, TraitBits.WordsFor(traits)),
            ComponentKind.State
        );
        // Decision 332: each stat's sums, then whether they changed this tick.
        PassedMods = world.RegisterWords("Loum::PassedMods", (ModWords * stats) + 1, ComponentKind.State);
        Thresholds = world.RegisterWords("Loum::TypeThresholds", TraitBits.WordsFor(traits), ComponentKind.State);
        Effects = world.RegisterWords("Loum::TypeEffectTraits", TraitBits.WordsFor(traits), ComponentKind.State);
        Removed = world.RegisterWords("Loum::RemovedTraits", TraitBits.WordsFor(traits), ComponentKind.State);
        Type = world.CreateRelationship("Loum::Type", RelationshipTraits.Exclusive);
        _scopes = new Relationship[scopes.Count];
        // By its word, which names one section (DataShapes.Combine): two structs may share a short name in two namespaces.
        for (var i = 0; i < _scopes.Length; i++)
            _scopes[i] = world.CreateRelationship($"Loum::Scope::{scopes[i].Word}", RelationshipTraits.Exclusive);
    }

    /// <summary>The sections declaring a scope word, in the data's order: one relationship each.</summary>
    public IReadOnlyList<Type> Scopes { get; }

    /// <summary>The words one stat's sums take in <see cref="PassedMods"/>: a <see cref="StatMods"/>'s eight longs.</summary>
    public const int ModWords = 8;

    /// <summary>
    /// On a companion: what its type holds through <c>shared</c>, each with what it includes
    /// (decisions 272 and 333): its blocks' includes from the build, and what the <c>while</c>s
    /// running on it grant (decision 287). An average's zone isn't one: it stays the template's (decision 247).
    /// </summary>
    public WordsComponent Live { get; }

    /// <summary>
    /// On a companion: the thresholds on its value that hold (decision 336), its own stat's or its
    /// average's, by their hidden traits' bits; each one's margin kept by its bit. Its view holds them.
    /// </summary>
    public WordsComponent Thresholds { get; }

    /// <summary>
    /// On a companion: the named traits effects gave its type (decision 348), until an effect takes
    /// them; each held with what it includes. Only the trait named.
    /// </summary>
    public WordsComponent Effects { get; }

    /// <summary>
    /// On a companion: the named traits an effect took from what its <c>shared</c> blocks include
    /// (decision 346), until an effect adds them again: its <see cref="Live"/> holds them no more,
    /// nor what it holds only through them.
    /// </summary>
    public WordsComponent Removed { get; }

    /// <summary>On a companion: which of the <c>while</c>s running on its type hold, by type bit (<see cref="WhileRegistry.WhileInfo.TypeSlot"/>).</summary>
    public WordsComponent Holds { get; }

    /// <summary>
    /// On a companion: what passes down to the units below it (decisions 272 and 333), its
    /// <see cref="Live"/> with its chain's; then the bits of it that flipped since its units last
    /// read it, or whose count did; then a slice for every stat and one for each stat a type may hold
    /// as its own (decision 334), at <see cref="PassedAt"/>: the traits whose modifiers on it the
    /// type counts with their once (decision 351), held below the first level of the chain owning it
    /// (decision 332), every level where none does; then those it passes as stacks only, which a
    /// unit holding them otherwise counts its once of (decision 353). A unit's chunk reads its
    /// type's up the relationship.
    /// </summary>
    public WordsComponent Passed { get; }

    /// <summary>
    /// Where a slice of <see cref="Passed"/> starts, in words: slice 0 for every stat, 1 + its slot
    /// for a stat a type may own; the traits the type counts with their once there, then
    /// <paramref name="words"/> on, those it passes as stacks only. The slice past the last is the size.
    /// </summary>
    public static int PassedAt(int slice, int words) => (2 + (2 * slice)) * words;

    /// <summary>
    /// On a companion: the modifier sums what passes down gives each stat (decision 332), one
    /// <see cref="StatMods"/> per stat by its key, <see cref="ModWords"/> words each, but those its
    /// prefab counts already (decision 153) and those on a stat a level of its chain holds as its
    /// own, from that level up (decision 332): what the stats pass adds once per chunk; then one
    /// word, not zero when they changed this tick, so the stats pass computes its units again whole.
    /// </summary>
    public WordsComponent PassedMods { get; }

    /// <summary>
    /// On a companion: its view (decision 238), its entry's static traits, the live ones up its
    /// chain and its averages' zones, then the bits of it that differ from what its units were
    /// last evaluated against (decisions 246 and 268), each half <see cref="TraitBits.Template"/>'s
    /// words. Written by the sim's thread before each evaluation; a unit's chunk reads it up a
    /// relationship.
    /// </summary>
    public WordsComponent View { get; }

    /// <summary>From a prefab, and its units, to its own entry's companion: a condition's <c>type</c> scope.</summary>
    public Relationship Type { get; }

    /// <summary>The relationship from a prefab to the nearest entry of <paramref name="section"/> up its chain.</summary>
    /// <exception cref="ArgumentException">The section declares no scope word.</exception>
    public Relationship Scope(Type section)
    {
        for (var i = 0; i < Scopes.Count; i++)
        {
            if (Scopes[i] == section)
                return _scopes[i];
        }

        throw new ArgumentException(
            $"`{section.Name}` declares no scope word: no relationship to it.",
            nameof(section)
        );
    }
}

/// <summary>
/// On a companion holding stats (decisions 288 and 334): the type-stats pass computes and decays
/// them; the units' stats and decay passes never match it.
/// </summary>
[Tag]
internal readonly record struct TypeOwnStats;
