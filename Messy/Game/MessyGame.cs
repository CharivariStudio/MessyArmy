using Loum.Authoring;
using Loum.Core;

namespace Messy.Game;

/// <summary>
/// Starts a new game of Messy: its sim, made from the game's data, a seed and the factions picked, ready to hand to a
/// presenter's session, <c>new SimSession(MessyGame.New(BakedContent.Data, seed, factions).Sim)</c>. A presenter only
/// passes the sim on: everything it shows comes through the session.
/// </summary>
/// <remarks>
/// #104. The start is <see cref="MessyStart"/>'s, the systems <see cref="MessySystems"/>', and the map they made is
/// kept beside the sim for tests and tools. The presenter profile refuses the sim's members and <see cref="Map"/>
/// (decision 506).
/// </remarks>
public sealed class MessyGame
{
    private MessyGame(Sim sim, MessyMap map)
    {
        Sim = sim;
        Map = map;
    }

    /// <summary>
    /// The game's sim at tick 0, Messy's systems added: hand it to a new <c>SimSession</c>, which owns it from then on.
    /// Until then it's the caller's to dispose.
    /// </summary>
    public Sim Sim { get; }

    /// <summary>
    /// The map the sim walks on, for tests, tools and the smoke runs: a presenter sees it through its session alone
    /// (decision 506), its profile refusing this.
    /// </summary>
    public MessyMap Map { get; }

    /// <summary>
    /// A new game on the map the seed makes: what a game starts with. The same data, seed and factions always make the
    /// same game.
    /// </summary>
    /// <remarks>Its routes are searched by the Mosaic (decision 434).</remarks>
    /// <param name="data">The checked data, <c>BakedContent.Data</c> in a build.</param>
    /// <param name="seed">Every random stream comes from it: the same seed, the same game and map.</param>
    /// <param name="factions">The picks, by their handles: as many as <c>start.factions</c>.</param>
    /// <returns>The new game, its <see cref="Sim"/> at tick 0.</returns>
    /// <exception cref="ArgumentException">Not as many factions as <c>start.factions</c>, one picked twice, or one isn't of this data.</exception>
    /// <exception cref="InvalidOperationException">The data has no map, or too few walkable tiles for the units.</exception>
    public static MessyGame New(GameData data, ulong seed, params ReadOnlySpan<EntryKey<FactionEntry>> factions) =>
        New(data, seed, Search.Mosaic, factions);

