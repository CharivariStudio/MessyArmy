using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Game.Systems;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// A walk asked from a system's pass (decision 513, <see cref="MovementSystem.Send"/>): the walk a job asks for itself, given on
/// the next tick as an order run then, before that tick's player's orders, which replace it, of a unit's orders on one
/// tick the last being given (decision 413); it cancels nothing and no one is told of one refused; a save holds it while
/// it waits.
/// </summary>
public sealed class MovementSentTests
{
    private static GameData Data => GameDataFileTests.Points;

    // Decision 517: a walk changes the sim, so the query handlers' analyzer (LOUM2008) refuses one sent from an answer.
    [Fact]
    public void Sending_a_walk_is_marked_as_changing_the_sim()
    {
        var send = typeof(MovementSystem).GetMethod(
            nameof(MovementSystem.Send),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
        )!; // !: MovementSystem's own method, by its name

        Assert.NotNull(System.Reflection.CustomAttributeExtensions.GetCustomAttribute<ChangesSimAttribute>(send));
    }

    private static readonly HashSet<Id<FactionEntry>> Picks = [Data.Id(Factions.Goblin), Data.Id(Factions.Orc)];

    // Sends, in its pass, what a test set for its next pass, keeping each refusal; with the tick of its last pass in
    // place of its own once told. Its walk is set once the walk is made, for one added before it. Two kinds, since a sim
    // adds each system type once: one before the walk, one after it.
    private abstract class Sender : ISystem
    {
        private Tick _last;

        public MovementSystem? MovementSystem { get; set; }

        public List<(SimId Unit, Position To)> Next { get; } = [];

        public List<string> Refused { get; } = [];

        public bool Stale { get; set; }

        public void Run(in Tick tick)
        {
            var asked = Stale ? _last : tick;
            _last = tick;
            foreach (var (unit, to) in Next)
            {
                try
                {
                    MovementSystem!.Send(asked, unit, to); // !: set once the walk was made
                }
                catch (Exception refusal) when (refusal is ArgumentOutOfRangeException or InvalidOperationException)
                {
                    Refused.Add(refusal.Message);
                }
            }
            Next.Clear();
        }
    }

    private sealed class Early : Sender;

    private sealed class Late : Sender;

    // The data's start of points on `map`: the map's system, a sender, the walk, another sender; on `threads` threads,
    // split from 4 rows a worker past one, with a path worker fewer.
    private static Sim New(MessyMap map, out Sender before, out Sender after, int threads = 1)
    {
        var sim = SimColumns.NewSplit(
            1,
            Data,
            MessyStart.Of(Data, Picks),
            threads,
            rowsPerWorker: 4,
            pathWorkers: threads - 1
        );
        MapSystem? mapping = null;
        MovementSystem? walking = null;
        Early? early = null;
        Late? late = null;
        sim.Add(setup => mapping = new MapSystem(setup, map, saved: false));
        sim.Add(_ => early = new Early());
        sim.Add(setup => walking = new MovementSystem(setup, mapping!)); // !: Add ran the factory
        sim.Add(_ => late = new Late());
        (before, after) = (early!, late!); // !: as above
        before.MovementSystem = after.MovementSystem = walking;
        return sim;
    }

    // Each unit's goal, by id.
    private static Position[] Goals(MovementTests.Look look) =>
        [.. look.Units().AsValueEnumerable().Select(static u => u.Walk.Goal)];

    // Steps until every unit of `look` stands on its goal, `most` ticks at most: how many it took.
    private static int Arrive(Sim sim, MovementTests.Look look, int most = 400)
    {
        for (var tick = 1; tick <= most; tick++)
        {
            sim.Step();
            if (look.Units().AsValueEnumerable().All(static u => u.At == u.Walk.Goal))
                return tick;
        }
        throw new InvalidOperationException("The units never all arrived.");
    }

    private static readonly Position A = new(4_500, 4_500),
        B = new(27_500, 6_500),
        C = new(9_500, 25_500);

