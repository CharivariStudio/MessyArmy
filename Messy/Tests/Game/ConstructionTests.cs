using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Game.Systems;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>Every site under construction: its id and its construction.</summary>
[Loum.Ecs.Read<SimId>, Loum.Ecs.Read<Construction>]
internal readonly partial struct ConstructionQuery;

/// <summary>
/// A site built (#282): placed, it holds its <see cref="Construction"/>, none for one of no points, built as it's
/// placed; its builders standing at their spot add their <c>builder.rate</c> each tick, modifiers and all, once they
/// fill its <c>requires.families</c>, and on with whoever is there; at its points it's built, its construction taken
/// off, every builder's job completed, <see cref="SiteBuilt"/> told once, in id order on one tick, and an order for it
/// refused <see cref="BuilderRefusal.AlreadyBuilt"/>.
/// </summary>
public sealed class ConstructionTests
{
    private const int Size = 64;

    private const int Task = 1;

    // The units start a tile each round the map's centre: the sites go east of them.
    private const int East = 40;

    private static Ref<JobEntry> Build => Data.Id(Jobs.Build).AsRef;

    private static Ref<JobEntry> Improve => Data.Id(Jobs.ImproveNeed).AsRef;

    private const int Need = 0;

    private static readonly EntryKey<BuildingEntry> Shed = new("shed");

    private static readonly EntryKey<BuildingEntry> Hut = new("hut");

    // The points data with a shed of one tile and 10 points, and a hut of one tile and 100 points waiting for a scout (a
    // goblin, the start's goblins being scouts and its orcs brutes) and any one more builder.
    internal static readonly GameData Data = GameDataFileTests.EditedPoints(
        "buildings.yaml",
        static text =>
        {
            const string Types = "  types:\n";
            return text.Replace(
                Types,
                Types
                    + "    shed:\n      look: { name: \"Shed\", description: \"\" }\n      traits:\n        footprint: { tiles: [ \"#\" ] }\n"
                    + "        constructible: { points: 10 }\n"
                    + "    hut:\n      look: { name: \"Hut\", description: \"\" }\n      traits:\n        footprint: { tiles: [ \"#\" ] }\n"
                    + "        constructible: { points: 100, requires: { families: { scout: 1, any: 1 } } }\n",
                StringComparison.Ordinal
            );
        }
    );

    // `Size` tiles of grass, no map object.
    private static MessyMap Map()
    {
        var terrains = MessyTerrains.Of(Data);
        var tiles = new byte[Size * Size];
        Array.Fill(tiles, (byte)terrains.Place(Terrains.Grass));
        return new MessyMap(terrains, Size, tiles, MessyObjects.Of(Data), []);
    }

    // Messy's systems on the open map, the walk's tests' start (three goblins, three orcs), a need seen to sent where
    // `needs` says; its rejections, job events, sites and built sites watched.
    private static (Sim Sim, MovementTests.Look Look, NeedLayerTests.Jobs Jobs, Sites Sites) New(
        NeedTarget? needs = null
    )
    {
        var factions = new HashSet<Id<FactionEntry>> { Data.Id(Factions.Goblin), Data.Id(Factions.Orc) };
        var sim = SimColumns.NewSplit(1, Data, MessyStart.Of(Data, factions), 1, rowsPerWorker: 4, pathWorkers: 0);
        try
        {
            MessySystems.Add(sim, Map(), needs: needs);
        }
        catch
        {
            sim.Dispose(); // a refusal: the world freed
            throw;
        }
        var look = MovementTests.Look.On(sim);
        NeedLayerTests.Jobs? jobs = null;
        sim.Watch(setup => jobs = new NeedLayerTests.Jobs(setup));
        return (sim, look, jobs!, Sites.On(sim)); // !: Watch ran the factory
    }

    // The start's units of `units.<key>`, by id.
    private static SimId[] Units(Sim sim, string key) =>
        [.. MovementTests.Ids(sim).AsValueEnumerable().Where(id => SimUnits.TemplateOf(sim, id) == $"units.{key}")];

    // A `building` placed with its centre on tile (`x`, `y`) by a command, run on a step of its own: its id, the next
    // spawn's, given as the step spawns it.
    private static SimId Place(Sim sim, EntryKey<BuildingEntry> building, int x, int y)
    {
        var site = SimUnits.Next(sim);
        sim.Send(0, PlaceBuilding.Of(Data, building, x, y));
        sim.Step();
        return site;
    }

