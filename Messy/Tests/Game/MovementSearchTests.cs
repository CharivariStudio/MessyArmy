using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Game;
using Messy.Game.Systems;

namespace Messy.Tests.Game;

/// <summary>
/// The walk's searches on Loum's path workers (decisions 415 and 416): a waypoint asked on one tick comes exactly the
/// delay later, at any number of threads and however late a worker ends; a unit asks its way on that many ticks before
/// its waypoint, so no turn costs it a tick, and waits there when its leg was shorter; and what an order does while
/// an answer is still to come.
/// </summary>
public sealed class MovementSearchTests
{
    private const int Delay = MovementTests.Delay;

    // Every answer a tick took was asked for, the delay before (#119): none searched on the sim's thread as it was
    // taken, which only a load's first tick does, and a walk that forgot to ask would hide behind.
    private static void AllAsked(Sim sim) => Assert.Equal(0L, SimColumns.UnaskedAnswers(sim));

    [Theory]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(4, true)] // a path worker holds the search until the tick it's due waits for it: never ready in time
    public void A_units_first_waypoint_comes_exactly_the_delay_after_its_order_at_any_threads_and_however_late_a_worker(
        int threads,
        bool held
    )
    {
        using var sim = MovementTests.New(threads: threads, map: MovementTests.Grid(64));
        if (held)
            SimColumns.HoldPathWorkers(sim);
        var look = MovementTests.Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var goal = new Position(origin.X + 10_000, origin.Y + 3_000); // the route, pulled straight to the goal
        sim.Send(0, new MoveUnit(unit, goal));

        // Tick 1 runs the order: asked from where it stands, due on tick 1 + Delay, and it stands until then.
        for (var tick = 1; tick <= Delay; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            Assert.Equal(MovementSystem.Standing(origin) with { Goal = goal, Due = 1 + Delay }, walk);
            Assert.Equal(origin, at);
            if (tick == 1 && held)
                Assert.True(SimColumns.PathWorkerSearching(sim, TimeSpan.FromSeconds(60)), "No worker took it.");
        }

        // Tick 1 + Delay: the answer, then a tick of walking toward it, 500 effort of the line's first stretch, from
        // its tile's centre to its edge, 522 milli-tiles at 4, 2,088.
        sim.Step();

        var (_, after, walking) = look.Units()[0];
        Assert.Equal((goal, goal, 0L), (walking.Next, walking.Goal, walking.Due));
        Assert.Equal(new Position(origin.X + 119, origin.Y + 35), after);
        Assert.Equal(1_588, walking.Left);
        var (byWorkers, waits) = SimColumns.PathSearches(sim);
        if (threads == 1)
            Assert.Equal((0L, 0L), (byWorkers, waits)); // no worker: searched by the sim's thread as it was due
        if (held)
            Assert.Equal((1L, 1L), (byWorkers, waits)); // the worker's search, which the tick waited for
        AllAsked(sim);
    }

    [Fact]
    public void Sims_tick_alike_at_one_and_four_threads_at_any_number_of_path_workers_and_with_them_late()
    {
        // Seed 1's generated map, terrain changing tile by tile, every unit sent to a corner: a waypoint asked at
        // nearly every tile, each route pulled straight as far as the terrain lets it. Whoever searches, and
        // whenever it ends, each tick leaves the same sim: on the sim's thread alone, on three path workers at four
        // threads, on seven at one, and on three that hold what they take until the tick it's due waits for it.
        using var one = MovementTests.Walked(threads: 1);
        using var four = MovementTests.Walked(threads: 4);
        using var many = MovementTests.Walked(threads: 1, workers: 7);
        using var late = MovementTests.Walked(threads: 4);
        SimColumns.HoldPathWorkers(late);
        using var still = MovementTests.New(threads: 1);

        for (var tick = 0; tick < 150; tick++)
        {
            one.Step();
            four.Step();
            many.Step();
            late.Step();
            var checksum = one.Checksum();
            Assert.Equal(checksum, four.Checksum());
            Assert.Equal(checksum, many.Checksum());
            Assert.Equal(checksum, late.Checksum());
            // Its first orders' searches asked: not on before a worker holds one, which its tick then waits for.
            if (tick == 0)
                Assert.True(SimColumns.PathWorkerSearching(late, TimeSpan.FromSeconds(60)), "No worker took one.");
        }

        Assert.Equal((0L, 0L), SimColumns.PathSearches(one));
        Assert.True(SimColumns.PathSearches(many).ByWorkers > 0, "No search by the seven workers.");
        var (byWorkers, waits) = SimColumns.PathSearches(late);
        Assert.True(byWorkers > 0 && waits > 0, $"{byWorkers} searches by held workers, {waits} waits");
        Assert.NotEqual(one.Checksum(), still.Checksum()); // and they did walk
        AllAsked(one);
        AllAsked(four);
        AllAsked(many);
        AllAsked(late);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void Whatever_the_delay_a_walk_takes_it_once_and_no_turn_costs_a_tick(int delay)
    {
        // Walls of rock across the way, each with one gap, at the other end from the last: a route of many legs, each
        // longer than the delay. The unit asks its way on `delay` ticks before each turn, so the answer is due as it
        // gets there: it arrives the delay, once, after the tick its lines' effort says, stretch by stretch.
        var map = MovementTests.Zigzag();
        using var sim = MovementTests.New(map: map, delay: delay);
        var look = MovementTests.Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var goal = origin with { Y = origin.Y + 10_000 };
        sim.Send(0, new MoveUnit(unit, goal));

        var ticks = 0;
        var stood = 0;
        var turns = 0;
        var next = origin;
        long effort = 0;
        while (look.Units()[0].At != goal && ticks < 2_000)
        {
            sim.Step();
            ticks++;
            var (_, _, walk) = look.Units()[0];
            if (walk.Left == 0 && walk.Goal == goal && ticks < 2_000 && look.Units()[0].At != goal)
                stood++;
            if (walk.Next != next)
            {
                effort += MovementTests.Line(map, next, walk.Next);
                next = walk.Next;
                turns++;
            }
        }

        Assert.Equal(delay + ((effort + 499) / 500), ticks);
        Assert.Equal(delay, stood); // standing only before it sets off
        Assert.True(turns >= 4, $"{turns} waypoints"); // one for each wall at least
        AllAsked(sim);
    }

    [Fact]
    public void A_unit_that_reaches_its_waypoint_before_its_answer_stands_there_and_waits()
    {
        // A delay of 20 ticks, longer than a leg of one step. Sent 1 tile down then 2 across round a rock east of it:
        // the line to the goal passes the rock, so the first leg is the step down, 4,000 effort, 8 ticks. It asks
        // the way on as it sets off, tick 21, due on tick 41; it's on the turn on tick 28, and stands there 13 ticks.
        // The turn sharp (decision 468), so the unit waits on it: a cut's waits are MovementCutTests'.
        var map = RockEast(out var origin);
        using var sim = MovementTests.New(
            seed: MovementTests.EastSeed,
            map: map,
            delay: 20,
            cuts: TurnCuts.None,
            wraps: false
        );
        var look = MovementTests.Look.On(sim);
        var unit = look.Units()[0].Id;
        Assert.Equal(origin, look.Units()[0].At);
        var goal = new Position(origin.X + 2_000, origin.Y + 1_000);
        var turn = new Position(origin.X, origin.Y + 1_000);
        sim.Send(0, new MoveUnit(unit, goal));

        MovementTests.Steps(sim, 21);
        Assert.Equal((turn, 41L), (look.Units()[0].Walk.Next, look.Units()[0].Walk.Due)); // asked the tick it set off
        MovementTests.Steps(sim, 6);
        Assert.NotEqual(turn, look.Units()[0].At); // tick 27: 3,500 of the step's 4,000 walked
        for (var tick = 28; tick <= 40; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            Assert.Equal(turn, at);
            Assert.Equal(MovementSystem.Standing(turn) with { Goal = goal, Due = 41 }, walk); // waiting for the way on
        }
        sim.Step(); // tick 41: the answer, the goal itself, and a tick along the row
        Assert.Equal(
            (goal, 0L, turn.X + 125),
            (look.Units()[0].Walk.Next, look.Units()[0].Walk.Due, look.Units()[0].At.X)
        );
        MovementTests.Steps(sim, 14);
        Assert.NotEqual(goal, look.Units()[0].At);
        sim.Step(); // tick 56: 2 tiles of 4,000, 16 ticks from the turn
        Assert.Equal((goal, MovementSystem.Standing(goal)), (look.Units()[0].At, look.Units()[0].Walk));
        AllAsked(sim);
    }

    [Fact]
    public void An_order_replacing_one_while_the_unit_waits_on_its_waypoint_is_answered_on_the_tick_the_old_one_was_due()
    {
        // As above: on the turn from tick 28, waiting for the way on due on tick 41. Sent back to its start on tick
        // 31: it waits on, for the new way, on the old tick (#114's rule, the user's answer), then walks the tile up.
        var map = RockEast(out var origin);
        using var sim = MovementTests.New(
            seed: MovementTests.EastSeed,
            map: map,
            delay: 20,
            cuts: TurnCuts.None,
            wraps: false
        );
        var look = MovementTests.Look.On(sim);
        var unit = look.Units()[0].Id;
        var goal = new Position(origin.X + 2_000, origin.Y + 1_000);
        var turn = new Position(origin.X, origin.Y + 1_000);
        sim.Send(0, new MoveUnit(unit, goal));
        MovementTests.Steps(sim, 30);
        Assert.Equal(
            (turn, MovementSystem.Standing(turn) with { Goal = goal, Due = 41 }),
            (look.Units()[0].At, look.Units()[0].Walk)
        );
        sim.Send(0, new MoveUnit(unit, origin));
        sim.Step(); // tick 31

        Assert.Equal(MovementSystem.Standing(turn) with { Goal = origin, Due = 41 }, look.Units()[0].Walk);
        MovementTests.Steps(sim, 9);
        Assert.Equal((turn, 41L), (look.Units()[0].At, look.Units()[0].Walk.Due)); // tick 40: still waiting there
        sim.Step(); // tick 41: the way to its new goal, the goal itself, and a tick up the column
        Assert.Equal((origin, turn.Y - 125), (look.Units()[0].Walk.Next, look.Units()[0].At.Y));
        MovementTests.Steps(sim, 7); // tick 48: a tile of 4,000 at 500 a tick
        Assert.Equal((origin, MovementSystem.Standing(origin)), (look.Units()[0].At, look.Units()[0].Walk));
        Assert.Empty(look.Rejected);
        AllAsked(sim);
    }

    // A grass map with one tile of rock east of where unit 1 starts under `MovementTests.EastSeed`, which is `origin`:
    // a line from there to a point across the rock's row is refused, so a route east and down keeps its turn (decision
    // 420's note).
    private static MessyMap RockEast(out Position origin)
    {
        using var probe = MovementTests.New(seed: MovementTests.EastSeed, map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        origin = start;
        return MovementTests.Grid(64, (x, y) => (x, y) == ((start.X / 1000) + 1, start.Y / 1000));
    }

    // Messy's terrains and one unit, a runner at 60 tiles a second: 3,000 milli-tiles a tick, 12,000 effort, three
    // steps of grass.
    private const string Runner = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 8, sub_tiles: 5 }
        terrains:
          types:
            grass: { cost: { walk: 1 } }
            dirt: { cost: { walk: 2 } }
            water: { cost: {} }
            rock: { cost: {} }
        families: { types: { folk: { traits: {} } } }
        factions: { types: { band: { is: folk, recruits: { runner: 1 }, traits: {} } } }
        units:
          traits: { placed: {} }   # it stands on the map (decision 508), as the data's units do
          types:
            runner: { is: band, traits: { mobile: { speed: 60 } } }
        """;

    [Fact]
    public void A_unit_that_walks_a_whole_leg_within_a_tick_asks_on_its_waypoint_and_waits_the_delay_there()
    {
        // On grass with one rock east of the start, sent 1 tile down then 2 across: a straight step, 4,000 effort,
        // then two more, 8,000, the line between refused for the rock. Each leg is under a tick of the runner's, so
        // it's on the turn the tick its first waypoint comes, before it could ask the way on a tick ahead: it asks
        // there, and stands the delay. The turn sharp (decision 468), so the leg ends on it.
        var load = MovementTests.LoadText(Runner);
        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        var factions = new HashSet<Id<FactionEntry>> { data.Find<FactionEntry>("band") };
        var terrains = MessyTerrains.Of(data);
        Position origin;
        using (var probe = new Sim(1, data, MessyStart.Of(data, factions), 1))
        {
            MessySystems.Add(probe, MovementTests.Map(8, static (_, _) => "grass", terrains));
            origin = MovementTests.Look.On(probe).Units()[0].At;
        }
        var rock = ((origin.X / 1000) + 1, origin.Y / 1000);
        using var sim = new Sim(1, data, MessyStart.Of(data, factions), 1);
        MessySystems.Add(
            sim,
            MovementTests.Map(8, (x, y) => (x, y) == rock ? "rock" : "grass", terrains),
            cuts: TurnCuts.None,
            wraps: false
        );
        var look = MovementTests.Look.On(sim);
        var unit = look.Units()[0].Id;
        Assert.Equal(origin, look.Units()[0].At);
        var goal = new Position(origin.X + 2_000, origin.Y + 1_000);
        var turn = new Position(origin.X, origin.Y + 1_000);
        sim.Send(0, new MoveUnit(unit, goal));

        MovementTests.Steps(sim, Delay);
        Assert.Equal(origin, look.Units()[0].At);
        sim.Step(); // tick 1 + Delay: its first waypoint, the turn, and the whole leg to it
        Assert.Equal(turn, look.Units()[0].At);
        Assert.Equal(MovementSystem.Standing(turn) with { Goal = goal, Due = 1 + (2 * Delay) }, look.Units()[0].Walk);
        MovementTests.Steps(sim, Delay - 1);
        Assert.Equal(turn, look.Units()[0].At);
        sim.Step(); // tick 1 + 2 × Delay: the way on, the goal itself, and the leg to it

        Assert.Equal((goal, MovementSystem.Standing(goal)), (look.Units()[0].At, look.Units()[0].Walk));
        AllAsked(sim);
    }

    [Fact]
    public void An_order_to_another_point_before_the_last_ones_answer_replaces_it_and_keeps_its_tick()
    {
        // The new search replaces the old and is due on the same tick (#114's rule): the unit sets off for the new
        // point when it would have for the old.
        using var sim = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var east = origin with { X = origin.X + 5_000 };
        var south = origin with { Y = origin.Y + 5_000 };
        sim.Send(0, new MoveUnit(unit, east));
        sim.Step();
        sim.Send(0, new MoveUnit(unit, south));
        sim.Step(); // tick 2: the order south, asked from where it still stands, due with the way east

        Assert.Equal(MovementSystem.Standing(origin) with { Goal = south, Due = 1 + Delay }, look.Units()[0].Walk);
        MovementTests.Steps(sim, Delay - 2);
        Assert.Equal((origin, origin), (look.Units()[0].At, look.Units()[0].Walk.Next));
        sim.Step(); // tick 1 + Delay: the way south, and nothing of the way east
        Assert.Equal((south, 0L), (look.Units()[0].Walk.Next, look.Units()[0].Walk.Due));
        Assert.Equal(origin with { Y = origin.Y + 125 }, look.Units()[0].At);
        Assert.Empty(look.Rejected);
        AllAsked(sim);
    }

    [Fact]
    public void A_unit_ordered_to_another_point_every_tick_still_sets_off_and_goes_to_the_last_when_they_stop()
    {
        // Each order's search is due on the tick the one before it was (#114's rule): one every tick, each to another
        // point, the first's answer comes the delay after it, for whichever point was last ordered, and the unit
        // sets off; ordered on, it walks each stretch out and asks again from its end, so it keeps moving, east or
        // south as the orders fall. Once they stop, it goes to the last.
        using var sim = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var east = origin with { X = origin.X + 5_000 };
        var south = origin with { Y = origin.Y + 5_000 };

        for (var tick = 1; tick <= 30; tick++)
        {
            sim.Send(0, new MoveUnit(unit, tick % 2 == 0 ? east : south));
            sim.Step();
            if (tick <= Delay)
                Assert.Equal(origin, look.Units()[0].At);
            else
                Assert.NotEqual(origin, look.Units()[0].At); // set off the delay after the first order
        }
        var moved = look.Units()[0].At;
        Assert.True(moved.X > origin.X || moved.Y > origin.Y, $"at {moved}, from {origin}");
        var ticks = 0;
        while (look.Units()[0].At != east && ticks < 200)
        {
            sim.Step();
            ticks++;
        }

        Assert.Equal((east, MovementSystem.Standing(east)), (look.Units()[0].At, look.Units()[0].Walk));
        Assert.Empty(look.Rejected);
        AllAsked(sim);
    }

    [Fact]
    public void A_unit_ordered_to_another_point_every_delay_ticks_still_moves()
    {
        // An order is looked at once the unit's tick is walked, the answer due that tick taken with it: so an order
        // given as often as an answer takes doesn't hold the unit where it is. It walks the step it's on out each
        // time, and asks from its end.
        using var sim = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var east = origin with { X = origin.X + 20_000 };
        var south = origin with { Y = origin.Y + 20_000 };

        for (var tick = 0; tick < 120; tick++)
        {
            if (tick % Delay == 0)
                sim.Send(0, new MoveUnit(unit, tick / Delay % 2 == 0 ? east : south));
            sim.Step();
        }

        var at = look.Units()[0].At;
        var tiles = Math.Max(Math.Abs(at.X - origin.X), Math.Abs(at.Y - origin.Y)) / 1000;
        Assert.True(tiles >= 6, $"{tiles} tiles from where it started, at {at}");
        Assert.Empty(look.Rejected);
        AllAsked(sim);
    }

    [Fact]
    public void An_answer_due_mid_step_is_taken_then_and_the_unit_goes_straight_on_from_the_stretchs_end()
    {
        // On grass, 8 ticks into a walk east, 2,000 of its second stretch's 4,000 left, the first being its tile's
        // half: sent south, it asks from the stretch's end, due 2 ticks on, before the stretch ends, 4 ticks on. The
        // answer is taken on its tick, mid-step, so when the unit lands on the stretch's end it sets off south at
        // once, and never waits there (#119): without the mid-step take, the answer would go by untaken and the unit
        // would ask again from the end and stand there the delay.
        using var sim = MovementTests.New(map: MovementTests.Grid(64), delay: 2);
        var look = MovementTests.Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 5_000 }));
        MovementTests.Steps(sim, 2 + 8);
        var end = origin with { X = origin.X + 1_500 };
        Assert.Equal((end, 2_000), (look.Units()[0].Walk.StepEnd, look.Units()[0].Walk.Left));
        var south = origin with { Y = origin.Y + 3_000 };
        sim.Send(0, new MoveUnit(unit, south));

        sim.Step(); // tick 11: a 9th tick walked, then the order, asked from the stretch's end, due on tick 13
        Assert.Equal((end, south, 13L, 1_500), Of(look.Units()[0].Walk));
        sim.Step(); // tick 12
        Assert.Equal((end, south, 13L, 1_000), Of(look.Units()[0].Walk));
        sim.Step(); // tick 13: the answer, taken mid-step: the way south from the stretch's end, no longer asked
        var (_, at, taken) = look.Units()[0];
        Assert.Equal((south, south, 0L, 500), Of(taken));
        Assert.NotEqual(end, at); // 500 of the stretch still to walk
        sim.Step(); // tick 14: on the stretch's end, and set off south from it, a new stretch at its start
        var (_, landed, setOff) = look.Units()[0];
        Assert.Equal(end, landed);
        Assert.Equal((end, 0L), (setOff.StepStart, setOff.Due));
        Assert.True(setOff.StepEnd.Y > end.Y && setOff.Left == setOff.Effort && setOff.Left > 0, $"{setOff}");
        sim.Step(); // tick 15: walking south, no tick stood
        Assert.True(look.Units()[0].At.Y > end.Y, $"at {look.Units()[0].At}");
        Assert.Empty(look.Rejected);
        AllAsked(sim);

        static (Position Next, Position Goal, long Due, int Left) Of(Walk walk) =>
            (walk.Next, walk.Goal, walk.Due, walk.Left);
    }

    [Fact]
    public void An_order_mid_step_whose_answer_comes_after_the_steps_end_makes_the_unit_wait_there()
    {
        // On grass, 10 ticks into a walk east, 1,000 of its second stretch's 4,000 left, the first being its tile's
        // half: sent south, it walks the stretch out, on its end 2 ticks later, where the way south, asked the tick
        // the order ran and due 5 ticks after it, comes 3 ticks on. (Delay 5, so the answer is later than the
        // stretch's end.)
        using var sim = MovementTests.New(map: MovementTests.Grid(64), delay: 5);
        var look = MovementTests.Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 5_000 }));
        MovementTests.Steps(sim, 5 + 10);
        Assert.Equal(1_000, look.Units()[0].Walk.Left); // 10 ticks walked: 2,000, then 3,000 of 4,000
        var south = origin with { Y = origin.Y + 3_000 };
        var end = origin with { X = origin.X + 1_500 };
        sim.Send(0, new MoveUnit(unit, south));

        sim.Step(); // tick 16: an 11th tick walked, then the order
        Assert.Equal((end, south, 21L, 500), Of(look.Units()[0].Walk));
        sim.Step(); // tick 17: on the stretch's end
        Assert.Equal(
            (end, MovementSystem.Standing(end) with { Goal = south, Due = 21 }),
            (look.Units()[0].At, look.Units()[0].Walk)
        );
        MovementTests.Steps(sim, 3);
        Assert.Equal(end, look.Units()[0].At); // tick 20: still waiting
        sim.Step(); // tick 21: its way, and a tick of it
        Assert.NotEqual(end, look.Units()[0].At);
        Assert.Equal(0L, look.Units()[0].Walk.Due);
        AllAsked(sim);

        static (Position Next, Position Goal, long Due, int Left) Of(Walk walk) =>
            (walk.Next, walk.Goal, walk.Due, walk.Left);
    }
}
