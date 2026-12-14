using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Game.Systems;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

// Every unit holding a build job: its id, and the job.
[Loum.Ecs.Read<SimId>, Loum.Ecs.Read<BuildJob>]
public readonly partial struct BuildJobQuery;

// Every unit whose walk is marked as its task's (decision 513).
[Loum.Ecs.Read<SimId>, Loum.Ecs.With<OrderWalk>]
internal readonly partial struct MarkedQuery;

/// <summary>
/// The player sets a unit to build a site (#282): <see cref="AssignBuilder"/> gives it a <see cref="BuildJob"/> on the
/// task layer the tick it runs, replacing its task as a <see cref="MoveUnit"/> does, its spot beside the site's
/// footprint; a unit that isn't a living builder, or a site that isn't a placed building, is rejected with its
/// <see cref="BuilderRefusal"/>, and no job starts. The builder walks to its spot and stands there, back to it once a
/// need it saw to is done; a spot no route reaches is rejected <see cref="BuilderRefusal.Unreachable"/> on the order's
/// tick, its job cancelled, as is a job whose site is removed or whose walk is refused later.
/// </summary>
public sealed class AssignBuilderTests
{
    private const int Size = 64;

    private const int Task = 1;

    // The real data with its units as points (#213), as the walk's tests'; every unit a builder (units.yaml).
    private static GameData Points => GameDataFileTests.Points;

    private static Ref<JobEntry> Build => Points.Id(Jobs.Build).AsRef;

    private static Ref<JobEntry> Move => Points.Id(Jobs.Move).AsRef;

    private static Ref<JobEntry> Improve => Points.Id(Jobs.ImproveNeed).AsRef;

    private const int Need = 0;

    // A column of the map far enough east of its centre that no unit starts on or past it, the units starting a tile
    // each round the centre; and a site's column past it.
    private const int Wall = 40;

    private const int PastWall = 44;