    // A building of one tile standing on tile (`x`, `y`): where its builders stand, the tile below's centre.
    private static Position SpotOf(int x, int y) => MessyMap.Centre(x, y + 1);

    // A point's worth of a tick's rates: Bounded.Scale × ticks per second.
    private static long PerPoint => (long)Bounded.Scale * Data.TicksPerSecond;

    // What builders have put into a site, in a tick's rates: its whole points and the part of the next.
    private static long Done(Construction? construction) =>
        (construction!.Value.Progress * PerPoint) + construction.Value.Part; // !: a site under construction

    // `builder.rate` of `unit` as its pass reads it, modifiers applied: hundredths of a point per second.
    private static int Rate(Sim sim, SimId unit) => SimStats.Value(sim, unit, Stats.Builder.Rate);

    private static Position At(MovementTests.Look look, SimId unit) =>
        look.Units().AsValueEnumerable().Single(u => u.Id == unit).At;

    private static Walk WalkOf(MovementTests.Look look, SimId unit) =>
        look.Units().AsValueEnumerable().Single(u => u.Id == unit).Walk;

    // Steps `sim` until `done` holds, at most `most` ticks: whether it came to hold.
    private static bool StepUntil(Sim sim, Func<bool> done, int most = 600)
    {
        for (var tick = 0; tick < most && !done(); tick++)
            sim.Step();
        return done();
    }

    private static int[] Reasons(MovementTests.Look look) =>
        look.Rejected.AsValueEnumerable().Select(static r => r.Reason).ToArray();

    /// <summary>What a watcher reads of the sites under construction, and the sites built.</summary>
    internal sealed class Sites(WatchSetup setup) : IWatcher
    {
        private readonly ConstructionQuery _sites = ConstructionQuery.Build(setup.View);
        private readonly WatchReader<SiteBuilt> _built = setup.Events<SiteBuilt>();

        public List<SimId> Built { get; } = [];

        public void Watch(in Tick tick)
        {
            foreach (var built in _built.Read())
                Built.Add(built.Site);
        }

        // The construction of `site`, none once it's built or for one built as it was placed.
        public Construction? Of(SimId site)
        {
            foreach (var chunk in _sites.Chunks)
            {
                for (var i = 0; i < chunk.Count; i++)
                {
                    if (chunk.SimId[i] == site)
                        return chunk.Construction[i];
                }
            }
            return null;
        }

        public static Sites On(Sim sim)
        {
            Sites? sites = null;
            sim.Watch(setup => sites = new Sites(setup));
            return sites!; // !: Watch ran the factory
        }
    }

    [Fact]
    public void A_placed_site_holds_its_construction_and_one_of_no_points_is_built_as_it_is_placed()
    {
        var (sim, look, _, sites) = New();
        using var _ = sim;
        var goblin = Units(sim, "goblin")[0];
        var shed = Place(sim, Shed, East, 30);
        var mine = Place(sim, Buildings.IronMine, East, 36);

        sim.Send(0, new AssignBuilder(goblin, mine));
        sim.Send(0, new AssignBuilder(goblin, shed));
        sim.Step();

        Assert.Equal(new Construction(10, 0, 0, false), sites.Of(shed));
        Assert.Null(sites.Of(mine));
        Assert.Equal([(int)BuilderRefusal.AlreadyBuilt], Reasons(look));
        Assert.Empty(sites.Built); // built as it was placed: no event
    }

    // Each tick its progress grows by what the builders standing at their spot add, the tick's walk walked first:
    // nothing while it walks there, its rate each tick once there.
    [Fact]
    public void A_builder_at_its_spot_adds_its_rate_each_tick_and_nothing_while_it_walks_there()
    {
        var (sim, look, _, sites) = New();
        using var _ = sim;
        var goblin = Units(sim, "goblin")[0];
        var site = Place(sim, Buildings.Warehouse, East, 32);
        var spot = MessyMap.Centre(East, 34); // below the warehouse's two rows, its centre tile the upper
        sim.Send(0, new AssignBuilder(goblin, site));

        var seen = new List<(bool There, long Added)>();
        var progress = 0L;
        for (var tick = 0; tick < 120; tick++)
        {
            sim.Step();
            var now = Done(sites.Of(site)); // !: 120 ticks build no warehouse
            seen.Add((At(look, goblin) == spot, now - progress));
            progress = now;
        }

        Assert.Contains(seen, static s => !s.There); // it walked there first
        Assert.Contains(seen, static s => s.There);
        var rate = Rate(sim, goblin);
        Assert.True(rate > 0);
        Assert.All(seen, s => Assert.Equal(s.There ? rate : 0, s.Added));
        Assert.True(sites.Of(site)!.Value.Started); // !: as above
    }

