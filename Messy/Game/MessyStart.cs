using Loum.Authoring;
using Loum.Core;

namespace Messy.Game;

/// <summary>
/// Messy's start (decisions 73 to 75 and 120): the player picks as many factions as the data's
/// <c>start.factions</c> says, and each brings its <c>recruits</c>. Messy's rule, kept out of Loum,
/// which gets a plain <see cref="SimStart"/>.
/// </summary>
public static class MessyStart
{
    /// <summary>The start of a game with <paramref name="factions"/>: each one's recruits, in the order of the factions' ids.</summary>
    /// <param name="data">The data the sim is made with: every faction is its own.</param>
    /// <param name="factions">
    /// The picks: a set, so none is picked twice. Only its members count, each by reference: neither
    /// its order nor its comparer changes anything.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Not as many factions as <c>start.factions</c>, or one isn't of this data (decision 112).
    /// </exception>
    public static SimStart Of(GameData data, IReadOnlySet<Id<FactionEntry>> factions)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(factions);
        var ids = data.Ids<FactionEntry>();
        var picked = new bool[ids.Length];
        var count = 0;
        // D2: the set is only read here, each pick marked by its place in the data, so the set's
        // order changes nothing; by reference, so a comparer of its own can't pass another load's
        // id for this one's, nor count one faction twice.
        foreach (var pick in factions)
        {
            var at = -1;
            for (var i = 0; i < ids.Length && at < 0; i++)
            {
                if (ReferenceEquals(ids[i], pick))
                    at = i;
            }

            if (at < 0)
            {
                throw new ArgumentException(
                    "A picked faction isn't one of this data's: take the picks from the data the sim is made with.",
                    nameof(factions)
                );
            }

            if (!picked[at])
            {
                picked[at] = true;
                count++;
            }
        }
        var expected = data.Settings<StartSettings>().Factions;
        if (count != expected)
        {
            throw new ArgumentException(
                $"Pick {expected} faction{(expected == 1 ? "" : "s")} (`start.factions`): {count} {(count == 1 ? "is" : "are")} picked.",
                nameof(factions)
            );
        }
        // The data's order: the spawn order is the units' order in the world.
        var start = SimStart.Empty;
        for (var i = 0; i < ids.Length; i++)
        {
            if (picked[i])
            {
                foreach (var (unit, recruits) in data.Entry(ids[i]).Recruits)
                    start = start.Spawn(unit, recruits);
            }
        }

        return start;
    }
}
