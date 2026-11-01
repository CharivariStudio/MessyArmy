using Loum.Authoring;
using Loum.Core;

namespace Messy.Game;

/// <summary>
/// Messy's start (decisions 73 to 75): the player picks two factions, and each brings its
/// <c>recruits</c>. Messy's rule, kept out of Loum, which gets a plain <see cref="SimStart"/>.
/// </summary>
public static class MessyStart
{
    /// <summary>The start of a game with <paramref name="first"/> and <paramref name="second"/>: the first's recruits, then the second's.</summary>
    /// <param name="data">The data the sim is made with: both factions are its own.</param>
    /// <exception cref="ArgumentException">The same faction is picked twice (decision 112).</exception>
    /// <exception cref="InvalidOperationException">A faction comes from another load of the data.</exception>
    public static SimStart Of(GameData data, Id<FactionEntry> first, Id<FactionEntry> second)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        if (first == second)
            throw new ArgumentException($"Pick two different factions: {data.Key(first)} is picked twice.", nameof(second));
        var start = SimStart.Empty;
        foreach (var faction in (ReadOnlySpan<Id<FactionEntry>>)[first, second])
            foreach (var (unit, count) in data.Entry(faction).Recruits)
                start = start.Spawn(unit, count);
        return start;
    }
}
