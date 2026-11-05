using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The templates' companions (decisions 228, 238 and 244): one plain entity per entry with a
/// prefab, a gauge's aside, made when the sim is built, holding the template's state in play in
/// <see cref="Live"/> and its composed view in <see cref="View"/>; and the relationships from a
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
    /// <param name="scopes">The sections declaring a scope word, in the data's order.</param>
    public Companions(World world, int traits, int view, IReadOnlyList<Type> scopes)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentOutOfRangeException.ThrowIfNegative(traits);
        ArgumentOutOfRangeException.ThrowIfLessThan(view, 1);
        Scopes = scopes;
        Live = world.RegisterWords("Loum::LiveTraits", TraitBits.WordsFor(traits), ComponentKind.State);
        View = world.RegisterWords("Loum::TemplateView", 2 * view, ComponentKind.State);
        Type = world.CreateRelationship("Loum::Type", RelationshipTraits.Exclusive);
        _scopes = new Relationship[scopes.Count];
        for (var i = 0; i < _scopes.Length; i++)
            _scopes[i] = world.CreateRelationship($"Loum::Scope::{scopes[i].Name}", RelationshipTraits.Exclusive);
    }

    /// <summary>The sections declaring a scope word, in the data's order: one relationship each.</summary>
    public IReadOnlyList<Type> Scopes { get; }

    /// <summary>
    /// On a companion: what its template gains in play and passes down (a decree, a market's
    /// grant; empty in c1d). An average's zone isn't one: it stays the template's (decision 247).
    /// </summary>
    public WordsComponent Live { get; }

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