    [Fact]
    public void A_walk_asked_in_a_pass_is_given_on_the_next_tick_whether_asked_before_the_walk_or_after_it()
    {
        using var sim = New(MovementTests.Grid(32), out var before, out var after);
        var look = MovementTests.Look.On(sim);
        var ids = MovementTests.Ids(sim);
        sim.Step();
        var standing = Goals(look);

        before.Next.Add((ids[0], A));
        after.Next.Add((ids[1], B));
        sim.Step();
        var asked = Goals(look);
        sim.Send(0, new MoveUnit(ids[2], C)); // run on the tick the walks are given: alike
        sim.Step();
        var given = look.Units();
        _ = Arrive(sim, look);

        Assert.Equal(standing, asked); // nothing given on the tick asked, even before the walk's pass
        Assert.Equal((A, B, C), (given[0].Walk.Goal, given[1].Walk.Goal, given[2].Walk.Goal));
        Assert.Equal(given[2].Walk.Due, given[0].Walk.Due); // the first waypoint asked as an order's, on the tick given
        Assert.Equal(given[2].Walk.Due, given[1].Walk.Due);
        Assert.Equal((A, B, C), (look.Units()[0].At, look.Units()[1].At, look.Units()[2].At));
        Assert.Empty(look.Rejected);
        Assert.Empty(before.Refused);
    }