    // Two builders add both their rates; one exhausted (builder.rate −50 %, the data's) adds half its own: each tick,
    // what they add is their rates as read then.
    [Fact]
    public void Builders_add_their_rates_summed_modifiers_and_all()
    {
        var (sim, look, _, sites) = New();
        using var _ = sim;
        var (goblin, orc) = (Units(sim, "goblin")[0], Units(sim, "orc")[0]);
        var site = Place(sim, Buildings.Warehouse, East, 32);
        var spot = MessyMap.Centre(East, 34);
        sim.Send(0, new AssignBuilder(goblin, site));
        sim.Send(0, new AssignBuilder(orc, site));
        Assert.True(StepUntil(sim, () => At(look, goblin) == spot && At(look, orc) == spot));

        var before = Done(sites.Of(site)); // !: far from built
        sim.Step();
        var both = Done(sites.Of(site)) - before;
        var rested = Rate(sim, orc);
        SimStats.Set(sim, orc, Stats.Sleep.Value, 1_000); // exhausted, seen two ticks later; no need sent anywhere
        MovementTests.Steps(sim, 3);
        before = Done(sites.Of(site));
        sim.Step();
        var tired = Done(sites.Of(site)) - before;

        Assert.Equal(Rate(sim, goblin) + rested, both);
        Assert.Equal(rested / 2, Rate(sim, orc));
        Assert.Equal(Rate(sim, goblin) + (rested / 2), tired);
        Assert.Equal((spot, spot), (At(look, orc), WalkOf(look, orc).Goal)); // still at work
    }

    // The hut waits for a scout and any one more: a goblin alone doesn't fill it, an orc with it does, and once started
    // it goes on with the orc alone.
    [Fact]
    public void A_site_starts_once_its_builders_fill_its_families_then_goes_on_with_whoever_is_there()
    {
        var (sim, look, _, sites) = New();
        using var _ = sim;
        var (goblin, orc) = (Units(sim, "goblin")[0], Units(sim, "orc")[0]);
        var site = Place(sim, Hut, East, 32);
        var spot = SpotOf(East, 32);

        sim.Send(0, new AssignBuilder(goblin, site));
        Assert.True(StepUntil(sim, () => At(look, goblin) == spot));
        MovementTests.Steps(sim, 5);
        var alone = sites.Of(site);
        sim.Send(0, new AssignBuilder(orc, site));
        Assert.True(StepUntil(sim, () => At(look, orc) == spot));
        var started = sites.Of(site);
        sim.Send(0, new Unassign(goblin));
        sim.Step();
        var before = Done(sites.Of(site)); // !: far from built
        sim.Step();
        var orcAlone = Done(sites.Of(site)) - before;

        Assert.Equal(new Construction(100, 0, 0, false), alone);
        Assert.Equal((true, Rate(sim, goblin) + Rate(sim, orc)), (started!.Value.Started, Done(started))); // !: not built
        Assert.Equal(Rate(sim, orc), orcAlone);
        Assert.Empty(look.Rejected);
    }

    // Two orcs fill the hut's `any` but not its scout: it never starts.
    [Fact]
    public void A_site_whose_families_its_builders_dont_fill_never_starts()
    {
        var (sim, look, _, sites) = New();
        using var _ = sim;
        var orcs = Units(sim, "orc");
        var site = Place(sim, Hut, East, 32);
        var spot = SpotOf(East, 32);

        sim.Send(0, new AssignBuilder(orcs[0], site));
        sim.Send(0, new AssignBuilder(orcs[1], site));
        Assert.True(StepUntil(sim, () => At(look, orcs[0]) == spot && At(look, orcs[1]) == spot));
        MovementTests.Steps(sim, 20);

        Assert.Equal(new Construction(100, 0, 0, false), sites.Of(site));
        Assert.Empty(look.Rejected);
    }