    /// <summary>
    /// A new game as <see cref="New(GameData, ulong, ReadOnlySpan{EntryKey{FactionEntry}})"/> makes it, its routes
    /// found by the search <paramref name="search"/> names: <c>mosaic</c>, the game's, or <c>jpsw</c>, kept to compare
    /// the two. What a presenter's <c>--search</c> picks, in a dev build.
    /// </summary>
    /// <remarks>
    /// Decision 433: the word after <c>--search</c>. The presenter's door to the switch, since it can't name
    /// <c>Loum.Core</c>'s <see cref="Search"/> (the presenter profile).
    /// </remarks>
    /// <param name="data">The checked data, <c>BakedContent.Data</c> in a build.</param>
    /// <param name="seed">Every random stream comes from it: the same seed, the same game and map.</param>
    /// <param name="search">The search, by its word: <c>mosaic</c> or <c>jpsw</c>.</param>
    /// <param name="factions">The picks, by their handles: as many as <c>start.factions</c>.</param>
    /// <returns>The new game, its <see cref="Sim"/> at tick 0.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="search"/> is neither word; or not as many factions as <c>start.factions</c>, one picked twice,
    /// or one isn't of this data.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The data has no map, or too few walkable tiles for the units, or units with a body under <c>jpsw</c>, which
    /// routes points only.
    /// </exception>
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
    /// map the file at <paramref name="map"/> holds in place of the seed's, or on the seed's map when
    /// <paramref name="map"/> is null: what a presenter's <c>--map</c> picks, in a dev build. A map read from a file
    /// can't be edited: every command that would edit it is refused.
    /// </summary>
    /// <remarks>
    /// Decisions 487 to 490: the file is in the Mosaic library's test format, read by <see cref="MessyMapFile"/>.
    /// Units with a body are refused under <c>jpsw</c> by decision 474.
    /// </remarks>
    /// <param name="data">The checked data, <c>BakedContent.Data</c> in a build.</param>
    /// <param name="seed">Every random stream comes from it: the same seed, the same game.</param>
    /// <param name="search">The search, by its word: <c>mosaic</c> or <c>jpsw</c>.</param>
    /// <param name="map">The map file's path, or null for the seed's map.</param>
    /// <param name="factions">The picks, by their handles: as many as <c>start.factions</c>.</param>
    /// <returns>The new game, its <see cref="Sim"/> at tick 0.</returns>
    /// <exception cref="ArgumentException">
    /// As <see cref="New(GameData, ulong, string, ReadOnlySpan{EntryKey{FactionEntry}})"/>, or <paramref name="map"/>
    /// names no file.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The data has no terrain, or cuts tiles into sub-tiles it can't; or the map has fewer tiles every unit can stand
    /// on than mobile units, or there are units with a body under <c>jpsw</c>, which routes points only.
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
    ) => New(data, seed, search, map, 0, factions);

    /// <summary>
    /// A new game as <see cref="New(GameData, ulong, string, string, ReadOnlySpan{EntryKey{FactionEntry}})"/> makes
    /// it, its sim's work each tick split over <paramref name="threads"/> threads: more for a sim running on a thread
    /// of its own, which shares the cores with fewer of the engine's. The game is the same whatever the number.
    /// </summary>
    /// <remarks>
    /// Decisions 182 and 187: 0 is the sim's default, half the cores, 2 to 4. #404: the Godot host gives the cores less
    /// two with its sim on a worker.
    /// </remarks>
    /// <param name="data">The checked data, <c>BakedContent.Data</c> in a build.</param>
    /// <param name="seed">Every random stream comes from it: the same seed, the same game.</param>
    /// <param name="search">The search, by its word: <c>mosaic</c> or <c>jpsw</c>.</param>
    /// <param name="map">The map file's path, or null for the seed's map.</param>
    /// <param name="threads">
    /// The threads its work splits over, the sim's own among them: 0 for the sim's default, 1 for none but its own.
    /// </param>
    /// <param name="factions">The picks, by their handles: as many as <c>start.factions</c>.</param>
    /// <returns>The new game, its <see cref="Sim"/> at tick 0.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="threads"/> is negative.</exception>
    /// <exception cref="ArgumentException">
    /// As <see cref="New(GameData, ulong, string, string, ReadOnlySpan{EntryKey{FactionEntry}})"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// As <see cref="New(GameData, ulong, string, string, ReadOnlySpan{EntryKey{FactionEntry}})"/>.
    /// </exception>
    /// <exception cref="Loum.Core.MapFileException">The file isn't a map this data can play: its line and why.</exception>
    /// <exception cref="IOException">The file can't be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file can't be read.</exception>
    public static MessyGame New(
        GameData data,
        ulong seed,
        string search,
        string? map,
        int threads,
        params ReadOnlySpan<EntryKey<FactionEntry>> factions
    )
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfNegative(threads);
        var searched = SearchOf(search); // the word first: a bad one is said before a file is read
        if (map is null)
            return New(data, seed, searched, factions, null, threads);
        if (map.Length == 0)
            throw new ArgumentException("`--map` names no file: write `-- --map <file>`.", nameof(map));
        var read = MessyMapFile.Read(data, map); // before the sim: a file refused leaves nothing to free
        return New(data, seed, searched, factions, read, threads);
    }

    /// <summary>
    /// A new game as <see cref="New(GameData, ulong, ReadOnlySpan{EntryKey{FactionEntry}})"/> makes it, its routes
    /// found by <paramref name="search"/>. A presenter can't name <see cref="Search"/>: it picks by word, with
    /// <see cref="New(GameData, ulong, string, ReadOnlySpan{EntryKey{FactionEntry}})"/>.
    /// </summary>
    /// <remarks>Decision 433; units with a body are refused under JPSW by decision 474.</remarks>
    /// <param name="data">The checked data, <c>BakedContent.Data</c> in a build.</param>
    /// <param name="seed">Every random stream comes from it: the same seed, the same game and map.</param>
    /// <param name="search">The search.</param>
    /// <param name="factions">The picks, by their handles: as many as <c>start.factions</c>.</param>
    /// <returns>The new game, its <see cref="Sim"/> at tick 0.</returns>
    /// <exception cref="ArgumentException">Not as many factions as <c>start.factions</c>, one picked twice, or one isn't of this data.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="search"/> is no search.</exception>
    /// <exception cref="InvalidOperationException">
    /// The data has no map, or too few walkable tiles for the units, or units with a body under JPSW, which routes
    /// points only.
    /// </exception>
    public static MessyGame New(
        GameData data,
        ulong seed,
        Search search,
        params ReadOnlySpan<EntryKey<FactionEntry>> factions
    ) => New(data, seed, search, factions, null, 0);

    // A new game on `map`, a map a file held, or the seed's generator's when it's null, its passes split over
    // `threads`.
    private static MessyGame New(
        GameData data,
        ulong seed,
        Search search,
        ReadOnlySpan<EntryKey<FactionEntry>> factions,
        MessyMap? map,
        int threads
    )
    {
        ArgumentNullException.ThrowIfNull(data);
        var picks = new HashSet<Id<FactionEntry>>(); // looked up only (D2)
        foreach (var faction in factions)
        {
            if (!picks.Add(data.Id(faction)))
                throw new ArgumentException($"`{faction.Key}` is picked twice.", nameof(factions));
        }
        var sim = new Sim(seed, data, MessyStart.Of(data, picks), threads);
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