    [Fact]
    public void A_players_order_run_on_the_tick_a_walk_is_given_replaces_it()
    {
        using var sim = New(MovementTests.Grid(32), out var before, out var after);
        var look = MovementTests.Look.On(sim);
        var ids = MovementTests.Ids(sim);
        sim.Step();

        before.Next.Add((ids[0], A));
        after.Next.Add((ids[1], A));
        sim.Step();
        sim.Send(0, new MoveUnit(ids[0], B)); // stamped for the tick both walks are given: the later order
        sim.Send(0, new MoveUnit(ids[1], C));
        _ = Arrive(sim, look);

        Assert.Equal((B, C), (look.Units()[0].At, look.Units()[1].At));
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void A_walk_asked_after_a_players_order_ran_is_the_later_order_and_is_given()
    {
        using var sim = New(MovementTests.Grid(32), out _, out var after);
        var look = MovementTests.Look.On(sim);
        var ids = MovementTests.Ids(sim);
        sim.Step();

        sim.Send(0, new MoveUnit(ids[0], B)); // run first in the tick, given in the walk's pass
        after.Next.Add((ids[0], A)); // asked after it, on the same tick: given on the next
        sim.Step();
        var ordered = look.Units()[0].Walk.Goal;
        _ = Arrive(sim, look);

        Assert.Equal(B, ordered);
        Assert.Equal(A, look.Units()[0].At);
    }

    // A pocket of grass at tiles 3 to 5 walled in by rock: no route leads into it, A among its points.
    private static bool Wall(int x, int y) =>
        (x, y) is (>= 2 and <= 6, >= 2 and <= 6) && (x, y) is not (>= 3 and <= 5, >= 3 and <= 5);

    [Fact]
    public void A_players_order_the_walks_pass_refuses_still_replaces_the_walk_and_one_refused_off_the_map_doesnt()
    {
        // Only a unit's last order of the tick is given (decision 413): one no route answers is queued, then refused in
        // the walk's pass, and the walk before it isn't given, the unit going on as it was. One off the map is refused
        // as it runs, before any pass: no order, so the walk is given.
        using var sim = New(MovementTests.Grid(32, Wall), out var before, out _);
        var look = MovementTests.Look.On(sim);
        var ids = MovementTests.Ids(sim);
        sim.Step();
        var standing = look.Units()[0].Walk;

        before.Next.AddRange([(ids[0], B), (ids[1], B)]);
        sim.Step();
        sim.Send(0, new MoveUnit(ids[0], A));
        sim.Send(0, new MoveUnit(ids[1], new Position(-1, 500)));
        sim.Step();

        Assert.Equal(standing, look.Units()[0].Walk);
        Assert.Equal(B, look.Units()[1].Walk.Goal);
        Assert.Equal(
            [
                new CommandRejected(0, 2, (int)MoveRefusal.OffMap),
                new CommandRejected(0, 1, (int)MoveRefusal.Unreachable),
            ],
            look.Rejected
        );
    }

    [Fact]
    public void A_walk_sent_with_a_tick_before_one_asked_already_is_refused_saying_why()
    {
        // The walks wait in the order asked, so in tick order: a tick kept from an earlier pass would hold back every walk
        // asked after it.
        using var sim = New(MovementTests.Grid(32), out var before, out var after);
        var ids = MovementTests.Ids(sim);
        sim.Step();

        after.Stale = true;
        before.Next.Add((ids[0], A));
        after.Next.Add((ids[1], B));
        sim.Step();

        Assert.Empty(before.Refused);
        Assert.Equal(
            ["A walk is sent with the tick of the pass asking it, not tick 1 after one of tick 2 (decision 513)."],
            after.Refused
        );
    }

    [Fact]
    public void A_save_holds_each_units_last_walk_by_unit_whatever_the_order_they_were_asked_in()
    {
        // The order passes send units in follows their rows', which a load changes (decision 402): what's saved doesn't
        // hang on it, nor on a unit's walks before its last, never given.
        using var one = New(MovementTests.Grid(32), out var first, out var firstAfter);
        using var two = New(MovementTests.Grid(32), out var second, out _);
        using var none = New(MovementTests.Grid(32), out _, out _);
        var ids = MovementTests.Ids(one);
        foreach (var sim in (Sim[])[one, two, none])
            sim.Step();

        first.Next.AddRange([(ids[0], A), (ids[1], B)]);
        firstAfter.Next.Add((ids[0], C));
        second.Next.AddRange([(ids[1], B), (ids[0], C)]);
        foreach (var sim in (Sim[])[one, two, none])
            sim.Step();

        Assert.Equal(one.Checksum(), two.Checksum());
        Assert.NotEqual(one.Checksum(), none.Checksum()); // the walks waiting are in it
    }

    [Fact]
    public void Of_a_units_walks_asked_on_one_tick_the_last_asked_is_given()
    {
        using var sim = New(MovementTests.Grid(32), out var before, out var after);
        var look = MovementTests.Look.On(sim);
        var ids = MovementTests.Ids(sim);
        sim.Step();

        before.Next.AddRange([(ids[0], A), (ids[1], A), (ids[1], C)]);
        after.Next.Add((ids[0], B));
        sim.Step(); // asked
        sim.Step(); // given
        _ = Arrive(sim, look);

        Assert.Equal((B, C), (look.Units()[0].At, look.Units()[1].At));
    }

    [Fact]
    public void A_walk_no_route_answers_or_to_no_living_unit_changes_nothing_and_no_one_is_told()
    {
        // No route leads into the pocket. No command was sent: nothing is rejected.
        using var sim = New(MovementTests.Grid(32, Wall), out var before, out _);
        var look = MovementTests.Look.On(sim);
        var ids = MovementTests.Ids(sim);
        sim.Step();
        var standing = look.Units();

        before.Next.AddRange([(ids[0], A), (default(SimId), B)]);
        for (var tick = 0; tick < 10; tick++)
            sim.Step();

        Assert.Equal(standing, look.Units());
        Assert.Empty(look.Rejected);
        Assert.Empty(before.Refused);
    }

    [Fact]
    public void A_walk_to_a_point_off_the_map_is_refused_saying_why()
    {
        using var sim = New(MovementTests.Grid(32), out var before, out _);
        var ids = MovementTests.Ids(sim);

        before.Next.AddRange([(ids[0], new Position(-1, 500)), (ids[0], new Position(500, 32_000))]);
        sim.Step();

        Assert.Equal(2, before.Refused.Count);
        Assert.All(
            before.Refused,
            static refusal => Assert.StartsWith("A unit is sent to a point of the map (decision 513).", refusal)
        );
    }

    // Sends every unit, from its pass after the walk's on every fifth tick, to a point of a 32-tile map by its id and the
    // tick alone: nothing kept, so a load goes on as the run that never saved.
    private sealed class Roaming(SystemSetup setup, MovementSystem walking) : ISystem
    {
        private readonly LookQuery _units = LookQuery.Build(setup.World);

        public void Run(in Tick tick)
        {
            var now = tick.Number;
            if (now % 5 != 3)
                return;
            foreach (var chunk in _units.Chunks)
            {
                foreach (var unit in chunk.SimId)
                {
                    var (x, y) = ((int)((unit.Value * 7 + now) % 30) + 1, (int)((unit.Value * 3 + now) % 30) + 1);
                    walking.Send(tick, unit, new Position((x * 1_000) + 500, (y * 1_000) + 500));
                }
            }
        }
    }

    private static readonly MessyMap Roamed = MovementTests.Grid(32);

    private static void AddRoaming(Sim sim)
    {
        MapSystem? mapping = null;
        MovementSystem? walking = null;
        sim.Add(setup => mapping = new MapSystem(setup, Roamed, saved: false));
        sim.Add(setup => walking = new MovementSystem(setup, mapping!)); // !: Add ran the factory
        sim.Add(setup => new Roaming(setup, walking!)); // !: as above
    }

    // The units roamed for 23 ticks at that many threads, the last tick's walks asked and waiting; one unit ordered by
    // the player on that tick, before the walks were asked, so the one asked for it after replaces its order.
    private static Sim Roamed23(int threads)
    {
        var sim = SimColumns.NewSplit(
            1,
            Data,
            MessyStart.Of(Data, Picks),
            threads,
            rowsPerWorker: 4,
            pathWorkers: threads - 1
        );
        AddRoaming(sim);
        for (var tick = 1; tick <= 23; tick++)
        {
            if (tick == 23)
                sim.Send(0, new MoveUnit(MovementTests.Ids(sim)[0], C));
            sim.Step();
        }
        return sim;
    }

    [Fact]
    public void Walks_asked_from_passes_give_the_same_walks_and_checksum_at_1_and_4_threads()
    {
        using var one = Roamed23(threads: 1);
        using var four = Roamed23(threads: 4);
        var (first, second) = (MovementTests.Look.On(one), MovementTests.Look.On(four));
        for (var tick = 0; tick < 40; tick++)
        {
            one.Step();
            four.Step();
        }

        Assert.True(four.SplitPasses > 0);
        Assert.Equal(first.Units(), second.Units());
        Assert.Equal(one.Checksum(), four.Checksum());
    }

    [Fact]
    public void A_walk_waiting_across_a_save_is_given_on_the_first_tick_after_the_load()
    {
        // Asked on the saving tick, after the walk's pass: the save holds it (SentWalk), and a load gives it on its first
        // tick as the run that never saved does, as saved and with its rows the other way round, at 1 and 4 threads.
        Assert.Empty(SaveKit.Continuation(Data, Roamed23, AddRoaming, ticks: 60));
    }
}

/// <summary>A tick whose passes send units allocates nothing once the walk's scratch has grown (CSharpRules X5).</summary>
[Collection(MovementAllocations.Name)]
public sealed class MovementSentAllocationTests
{
    private static readonly HashSet<Id<FactionEntry>> Picks =
    [
        GameDataFileTests.Points.Id(Factions.Goblin),
        GameDataFileTests.Points.Id(Factions.Orc),
    ];

