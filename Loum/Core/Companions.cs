using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The templates' companions (decisions 228, 238 and 244): one plain entity per entry with a
/// prefab, a gauge's aside, made when the sim is built, holding the template's state in play in
/// <see cref="Live"/>; and on each of those prefabs, shared by its units, the link to the
/// companions up its chain in <see cref="Links"/>. The link holds Flecs ids, so it's static,
/// rebuilt with the prefabs whenever a sim is made: a save names a companion by its entry's key,
/// never by an id (decision 72). Made before the world's components are sealed.
/// </summary>
/// <remarks>
/// The link's words: first the chain, the companion of the prefab's own entry then of each entry
/// up its <c>is</c> chain, <see cref="Entity.None"/> past its top, <see cref="Depth"/> words; then
/// one word per scope the game declares (decision 208), in the order of <see cref="Scopes"/>:
/// the companion of the nearest entry of that section up the chain, <see cref="Entity.None"/>
/// when the chain has none (decision 241). <c>type</c> is the chain's first word.
/// </remarks>
internal sealed class Companions
{
    /// <summary>Registers the two components, sized for these counts.</summary>
    /// <param name="world">The world, its components not sealed yet.</param>
    /// <param name="traits">How many traits a unit's bits hold, thresholds' included: <see cref="TraitBits.TraitCount"/>.</param>
    /// <param name="depth">The longest <c>is</c> chain of an entry with a companion, the entry counted.</param>
    /// <param name="scopes">The sections declaring a scope word, in the data's order.</param>
    public Companions(World world, int traits, int depth, IReadOnlyList<Type> scopes)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentOutOfRangeException.ThrowIfNegative(traits);
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        Depth = depth;
        Scopes = scopes;
        Live = world.RegisterWords("Loum::LiveTraits", TraitBits.WordsFor(traits), ComponentKind.State);
        Links = world.RegisterWords("Loum::Companions", Math.Max(1, depth + scopes.Count), ComponentKind.SharedFixed);
    }

    /// <summary>The words of the link's chain: the longest <c>is</c> chain, its entry counted.</summary>
    public int Depth { get; }

    /// <summary>The sections declaring a scope word, in the data's order: the link's words after the chain's.</summary>
    public IReadOnlyList<Type> Scopes { get; }

    /// <summary>
    /// On a companion: what its template gains in play and passes down (a decree, a market's
    /// grant; empty in c1d). An average's zone isn't one: it stays the template's (decision 247).
    /// </summary>
    public WordsComponent Live { get; }

    /// <summary>On a prefab, shared by its units: the companions up its chain, then by scope.</summary>
    public WordsComponent Links { get; }

    /// <summary>The link's word holding the companion of the nearest entry of <paramref name="section"/>.</summary>
    /// <exception cref="ArgumentException">The section declares no scope word.</exception>
    public int ScopeWord(Type section)
    {
        for (var i = 0; i < Scopes.Count; i++)
        {
            if (Scopes[i] == section)
                return Depth + i;
        }

        throw new ArgumentException($"`{section.Name}` declares no scope word: no link to it.", nameof(section));
    }
}
