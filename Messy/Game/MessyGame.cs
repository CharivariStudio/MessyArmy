using Loum.Authoring;
using Loum.Core;

namespace Messy.Game;

/// <summary>
/// A new game of Messy (#104): the sim from the data, the seed and the factions picked (<see cref="MessyStart"/>),
/// with Messy's systems added (<see cref="MessySystems"/>), and the map they made. What a presenter hands its
/// session, by handles alone: it passes the sim on, never uses it (the presenter profile).
/// </summary>
public sealed class MessyGame
{
    private MessyGame(Sim sim, MessyMap map)
    {
        Sim = sim;
        Map = map;
    }

    /// <summary>The sim at tick 0, Messy's systems added: the caller owns it, a presenter's session once handed over.</summary>
    public Sim Sim { get; }

    /// <summary>The map the sim walks on, which a presenter draws once.</summary>
    public MessyMap Map { get; }

    /// <summary>A new game, its routes searched by the Mosaic (decision 434).</summary>
    /// <param name="data">The checked data, <c>BakedContent.Data</c> in a build.</param>
    /// <param name="seed">Every random stream comes from it: the same seed, the same game and map.</param>
    /// <param name="factions">The picks, by their handles: as many as <c>start.factions</c>.</param>
    /// <exception cref="ArgumentException">Not as many factions as <c>start.factions</c>, one picked twice, or one isn't of this data.</exception>
    /// <exception cref="InvalidOperationException">The data has no map, or too few walkable tiles for the units.</exception>
    public static MessyGame New(GameData data, ulong seed, params ReadOnlySpan<EntryKey<FactionEntry>> factions) =>
        New(data, seed, Search.Mosaic, factions);

    /// <summary>
    /// A new game as <see cref="New(GameData, ulong, ReadOnlySpan{EntryKey{FactionEntry}})"/> makes it, its routes
    /// searched by the search <paramref name="search"/> names, the word after <c>--search</c> (decision 433):
    /// <c>mosaic</c>, <c>jpsw</c> or <c>mosaic2</c>, the Mosaic library (#228). The presenter's door to the switch, which
    /// can't name <c>Loum.Core</c>'s
    /// <see cref="Search"/> (the presenter profile).
    /// </summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="search"/> is none of the words; or not as many factions as <c>start.factions</c>, one picked twice,
    /// or one isn't of this data.
    /// </exception>
    /// <exception cref="InvalidOperationException">The data has no map, or too few walkable tiles for the units, or units with a body under <c>jpsw</c> (decision 474).</exception>
    public static MessyGame New(
        GameData data,
        ulong seed,
        string search,
        params ReadOnlySpan<EntryKey<FactionEntry>> factions
    ) =>
        New(
            data,
            seed,
            search switch
            {
                "mosaic" => Search.Mosaic,
                "jpsw" => Search.Jpsw,
                "mosaic2" => Search.Mosaic2,
                _ => throw new ArgumentException(
                    $"`{search}` is no search: write `--search mosaic`, `--search jpsw` or `--search mosaic2`.",
                    nameof(search)
                ),
            },
            factions
        );

    /// <summary>
    /// A new game as <see cref="New(GameData, ulong, ReadOnlySpan{EntryKey{FactionEntry}})"/> makes it, its routes
    /// searched by <paramref name="search"/> (decision 433): what a presenter's <c>--search</c> picks.
    /// </summary>
    /// <exception cref="ArgumentException">Not as many factions as <c>start.factions</c>, one picked twice, or one isn't of this data.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="search"/> is no search.</exception>
    /// <exception cref="InvalidOperationException">The data has no map, or too few walkable tiles for the units, or units with a body under JPSW (decision 474).</exception>
    public static MessyGame New(
        GameData data,
        ulong seed,
        Search search,
        params ReadOnlySpan<EntryKey<FactionEntry>> factions
    )
    {
        ArgumentNullException.ThrowIfNull(data);
        var picks = new HashSet<Id<FactionEntry>>(); // looked up only (D2)
        foreach (var faction in factions)
        {
            if (!picks.Add(data.Id(faction)))
                throw new ArgumentException($"`{faction.Key}` is picked twice.", nameof(factions));
        }
        var sim = new Sim(seed, data, MessyStart.Of(data, picks));
        try
        {
            return new MessyGame(sim, MessySystems.Add(sim, data, search));
        }
        catch
        {
            sim.Dispose();
            throw;
        }
    }
}