    [Fact]
    public void Ticks_whose_passes_send_units_allocate_nothing()
    {
        var map = MovementTests.Grid(32);
        using var sim = SimColumns.NewSplit(
            1,
            GameDataFileTests.Points,
            MessyStart.Of(GameDataFileTests.Points, Picks),
            threads: 1,
            rowsPerWorker: 4,
            pathWorkers: 0
        );
        MapSystem? mapping = null;
        MovementSystem? walking = null;
        sim.Add(setup => mapping = new MapSystem(setup, map, saved: false));
        sim.Add(setup => walking = new MovementSystem(setup, mapping!)); // !: Add ran the factory
        sim.Add(setup => new Pacing(setup, walking!)); // !: as above
        MovementTests.Steps(sim, 40); // every unit sent ten times, the scratch grown

        var paced = Allocated.By(() => MovementTests.Steps(sim, 4), times: 50);

        Assert.Equal((0L, 0L, 0L), paced);
        var (_, at, walk) = MovementTests.Look.On(sim).Units()[0];
        Assert.NotEqual(at, walk.Goal); // sent on, walking
    }

    // Sends every unit to one corner then the other, every fourth tick, from its pass.
    private sealed class Pacing(SystemSetup setup, MovementSystem walking) : ISystem
    {
        private readonly LookQuery _units = LookQuery.Build(setup.World);

        public void Run(in Tick tick)
        {
            if (tick.Number % 4 != 0)
                return;
            var to = tick.Number % 8 == 0 ? new Position(2_500, 2_500) : new Position(29_500, 29_500);
            foreach (var chunk in _units.Chunks)
            {
                foreach (var unit in chunk.SimId)
                    walking.Send(tick, unit, to);
            }
        }
    }
}