    // Built: its construction taken off, its builder's job completed and the one walking there too, which stops where it
    // is; SiteBuilt told once; an order for it refused.
    [Fact]
    public void A_site_built_completes_its_builders_jobs_takes_its_construction_off_and_is_told_once()
    {
        var (sim, look, jobs, sites) = New();
        using var _ = sim;
        var goblins = Units(sim, "goblin");
        var site = Place(sim, Shed, East, 32);
        var spot = SpotOf(East, 32);
        sim.Send(0, new AssignBuilder(goblins[0], site));
        Assert.True(StepUntil(sim, () => At(look, goblins[0]) == spot));
        sim.Send(0, new AssignBuilder(goblins[1], site)); // still walking there when it's built: 10 points, a few ticks
        Assert.True(StepUntil(sim, () => sites.Built.Count > 0, most: 50));
        var walking = (At(look, goblins[1]), WalkOf(look, goblins[1]).Goal);
        sim.Step();
        var stopped = At(look, goblins[1]);
        sim.Send(0, new AssignBuilder(goblins[2], site));
        MovementTests.Steps(sim, 5);

        Assert.Equal([site], sites.Built);
        Assert.Null(sites.Of(site));
        Assert.Contains(new JobEnded(goblins[0], Build, site, JobEnd.Completed, Task), jobs.Ended);
        Assert.Contains(new JobEnded(goblins[1], Build, site, JobEnd.Completed, Task), jobs.Ended);
        Assert.NotEqual(walking.Item1, walking.Goal); // it was on its way
        Assert.Equal((stopped, stopped), (At(look, goblins[1]), WalkOf(look, goblins[1]).Goal)); // and stopped
        Assert.Equal([(int)BuilderRefusal.AlreadyBuilt], Reasons(look));
    }

    // A builder of the warehouse, exhausted, sees to its need at the shed (the seam's target), so the shed's crew holds
    // its need's job; the shed built by another, only the shed's build jobs end: the warehouse's, paused, holds on.
    [Fact]
    public void A_site_built_ends_only_the_build_jobs_on_it_not_one_seeing_to_a_need_there()
    {
        var shed = default(SimId); // the seam's target, set once the shed is placed
        var aside = MessyMap.Centre(East - 4, 20);
        var (sim, _, jobs, sites) = New(needs: (_, _) => (shed, aside));
        using var _ = sim;
        var goblins = Units(sim, "goblin");
        var warehouse = Place(sim, Buildings.Warehouse, East, 40);
        shed = Place(sim, Shed, East, 26);
        sim.Send(0, new AssignBuilder(goblins[0], warehouse));
        MovementTests.Steps(sim, 3);
        SimStats.Set(sim, goblins[0], Stats.Sleep.Value, 1_000); // exhausted: its build paused, the need seen to
        MovementTests.Steps(sim, 3);

        sim.Send(0, new AssignBuilder(goblins[1], shed));
        Assert.True(StepUntil(sim, () => sites.Built.Count > 0));
        sim.Step();

        Assert.Equal([shed], sites.Built);
        Assert.Contains(new JobStarted(goblins[0], Improve, shed, Need), jobs.Started);
        Assert.Contains(new JobEnded(goblins[1], Build, shed, JobEnd.Completed, Task), jobs.Ended);
        Assert.DoesNotContain(jobs.Ended, e => e.Unit == goblins[0] && e.Kind == Build); // its build held on
        Assert.NotNull(sites.Of(warehouse));
    }