    // `Size` tiles, each the terrain `terrain` gives, grass unless it says, no map object: every grass spot open.
    private static MessyMap Map(Func<int, int, EntryKey<TerrainEntry>>? terrain = null)
    {
        var terrains = MessyTerrains.Of(Points);
        var tiles = new byte[Size * Size];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
                tiles[(y * Size) + x] = (byte)terrains.Place(terrain?.Invoke(x, y) ?? Terrains.Grass);
        }
        return new MessyMap(terrains, Size, tiles, MessyObjects.Of(Points), []);
    }

    // Messy's systems on the map `terrain` gives, the walk's tests' start (goblins and orcs), a need seen to sent where
    // `needs` says; its rejections, its job events and its sites watched, a warehouse placed with its centre on tile
    // (`x`, `y`) on the first tick, or beside unit 1 when none is said: the sim, unit 1 and the site.
    private static (
        Sim Sim,
        MovementTests.Look Look,
        NeedLayerTests.Jobs Jobs,
        Sites Sites,
        SimId Unit,
        SimId Site
    ) New(
        int? x = null,
        int? y = null,
        Func<int, int, EntryKey<TerrainEntry>>? terrain = null,
        NeedTarget? needs = null
    )
    {
        var factions = new HashSet<Id<FactionEntry>> { Points.Id(Factions.Goblin), Points.Id(Factions.Orc) };
        var sim = SimColumns.NewSplit(1, Points, MessyStart.Of(Points, factions), 1, rowsPerWorker: 4, pathWorkers: 0);
        try
        {
            MessySystems.Add(sim, Map(terrain), needs: needs);
        }
        catch
        {
            sim.Dispose(); // a refusal: the world freed
            throw;
        }
        var look = MovementTests.Look.On(sim);
        NeedLayerTests.Jobs? jobs = null;
        sim.Watch(setup => jobs = new NeedLayerTests.Jobs(setup));
        var sites = Sites.On(sim);
        var (unit, at, _) = look.Units()[0];
        sim.Send(0, PlaceBuilding.Of(Points, Buildings.Warehouse, x ?? ((at.X / 1000) + 6), y ?? (at.Y / 1000)));
        sim.Step();
        Assert.Empty(look.Rejected);
        return (sim, look, jobs!, sites, unit, sites.Standing().AsValueEnumerable().Single()); // !: Watch ran the factory
    }

    // Where a warehouse standing with its centre on tile (`x`, `y`) has its builders stand: the centre of the tile past
    // its footprint's bottom row, in its middle column, or before its top row at the map's bottom edge.
    private static Position SpotOf(int x, int y, bool above = false)
    {
        var buildings = MessyObjects.Of(Points).Buildings;
        var (dx, dy, width, height) = buildings.Bounds(buildings.Index.NumberOf(Buildings.Warehouse));
        return MessyMap.Centre(x + dx + (width / 2), above ? y + dy - 1 : y + dy + height);
    }

    // The number of the tick the last step ran (ticks are numbered from 1): the tick a pass of it sent a walk on.
    private static long Ran(Sim sim) => sim.Tick;

    // Unit `unit` as a presenter sees it: where it stands and its walk.
    private static (Position At, Walk Walk) Of(MovementTests.Look look, SimId unit)
    {
        var (_, at, walk) = look.Units().AsValueEnumerable().Single(u => u.Id == unit);
        return (at, walk);
    }

    // Steps `sim` until `done` holds, at most `most` ticks: whether it came to hold.
    private static bool StepUntil(Sim sim, Func<bool> done, int most = 600)
    {
        for (var tick = 0; tick < most && !done(); tick++)
            sim.Step();
        return done();
    }

    // What a watcher reads of the buildings standing and the build jobs held.
    private sealed class Sites(WatchSetup setup) : IWatcher
    {
        private readonly StandingQuery _standing = StandingQuery.Build(setup.View);
        private readonly BuildJobQuery _jobs = BuildJobQuery.Build(setup.View);
        private readonly MarkedQuery _marked = MarkedQuery.Build(setup.View);

        // The units whose walk is marked as their task's.
        public SimId[] Marked()
        {
            var all = new List<SimId>();
            foreach (var chunk in _marked.Chunks)
                all.AddRange(chunk.SimId);
            return [.. all];
        }

        public void Watch(in Tick tick) { }

        public SimId[] Standing()
        {
            var all = new List<SimId>();
            foreach (var chunk in _standing.Chunks)
                all.AddRange(chunk.SimId);
            return [.. all];
        }

        public Position At(SimId site)
        {
            foreach (var chunk in _standing.Chunks)
            {
                for (var i = 0; i < chunk.Count; i++)
                {
                    if (chunk.SimId[i] == site)
                        return chunk.Position[i];
                }
            }
            throw new InvalidOperationException($"No building {site.Value} stands.");
        }

        public (SimId Unit, BuildJob Job)[] Jobs()
        {
            var all = new List<(SimId, BuildJob)>();
            foreach (var chunk in _jobs.Chunks)
            {
                for (var i = 0; i < chunk.Count; i++)
                    all.Add((chunk.SimId[i], chunk.BuildJob[i]));
            }
            return [.. all];
        }

        public static Sites On(Sim sim)
        {
            Sites? sites = null;
            sim.Watch(setup => sites = new Sites(setup));
            return sites!; // !: Watch ran the factory
        }
    }

    [Fact]
    public void A_builder_sent_to_a_site_takes_a_build_job_on_the_task_layer_the_tick_it_runs()
    {
        var (sim, look, jobs, sites, unit, site) = New();
        using var _ = sim;
        var at = sites.At(site);

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();

        Assert.Empty(look.Rejected);
        Assert.Equal([new JobStarted(unit, Build, site, Task)], jobs.Started);
        Assert.Empty(jobs.Ended);
        Assert.Equal([(unit, new BuildJob(site, SpotOf(at.X / 1000, at.Y / 1000), Ran(sim)))], sites.Jobs());
    }

    [Fact]
    public void A_build_and_a_move_replace_each_other_as_the_last_order_wins()
    {
        var (sim, _, jobs, sites, unit, site) = New();
        using var _ = sim;
        var at = sites.At(site);
        var spot = SpotOf(at.X / 1000, at.Y / 1000);

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();
        sim.Send(0, new MoveUnit(unit, spot));
        sim.Step();

        Assert.Equal([new JobEnded(unit, Build, site, JobEnd.Replaced, Task)], jobs.Ended);
        Assert.Empty(sites.Jobs());

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();

        Assert.Equal(
            [
                new JobEnded(unit, Build, site, JobEnd.Replaced, Task),
                new JobEnded(unit, Move, default, JobEnd.Replaced, Task),
            ],
            jobs.Ended
        );
        Assert.Equal(
            [
                new JobStarted(unit, Build, site, Task),
                new JobStarted(unit, Move, default, Task),
                new JobStarted(unit, Build, site, Task),
            ],
            jobs.Started
        );
        Assert.Equal([(unit, new BuildJob(site, spot, Ran(sim)))], sites.Jobs());
    }

    // Each refusal by its reason, in the order sent: no unit, a unit that isn't a builder (the site's own id, a
    // building, alive but holding no builder, sent to itself, then to a unit: told before the site), a site that isn't
    // a building (a unit's id, or none); none starts a job.
    [Fact]
    public void An_order_naming_no_builder_or_no_site_is_rejected_with_its_reason_and_starts_no_job()
    {
        var (sim, look, jobs, sites, unit, site) = New();
        using var _ = sim;

        sim.Send(0, new AssignBuilder(default, site));
        sim.Send(0, new AssignBuilder(site, site));
        sim.Send(0, new AssignBuilder(site, unit));
        sim.Send(0, new AssignBuilder(unit, unit));
        sim.Send(0, new AssignBuilder(unit, default));
        sim.Step();

        Assert.Equal(
            [
                (int)BuilderRefusal.NoSuchUnit,
                (int)BuilderRefusal.NotABuilder,
                (int)BuilderRefusal.NotABuilder,
                (int)BuilderRefusal.NoSuchSite,
                (int)BuilderRefusal.NoSuchSite,
            ],
            look.Rejected.AsValueEnumerable().Select(static r => r.Reason).ToArray()
        );
        Assert.Empty(jobs.Started);
        Assert.Empty(sites.Jobs());
    }

    // An id whose removal is asked on the order's tick, before it, is neither unit nor site, though it stands until the
    // slot: as the site, no site; as the unit (the building's id, as a unit's removal would be), no unit, told before
    // what it holds.
    [Fact]
    public void An_order_naming_an_id_being_removed_is_rejected()
    {
        var (sim, look, jobs, _, unit, site) = New();
        using var _ = sim;

        sim.Send(0, new RemoveBuilding(site));
        sim.Send(0, new AssignBuilder(unit, site));
        sim.Send(0, new AssignBuilder(site, site));
        sim.Step();

        Assert.Equal(
            [(int)BuilderRefusal.NoSuchSite, (int)BuilderRefusal.NoSuchUnit],
            look.Rejected.AsValueEnumerable().Select(static r => r.Reason).ToArray()
        );
        Assert.Empty(jobs.Started);
    }

    // A site on the map's bottom rows has no tile past its footprint: its builders stand before its top row.
    [Fact]
    public void A_site_on_the_maps_bottom_edge_has_its_spot_above_it()
    {
        var buildings = MessyObjects.Of(Points).Buildings;
        var (_, dy, _, height) = buildings.Bounds(buildings.Index.NumberOf(Buildings.Warehouse));
        var (x, y) = (Size / 2, Size - dy - height); // its bottom row the map's last
        var (sim, look, _, sites, unit, site) = New(x, y);
        using var _ = sim;

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();

        Assert.Empty(look.Rejected);
        Assert.Equal([(unit, new BuildJob(site, SpotOf(x, y, above: true), Ran(sim)))], sites.Jobs());
    }

    [Fact]
    public void A_builder_walks_to_its_spot_and_stands_there_holding_its_job()
    {
        var (sim, look, jobs, sites, unit, site) = New();
        using var _ = sim;
        var at = sites.At(site);
        var spot = SpotOf(at.X / 1000, at.Y / 1000);

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();
        var sent = Ran(sim);
        sim.Step();
        var going = (Of(look, unit).Walk.Goal, sites.Jobs(), sites.Marked());
        var arrived = StepUntil(sim, () => Of(look, unit).At == spot);
        MovementTests.Steps(sim, 20);

        Assert.Equal(spot, going.Goal); // its walk given the tick after the order
        Assert.Equal([(unit, new BuildJob(site, spot, sent))], going.Item2); // sent once
        Assert.Equal([unit], going.Item3); // its walk its task's
        Assert.True(arrived, $"stands at {Of(look, unit).At}, not {spot}");
        Assert.Equal((spot, spot), (Of(look, unit).At, Of(look, unit).Walk.Goal)); // stays there
        Assert.Equal([(unit, new BuildJob(site, spot, 0))], sites.Jobs()); // the job held, its walk over
        Assert.Empty(sites.Marked());
        Assert.Empty(jobs.Ended);
        Assert.Empty(look.Rejected);
    }

    // Water down the whole map between the unit and the site: its job starts as the order runs, then its pass finds no
    // route and cancels it on the same tick, the order rejected; the unit stays where it stood.
    [Fact]
    public void A_site_no_route_reaches_is_rejected_unreachable_on_the_orders_tick_and_its_job_ends_cancelled()
    {
        var (sim, look, jobs, sites, unit, site) = New(
            PastWall,
            Size / 2,
            static (x, _) => x == Wall ? Terrains.Water : Terrains.Grass
        );
        using var _ = sim;
        var from = Of(look, unit).At;

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();
        var told = look.Rejected.AsValueEnumerable().Select(static r => r.Reason).ToArray();
        var ended = jobs.Ended.ToArray();
        MovementTests.Steps(sim, 5);

        Assert.Equal([(int)BuilderRefusal.Unreachable], told);
        Assert.Equal([new JobStarted(unit, Build, site, Task)], jobs.Started);
        Assert.Equal([new JobEnded(unit, Build, site, JobEnd.Cancelled, Task)], ended);
        Assert.Empty(sites.Jobs());
        Assert.Equal((from, from), (Of(look, unit).At, Of(look, unit).Walk.Goal));
    }

    // A build no route answers replacing a move: the move's walk goes on, no task's, as a refused order leaves a unit,
    // the unit arriving where the move was taking it.
    [Fact]
    public void An_unreachable_build_replacing_a_move_leaves_the_moves_walk_going()
    {
        var (sim, look, jobs, sites, unit, site) = New(
            PastWall,
            Size / 2,
            static (x, _) => x == Wall ? Terrains.Water : Terrains.Grass
        );
        using var _ = sim;
        var from = Of(look, unit).At;
        var there = MessyMap.Centre((from.X / 1000) - 6, from.Y / 1000);

        sim.Send(0, new MoveUnit(unit, there));
        MovementTests.Steps(sim, 3);
        sim.Send(0, new AssignBuilder(unit, site));
        MovementTests.Steps(sim, 2);
        var marked = sites.Marked();
        var arrived = StepUntil(sim, () => Of(look, unit).At == there);

        Assert.Equal(
            [(int)BuilderRefusal.Unreachable],
            look.Rejected.AsValueEnumerable().Select(static r => r.Reason).ToArray()
        );
        Assert.Equal(
            [
                new JobEnded(unit, Move, default, JobEnd.Replaced, Task),
                new JobEnded(unit, Build, site, JobEnd.Cancelled, Task),
            ],
            jobs.Ended
        );
        Assert.Empty(marked);
        Assert.True(arrived, $"stands at {Of(look, unit).At}, not {there}");
    }

    // Two orders no route answers on one tick, the later for the unit whose row comes first: told in the commands'
    // order, not the rows' (decision 402), which a load changes.
    [Fact]
    public void Unreachable_orders_are_rejected_in_the_order_they_were_sent()
    {
        var (sim, look, _, _, unit, site) = New(
            PastWall,
            Size / 2,
            static (x, _) => x == Wall ? Terrains.Water : Terrains.Grass
        );
        using var _ = sim;
        var (other, _, _) = look.Units()[1];

        var toOther = sim.Send(0, new AssignBuilder(other, site)).Sequence;
        var toUnit = sim.Send(0, new AssignBuilder(unit, site)).Sequence;
        sim.Step();

        Assert.True(unit.Value < other.Value); // its row first
        Assert.Equal(
            [
                new CommandRejected(0, toOther, (int)BuilderRefusal.Unreachable),
                new CommandRejected(0, toUnit, (int)BuilderRefusal.Unreachable),
            ],
            look.Rejected
        );
    }

    // Walled off on the tick after its builder was sent, before its walk is given: the walk refused, its job ends
    // cancelled on that tick, and no one is told, its order's tick gone.
    [Fact]
    public void A_site_walled_off_once_its_builder_is_sent_ends_its_job_cancelled_and_rejects_nothing()
    {
        var (sim, look, jobs, sites, unit, site) = New(PastWall, Size / 2);
        using var _ = sim;
        var from = Of(look, unit).At;

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();
        sim.Send(0, SetTerrain.Of(Points, Terrains.Rock, Wall, 0, 1, Size));
        sim.Step();
        var ended = jobs.Ended.ToArray();
        MovementTests.Steps(sim, 5);

        Assert.Equal([new JobEnded(unit, Build, site, JobEnd.Cancelled, Task)], ended);
        Assert.Empty(sites.Jobs());
        Assert.Empty(look.Rejected);
        Assert.Equal((from, from), (Of(look, unit).At, Of(look, unit).Walk.Goal));
    }

    // The site removed by an order after the builder's, on its tick: its job, given, ends cancelled at the pass, and
    // the unit isn't sent anywhere.
    [Fact]
    public void A_site_removed_on_its_orders_tick_cancels_the_job_and_sends_the_builder_nowhere()
    {
        var (sim, look, jobs, sites, unit, site) = New();
        using var _ = sim;
        var from = Of(look, unit).At;

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Send(0, new RemoveBuilding(site));
        sim.Step();
        var ended = jobs.Ended.ToArray();
        MovementTests.Steps(sim, 5);

        Assert.Empty(look.Rejected);
        Assert.Equal([new JobEnded(unit, Build, site, JobEnd.Cancelled, Task)], ended);
        Assert.Empty(sites.Jobs());
        Assert.Equal((from, from), (Of(look, unit).At, Of(look, unit).Walk.Goal));
    }

    // Removed while its builder walks there: the job ends cancelled, once, and the unit stops where it is on the next
    // tick, its walk its task's (decision 513).
    [Fact]
    public void A_site_removed_while_its_builder_walks_there_cancels_the_job_and_stops_the_builder()
    {
        var (sim, look, jobs, sites, unit, site) = New();
        using var _ = sim;
        var at = sites.At(site);
        var spot = SpotOf(at.X / 1000, at.Y / 1000);

        sim.Send(0, new AssignBuilder(unit, site));
        MovementTests.Steps(sim, 4);
        var walking = Of(look, unit);
        sim.Send(0, new RemoveBuilding(site));
        MovementTests.Steps(sim, 2);
        var stopped = Of(look, unit).At;
        MovementTests.Steps(sim, 5);

        Assert.Equal(spot, walking.Walk.Goal);
        Assert.NotEqual(spot, walking.At);
        Assert.Equal([new JobEnded(unit, Build, site, JobEnd.Cancelled, Task)], jobs.Ended);
        Assert.Empty(sites.Jobs());
        Assert.Equal((stopped, stopped), (Of(look, unit).At, Of(look, unit).Walk.Goal));
    }

    // Unassigned while it walks to its spot: its job ends cancelled, and it stops where it is (decision 513), as a
    // unit whose move is unassigned does.
    [Fact]
    public void An_unassigned_builder_stops_where_it_is()
    {
        var (sim, look, jobs, sites, unit, site) = New();
        using var _ = sim;
        var at = sites.At(site);
        var spot = SpotOf(at.X / 1000, at.Y / 1000);

        sim.Send(0, new AssignBuilder(unit, site));
        MovementTests.Steps(sim, 4);
        var walking = Of(look, unit);
        sim.Send(0, new Unassign(unit));
        sim.Step();
        var stopped = Of(look, unit).At;
        MovementTests.Steps(sim, 5);

        Assert.Equal(spot, walking.Walk.Goal);
        Assert.Equal([new JobEnded(unit, Build, site, JobEnd.Cancelled, Task)], jobs.Ended);
        Assert.Equal((stopped, stopped), (Of(look, unit).At, Of(look, unit).Walk.Goal));
        Assert.NotEqual(spot, stopped);
    }

    // Unassigned on the tick after it was sent, its walk not given yet: MovementSystem gives it no more, the unit
    // standing where it stood.
    [Fact]
    public void A_builder_unassigned_before_its_walk_is_given_never_sets_off()
    {
        var (sim, look, jobs, _, unit, site) = New();
        using var _ = sim;
        var from = Of(look, unit).At;

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();
        sim.Send(0, new Unassign(unit));
        sim.Step();
        MovementTests.Steps(sim, 5);

        Assert.Equal([new JobEnded(unit, Build, site, JobEnd.Cancelled, Task)], jobs.Ended);
        Assert.Equal((from, from), (Of(look, unit).At, Of(look, unit).Walk.Goal));
    }

    // A move ordered onto the very spot, then the build: the build takes the move's walk over as its own, and once
    // there takes its mark off, so unassigned later it has nothing to stop and its spot stays where it stands.
    [Fact]
    public void A_build_replacing_a_move_onto_its_spot_takes_that_walk_as_its_own()
    {
        var (sim, look, jobs, sites, unit, site) = New();
        using var _ = sim;
        var at = sites.At(site);
        var spot = SpotOf(at.X / 1000, at.Y / 1000);

        sim.Send(0, new MoveUnit(unit, spot));
        MovementTests.Steps(sim, 3);
        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();
        var taken = (Ran(sim), sites.Jobs());
        var arrived = StepUntil(sim, () => Of(look, unit).At == spot);
        sim.Step();

        Assert.Equal([(unit, new BuildJob(site, spot, taken.Item1))], taken.Item2);
        Assert.True(arrived, $"stands at {Of(look, unit).At}, not {spot}");
        Assert.Equal([(unit, new BuildJob(site, spot, 0))], sites.Jobs());
        Assert.Empty(sites.Marked());
        Assert.Equal([new JobEnded(unit, Move, default, JobEnd.Replaced, Task)], jobs.Ended);
        Assert.Empty(look.Rejected);
    }

    // A map edit closing the spot's tile on the tick after its builder was sent: MovementSystem gives the walk all the
    // same, to the point nearest it, and the job takes that point as its spot, held.
    [Fact]
    public void A_spot_closed_by_an_edit_as_its_walk_is_given_moves_with_the_walk()
    {
        var (sim, look, jobs, sites, unit, site) = New();
        using var _ = sim;
        var at = sites.At(site);
        var spot = SpotOf(at.X / 1000, at.Y / 1000);

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();
        sim.Send(0, SetTerrain.Of(Points, Terrains.Water, spot.X / 1000, spot.Y / 1000, 1, 1));
        sim.Step();
        var (_, job) = sites.Jobs().AsValueEnumerable().Single();
        var arrived = StepUntil(sim, () => Of(look, unit).At == job.Spot);

        Assert.Empty(jobs.Ended);
        Assert.NotEqual(spot, job.Spot);
        Assert.Equal(Of(look, unit).Walk.Goal, job.Spot);
        Assert.True(arrived, $"stands at {Of(look, unit).At}, not {job.Spot}");
        Assert.Empty(look.Rejected);
    }

    // An order on the sim's first tick, its job's `Sent` still 0: tick 1 is no tick after a send.
    [Fact]
    public void An_order_on_the_first_tick_sends_its_builder_on_the_next()
    {
        var factions = new HashSet<Id<FactionEntry>> { Points.Id(Factions.Goblin), Points.Id(Factions.Orc) };
        using var sim = SimColumns.NewSplit(
            1,
            Points,
            MessyStart.Of(Points, factions),
            1,
            rowsPerWorker: 4,
            pathWorkers: 0
        );
        MessySystems.Add(sim, Map());
        var look = MovementTests.Look.On(sim);
        var sites = Sites.On(sim);
        var (unit, _, _) = look.Units()[0]; // the start's, placed on the first tick before the pass
        var site = SimUnits.Spawn(sim, Points.Id(Buildings.Warehouse)); // a site standing before the first tick
        SimUnits.Add(sim, site, new Construction(1000, 0, 0, false)); // under construction, as a placement gives it

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();
        var (_, job) = sites.Jobs().AsValueEnumerable().Single();
        sim.Step();

        Assert.Equal((1L, 1L), (sim.Tick - 1, job.Sent)); // sent on the first tick
        Assert.Equal(job.Spot, Of(look, unit).Walk.Goal); // its walk given on the next
        Assert.Empty(look.Rejected);
    }

    // A data's build job off the move's layer: MovementSystem, stopping a task's walk by that layer, would leave a
    // cancelled build's unit walking; the sim isn't built.
    [Fact]
    public void A_build_job_off_the_moves_layer_is_refused_when_the_sim_is_built()
    {
        var load = MovementTests.LoadText(
            NeedLayerTests.Text
                + """

                jobs:
                  layers: [ need, task ]
                  types:
                    improve_need: { layer: need }
                    move: { layer: task }
                    build: { layer: need }
                """
        );
        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        using var sim = SimColumns.NewSplit(
            1,
            data,
            MessyStart.Of(data, new HashSet<Id<FactionEntry>> { data.Find<FactionEntry>("band") }),
            1,
            rowsPerWorker: 1,
            pathWorkers: 0
        );

        var refused = Assert.Throws<InvalidOperationException>(() =>
            MessySystems.Add(sim, MovementTests.Map(32, static (_, _) => "grass", MessyTerrains.Of(data)))
        );

        Assert.Contains("jobs.build", refused.Message, StringComparison.Ordinal);
    }

    // The tile beside the site water: its builder's spot is the point nearest it the unit can stand on, kept as its job's
    // spot, so the unit, there, stands holding its job, never sent again.
    [Fact]
    public void A_spot_on_water_is_the_nearest_point_its_builder_can_stand_on()
    {
        var (x, y) = (PastWall, Size / 2);
        var wet = SpotOf(x, y);
        var (sim, look, jobs, sites, unit, site) = New(
            x,
            y,
            (column, row) => column == wet.X / 1000 && row == wet.Y / 1000 ? Terrains.Water : Terrains.Grass
        );
        using var _ = sim;

        sim.Send(0, new AssignBuilder(unit, site));
        sim.Step();
        var spot = sites.Jobs().AsValueEnumerable().Single().Job.Spot;
        var arrived = StepUntil(sim, () => Of(look, unit).At == spot);
        MovementTests.Steps(sim, 20);

        Assert.NotEqual(wet, spot);
        Assert.NotEqual((wet.X / 1000, wet.Y / 1000), (spot.X / 1000, spot.Y / 1000)); // off the water's tile
        Assert.True(arrived, $"stands at {Of(look, unit).At}, not {spot}");
        Assert.Equal((spot, spot), (Of(look, unit).At, Of(look, unit).Walk.Goal));
        Assert.Equal([(unit, new BuildJob(site, spot, 0))], sites.Jobs());
        Assert.Empty(jobs.Ended);
        Assert.Empty(look.Rejected);
    }

    // A move ordered while the builder walks to its spot replaces the job and takes the unit to its own point.
    [Fact]
    public void A_move_replacing_a_build_takes_its_unit_to_the_moves_point()
    {
        var (sim, look, jobs, _, unit, site) = New();
        using var _ = sim;
        var from = Of(look, unit).At;
        var there = MessyMap.Centre((from.X / 1000) - 4, from.Y / 1000);

        sim.Send(0, new AssignBuilder(unit, site));
        MovementTests.Steps(sim, 3);
        sim.Send(0, new MoveUnit(unit, there));
        var arrived = StepUntil(sim, () => Of(look, unit).At == there);
        MovementTests.Steps(sim, 5);

        Assert.True(arrived, $"stands at {Of(look, unit).At}, not {there}");
        Assert.Equal((there, there), (Of(look, unit).At, Of(look, unit).Walk.Goal));
        Assert.Equal(
            [
                new JobEnded(unit, Build, site, JobEnd.Replaced, Task),
                new JobEnded(unit, Move, default, JobEnd.Completed, Task),
            ],
            jobs.Ended
        );
    }

    // Exhausted on its way: the need's job above pauses the build and walks the unit off to see to it; once rested,
    // the build resumes, and its pass sends the unit back to its spot, where it stands, the job held.
    [Fact]
    public void A_build_paused_under_a_need_resumes_once_it_is_seen_to_and_its_builder_walks_back_to_its_spot()
    {
        var aside = MessyMap.Centre(Size / 4, Size / 2);
        var (sim, look, jobs, sites, unit, site) = New(needs: (u, _) => (u, aside));
        using var _ = sim;
        var at = sites.At(site);
        var spot = SpotOf(at.X / 1000, at.Y / 1000);

        sim.Send(0, new AssignBuilder(unit, site));
        MovementTests.Steps(sim, 3);
        SimStats.Set(sim, unit, Stats.Sleep.Value, 1_000); // exhausted: its order interrupted
        MovementTests.Steps(sim, 4);
        var seeing = Of(look, unit).Walk.Goal;
        var paused = sites.Jobs();
        MovementTests.Steps(sim, 10);
        SimStats.Set(sim, unit, Stats.Sleep.Value, 9_000); // rested: done
        var back = StepUntil(sim, () => Of(look, unit).At == spot);

        Assert.Equal(aside, seeing);
        Assert.Single(paused); // held while paused
        Assert.Contains(new JobStarted(unit, Improve, unit, Need), jobs.Started);
        Assert.Equal([new JobEnded(unit, Improve, unit, JobEnd.Completed, Need)], jobs.Ended);
        Assert.True(back, $"stands at {Of(look, unit).At}, not {spot}");
        var (holder, job) = sites.Jobs().AsValueEnumerable().Single();
        Assert.Equal((unit, site, spot), (holder, job.Target, job.Spot));
        Assert.Empty(look.Rejected);
    }
}
