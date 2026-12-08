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

    /// <summary>
    /// The map the sim walks on, for tests, tools and the smoke runs: a presenter sees it through its session alone
    /// (decision 506), its profile refusing this.
    /// </summary>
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
    /// <c>mosaic</c> or <c>jpsw</c>. The presenter's door to the switch, which can't name <c>Loum.Core</c>'s
    /// <see cref="Search"/> (the presenter profile).
    /// </summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="search"/> is neither word; or not as many factions as <c>start.factions</c>, one picked twice,
    /// or one isn't of this data.
    /// </exception>
    /// <exception cref="InvalidOperationException">The data has no map, or too few walkable tiles for the units, or units with a body under <c>jpsw</c> (decision 474).</exception>
    public static MessyGame New(
        GameData data,
        ulong seed,
        string search,
        params ReadOnlySpan<EntryKey<FactionEntry>> factions
    ) => New(data, seed, SearchOf(search), factions);

    // The search the word after `--search` names (decision 433).
    private static Search SearchOf(string search) =>
        search switch
        {
            "mosaic" => Search.Mosaic,
            "jpsw" => Search.Jpsw,
            _ => throw new ArgumentException(
                $"`{search}` is no search: write `--search mosaic` or `--search jpsw`.",
                nameof(search)
            ),
        };

    /// <summary>
    /// A new game as <see cref="New(GameData, ulong, string, ReadOnlySpan{EntryKey{FactionEntry}})"/> makes it, on the
    /// map the file at <paramref name="map"/> holds in place of the seed's generator (decisions 487 to 490,
    /// <see cref="MessyMapFile"/>), read-only; the seed's map when <paramref name="map"/> is null: what a presenter's
    /// <c>--map</c> picks, in a dev build.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// As <see cref="New(GameData, ulong, string, ReadOnlySpan{EntryKey{FactionEntry}})"/>, or <paramref name="map"/>
    /// names no file.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The data has no terrain, or cuts tiles into sub-tiles it can't; or the map has fewer tiles every unit can stand
    /// on than mobile units, or there are units with a body under <c>jpsw</c> (decision 474).
    /// </exception>
    /// <exception cref="Loum.Core.MapFileException">The file isn't a map this data can play: its line and why.</exception>
    /// <exception cref="IOException">The file can't be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file can't be read.</exception>
    public static MessyGame New(
        GameData data,
        ulong seed,
        string search,
        string? map,
        params ReadOnlySpan<EntryKey<FactionEntry>> factions
    )
    {
        ArgumentNullException.ThrowIfNull(data);
        if (map is null)
            return New(data, seed, search, factions);
        var searched = SearchOf(search); // the word first: a bad one is said before a file is read
        if (map.Length == 0)
            throw new ArgumentException("`--map` names no file: write `-- --map <file>`.", nameof(map));
        var read = MessyMapFile.Read(data, map); // before the sim: a file refused leaves nothing to free
        return New(data, seed, searched, factions, read);
    }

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
    ) => New(data, seed, search, factions, null);

    // A new game on `map`, a map a file held, or the seed's generator's when it's null.
    private static MessyGame New(
        GameData data,
        ulong seed,
        Search search,
        ReadOnlySpan<EntryKey<FactionEntry>> factions,
        MessyMap? map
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
            return new MessyGame(
                sim,
                map is null ? MessySystems.Add(sim, data, search) : MessySystems.Add(sim, data, search, map)
            );
        }
        catch
        {
            sim.Dispose();
            throw;
        }
    }
}