    // Three sheds, the first removed, so the third's row comes before the second's; the two built on one tick are told
    // in id order, not the rows'. Each builder 10 tiles from its spot, so they get there on one tick and neither
    // builds its shed before the other is there: the first goblin, on row 32, and the third, on row 30, 8 tiles west
    // and 6 north of its spot (#354: the start's units drawn anew).
    [Fact]
    public void Sites_built_on_one_tick_are_told_in_id_order()
    {
        var (sim, look, _, sites) = New();
        using var _ = sim;
        var goblins = Units(sim, "goblin");
        var first = Place(sim, Shed, East, 26);
        var second = Place(sim, Shed, East, 31);
        var third = Place(sim, Shed, East, 35);
        sim.Send(0, new RemoveBuilding(first));
        sim.Send(0, new AssignBuilder(goblins[0], second));
        sim.Send(0, new AssignBuilder(goblins[2], third));
        Assert.True(
            StepUntil(sim, () => At(look, goblins[0]) == SpotOf(East, 31) && At(look, goblins[2]) == SpotOf(East, 35))
        );
        Assert.Empty(sites.Built);

        // Both a tick's rate from built, set between two ticks: built on the next.
        SimUnits.Add(sim, second, new Construction(10, 9, PerPoint - 1, true));
        SimUnits.Add(sim, third, new Construction(10, 9, PerPoint - 1, true));
        sim.Step();

        Assert.Equal([second, third], sites.Built);
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void A_save_taken_mid_construction_carries_on_as_the_run_that_saved_it()
    {
        static Sim Played(int threads)
        {
            var sim = MovementTests.New(out var map, threads: threads);
            var (x, y) = NearestFreeForWarehouse(map);
            var look = MovementTests.Look.On(sim);
            var site = SimUnits.Next(sim);
            sim.Send(0, PlaceBuilding.Of(GameDataFileTests.Points, Buildings.Warehouse, x, y));
            sim.Step();
            foreach (var (unit, _, _) in look.Units()) // the mobile ones, the warehouse aside
                sim.Send(0, new AssignBuilder(unit, site));
            MovementTests.Steps(sim, 60); // some at work, some on their way
            Assert.Empty(look.Rejected);
            return sim;
        }

        Assert.Empty(
            SaveKit.Continuation(
                GameDataFileTests.Points,
                Played,
                static loaded => MessySystems.Add(loaded, GameDataFileTests.Points),
                ticks: 300
            )
        );
    }

    // The tile a warehouse may stand on nearest the map's centre, ring by ring: where the start's units are.
    internal static (int X, int Y) NearestFreeForWarehouse(MessyMap map)
    {
        var buildings = map.Objects.Buildings;
        var warehouse = buildings.Index.NumberOf(Buildings.Warehouse);
        var answer = new PlaceAnswer(buildings.MostTiles);
        var rules = new PlacementRules(buildings, map.Terrains);
        var centre = map.Size / 2;
        for (var ring = 3; ring < centre; ring++)
        {
            for (var y = centre - ring; y <= centre + ring; y++)
            {
                for (var x = centre - ring; x <= centre + ring; x++)
                {
                    if (Math.Max(Math.Abs(x - centre), Math.Abs(y - centre)) != ring)
                        continue;
                    Placement.Check(map, rules, warehouse, x, y, answer);
                    if (answer.Refusal is null)
                        return (x, y);
                }
            }
        }
        throw new InvalidOperationException("The seed's map has no place for a warehouse.");
    }
}

/// <summary>A tick with builders at work allocates nothing once the pass's scratch has grown (CSharpRules X5).</summary>
[Collection(MovementAllocations.Name)]
public sealed class ConstructionAllocationTests
{
    [Fact]
    public void Ticks_with_builders_at_work_allocate_nothing()
    {
        var data = ConstructionTests.Data;
        var factions = new HashSet<Id<FactionEntry>> { data.Id(Factions.Goblin), data.Id(Factions.Orc) };
        using var sim = SimColumns.NewSplit(
            1,
            data,
            MessyStart.Of(data, factions),
            1,
            rowsPerWorker: 4,
            pathWorkers: 0
        );
        var terrains = MessyTerrains.Of(data);
        var tiles = new byte[64 * 64];
        Array.Fill(tiles, (byte)terrains.Place(Terrains.Grass));
        MessySystems.Add(sim, new MessyMap(terrains, 64, tiles, MessyObjects.Of(data), []));
        var look = MovementTests.Look.On(sim);
        var site = SimUnits.Next(sim);
        sim.Send(0, PlaceBuilding.Of(data, Buildings.Warehouse, 40, 32));
        sim.Step();
        var units = look.Units().AsValueEnumerable().Select(static u => u.Id).ToArray(); // the warehouse aside
        foreach (var unit in units)
            sim.Send(0, new AssignBuilder(unit, site));
        var spot = MessyMap.Centre(40, 34);
        for (var tick = 0; tick < 300 && !units.AsValueEnumerable().All(u => At(look, u) == spot); tick++)
            sim.Step();
        MovementTests.Steps(sim, 5); // the scratch grown

        var building = Allocated.By(sim.Step, times: 50);

        Assert.Equal((0L, 0L, 0L), building);
        Assert.All(units, unit => Assert.Equal(spot, At(look, unit))); // every one at work throughout
    }

    private static Position At(MovementTests.Look look, SimId unit) =>
        look.Units().AsValueEnumerable().Single(u => u.Id == unit).At;
}
