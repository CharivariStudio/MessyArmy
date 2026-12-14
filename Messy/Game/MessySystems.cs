using Loum.Authoring;
using Loum.Core;
using Messy.Game.Systems;

namespace Messy.Game;

/// <summary>
/// Messy's systems and the map they share (decisions 411 and 412): what a new game and a load both call, in the same
/// order, before the first tick.
/// </summary>
public static class MessySystems
{
    /// <summary>
    /// Adds Messy's systems to <paramref name="sim"/>: the map, generated from the sim's seed on a stream of its own,
    /// with the start's units placed on it, and its routes for each kind of movement, searched by the Mosaic (decision
    /// 434), the two edited together by <see cref="SetTerrain"/> (decision 507); then the walk, which runs
    /// <see cref="MoveUnit"/> on those routes; then the building sites, which run
    /// <see cref="Messy.Game.Commands.PlaceBuilding"/>, a building put on the map and its routes and spawned, and
    /// <see cref="Messy.Game.Commands.RemoveBuilding"/>, one taken off them and despawned
    /// (<see cref="ConstructionSystem"/>), after the walk, so it can be handed the walk to send its builders
    /// (<see cref="MovementSystem.Send"/>) and, once it builds (#282), a builder arriving builds on that tick, units
    /// having moved first (decision 513). Returns the map, for tests and tools: a presenter sees it through its session
    /// (decision 506).
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The data has no map, or lacks a terrain the generator gives tiles, or the map has fewer walkable tiles than mobile units.</exception>
    public static MessyMap Add(Sim sim, GameData data) => Add(sim, data, Search.Mosaic);

    /// <summary>
    /// As <see cref="Add(Sim, GameData)"/>, the walk's routes searched by <paramref name="search"/> (decision 433):
    /// what <c>--search</c> picks, the Mosaic or JPSW, so the two are watched on the same map and the same orders.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="search"/> is no search.</exception>
    /// <exception cref="InvalidOperationException">As <see cref="Add(Sim, GameData)"/>, or units with a body under JPSW, which keeps no radius (decision 474).</exception>
    public static MessyMap Add(Sim sim, GameData data, Search search) =>
        Add(sim, data, MovementSystem.SearchDelay, search);

    /// <summary>
    /// As <see cref="Add(Sim, GameData, Search)"/>, on <paramref name="map"/>, a map read from a file in place of the
    /// seed's generator (<see cref="MessyMapFile"/>, decisions 487 to 490), the start's units placed on it as on the
    /// generator's and its turns cut as the data says; no save holds it, a run on it taking none (decision 490).
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="map"/> isn't one <see cref="MessyMapFile"/> read.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="search"/> is no search.</exception>
    /// <exception cref="InvalidOperationException">The map has fewer tiles every unit can stand on than mobile units, or units with a body under JPSW (decision 474).</exception>
    public static MessyMap Add(Sim sim, GameData data, Search search, MessyMap map)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(map);
        if (!map.ReadOnly)
        {
            throw new ArgumentException(
                "Only a map MessyMapFile read is added this way (decision 490): a new game's comes from its seed.",
                nameof(map)
            );
        }
        return Add(sim, _ => map, MovementSystem.SearchDelay, search, data.Settings<MapSettings>().Cuts);
    }

    /// <summary>
    /// As <see cref="Add(Sim, GameData)"/>, a waypoint coming <paramref name="delay"/> ticks after it's asked in
    /// place of <see cref="MovementSystem.SearchDelay"/>: what the delay is measured with (decision 415), and no word
    /// of the data; a need seen to sent where <paramref name="needs"/> says, a test's, until #326's PR 4 picks it
    /// (decision 513).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="delay"/> is below 1.</exception>
    internal static MessyMap Add(
        Sim sim,
        GameData data,
        int delay,
        Search search = Search.Mosaic,
        NeedTarget? needs = null
    )
    {
        ArgumentNullException.ThrowIfNull(data);
        var settings = data.Settings<MapSettings>();
        var size = settings.Size;
        if (size < 1)
            throw new InvalidOperationException("The data has no map: write `map: { size: 64 }`.");
        var terrains = MessyTerrains.Of(data);
        var objects = MessyObjects.Of(data);
        // Decision 449: a load's map is the save's, read before the systems are set up; a new sim's, the generator's.
        return Add(
            sim,
            setup =>
                MessyMapSave.Loaded(setup, terrains, objects)
                ?? MessyMap.Generate(terrains, objects, (int)size, setup.Random),
            delay,
            search,
            settings.Cuts,
            saved: true,
            needs: needs
        );
    }

    /// <summary>
    /// As <see cref="Add(Sim, GameData)"/>, on an exact grid a test made (decision 412): no word of the data, and no table
    /// of a save's (decision 449), the test giving its grid again to a load. Its turns are cut as <paramref name="cuts"/>
    /// says, <see cref="TurnCuts.Default"/> as the data's are unless it says otherwise (decision 469), and wrapped round
    /// the corners they bend at unless <paramref name="wraps"/> says not, on arcs of each route kind's radius (decision
    /// 474), or of <paramref name="radius"/> for every kind where a test gives one, the routes' own radii unchanged:
    /// decision 470's tests of the wrap alone, under either search; a need seen to sent where <paramref name="needs"/>
    /// says (decision 513).
    /// </summary>
    internal static MessyMap Add(
        Sim sim,
        MessyMap map,
        int delay = MovementSystem.SearchDelay,
        Search search = Search.Mosaic,
        int patch = MapSystem.PatchBytes,
        TurnCuts? cuts = null,
        bool wraps = true,
        int radius = 0,
        NeedTarget? needs = null
    ) => Add(sim, _ => map, delay, search, cuts ?? TurnCuts.Default, patch, wraps: wraps, radius: radius, needs: needs);

    // `patch` is a test's: about how many bytes of costs an edit hands the routes at once, in place of
    // `MapSystem.PatchBytes`, so a small map's edit goes in several bands. `saved`, the data's map's: a save holds it
    // (decision 449), where a test's exact grid comes from the test again, as decision 412 has it. `needs`, a test's:
    // where a need seen to goes (decision 513), none until #326's PR 4.
    private static MessyMap Add(
        Sim sim,
        Func<SystemSetup, MessyMap> map,
        int delay,
        Search search,
        TurnCuts cuts,
        int patch = MapSystem.PatchBytes,
        bool saved = false,
        bool wraps = true,
        int radius = 0,
        NeedTarget? needs = null
    )
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(patch, 1);
        MapSystem? mapping = null;
        sim.Add(setup => mapping = new MapSystem(setup, map(setup), saved, search, patch));
        var made = mapping!; // !: Add ran the factory
        MovementSystem? walking = null;
        sim.Add(setup => walking = new MovementSystem(setup, made, delay, cuts, wraps, radius));
        var walks = walking!; // !: Add ran the factory
        sim.Add(setup => new ConstructionSystem(setup, made, walks));
        sim.Add(setup => new NeedsSystem(setup, walks, needs));
        return made.Map;
    }
}
