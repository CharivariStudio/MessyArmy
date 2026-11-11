using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// Movement across a save (decisions 416 and 425): a save holds a unit's goal, its next waypoint and the step it's on
/// with its effort left, never a route, nor the map, which comes again from the seed and the data. A load walks on to
/// the waypoint and asks the way again of the map it has, so most of these load onto a map a test gives, the same or
/// another; a tolerant load across a data edit moves a unit standing where its kind can no longer go.
/// </summary>
public sealed class MovementSaveTests
{
    // On the sim's thread: an await would come back on another, which the sim refuses.
    private static void Write(SaveData capture, string path) => capture.WriteAsync(path).GetAwaiter().GetResult();

    // `sim` saved to a file, and that file loaded onto `map`, strictly: the same build, data and checksum.
    private static Sim LoadedOn(Sim sim, GameData data, MessyMap map)
    {
        var folder = Directory.CreateTempSubdirectory("messy-walk-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            using (var capture = sim.Capture())
                Write(capture, path);
            var load = Sim.Load(path, data, SaveCheck.Strict, loaded => MessySystems.Add(loaded, map), threads: 1);
            return load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // The ticks until unit 1 stands still, 2,000 at most, and where.
    private static (int Ticks, Position At) UntilStill(Sim sim, MovementTests.Look look)
    {
        var ticks = 0;
        while (ticks < 2_000)
        {
            var (_, at, walk) = look.Units()[0];
            if (at == walk.Goal && at == walk.Next)
                return (ticks, at);
            sim.Step();
            ticks++;
        }
        return (ticks, look.Units()[0].At);
    }

    // A new sim on open grass, unit 1 sent 10 tiles across and 3 down, a route of two legs, and walked 5 ticks:
    // on its first leg, its waypoint the turn.
    private static Sim OnItsFirstLeg(out Position origin, out Position goal, out Position turn)
    {
        var sim = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(sim);
        var (unit, start, _) = look.Units()[0];
        origin = start;
        goal = new Position(start.X + 10_000, start.Y + 3_000);
        turn = new Position(start.X + 3_000, start.Y + 3_000);
        sim.Send(0, new MoveUnit(unit, goal));
        for (var tick = 0; tick < 5; tick++)
            sim.Step();
        Assert.Equal((turn, goal), (look.Units()[0].Walk.Next, look.Units()[0].Walk.Goal));
        Assert.NotEqual(origin, look.Units()[0].At);
        return sim;
    }

    [Fact]
    public void A_load_walks_on_to_its_waypoint_asks_again_and_arrives_when_the_sim_never_saved_does()
    {
        using var played = OnItsFirstLeg(out _, out var goal, out _);
        using var loaded = LoadedOn(played, GameDataFileTests.Data, MovementTests.Grid(64));

        var left = UntilStill(played, MovementTests.Look.On(played));
        var after = UntilStill(loaded, MovementTests.Look.On(loaded));

        Assert.Equal((goal, goal), (left.At, after.At));
        Assert.Equal(left.Ticks, after.Ticks);
        Assert.True(left.Ticks > 60, $"{left.Ticks} ticks"); // both legs still to walk
        Assert.Equal(played.Checksum(), loaded.Checksum());
    }

    [Fact]
    public void A_unit_whose_route_is_gone_when_it_asks_again_stands_at_its_waypoint()
    {
        using var played = OnItsFirstLeg(out var origin, out var goal, out var turn);
        // The same ground with water all round the goal's tile: where it stood and its waypoint still walked on.
        int gx = goal.X / 1000,
            gy = goal.Y / 1000;
        var walled = MovementTests.Map(
            64,
            (x, y) => Math.Max(Math.Abs(x - gx), Math.Abs(y - gy)) == 1 ? "water" : "grass"
        );
        using var loaded = LoadedOn(played, GameDataFileTests.Data, walled);
        var look = MovementTests.Look.On(loaded);

        var (ticks, at) = UntilStill(loaded, look);

        Assert.Equal(turn, at); // it walked its leg out, asked, and no route answered
        Assert.True(ticks is > 20 and < 60, $"{ticks} ticks"); // 3 diagonal steps, 16,968 at 500 a tick, less 5 ticks
        Assert.Equal((turn, turn), (look.Units()[0].Walk.Goal, look.Units()[0].Walk.Next));
        Assert.Empty(look.Rejected); // no order to reject: it only stands
        Assert.NotEqual(origin, at);
    }

    [Fact]
    public void A_unit_a_load_of_the_same_data_leaves_off_a_smaller_map_faults_nothing_and_no_route_answers_it()
    {
        // A map a test gives a load of the same data, smaller: every unit near the old centre is off it. Only a
        // tolerant load across a data edit moves it back (below); here its step is gone, and it stands.
        using var played = OnItsFirstLeg(out _, out _, out _);
        var small = MovementTests.Grid(16);
        using var loaded = LoadedOn(played, GameDataFileTests.Data, small);
        var look = MovementTests.Look.On(loaded);
        var (unit, saved, _) = look.Units()[0];
        Assert.False(small.Holds(saved));

        var (ticks, at) = UntilStill(loaded, look);
        Assert.Equal((1, saved), (ticks, at)); // it stands on the first tick

        // An order to a point of the map: no route from where it stands.
        loaded.Send(0, new MoveUnit(unit, new Position(8_500, 8_500)));
        loaded.Step();
        Assert.Equal([new CommandRejected(0, 1, (int)MoveRefusal.Unreachable)], look.Rejected);
        Assert.Equal(saved, look.Units()[0].At);
    }

    [Fact]
    public void A_unit_whose_waypoint_a_smaller_map_no_longer_holds_ends_its_step_and_stands_on_the_map()
    {
        // A map that ends between the unit and its waypoint: 2 tiles on from its start, each way.
        using var played = OnItsFirstLeg(out var origin, out _, out var turn);
        var size = (Math.Max(origin.X, origin.Y) / 1000) + 2;
        var small = MovementTests.Grid(size);
        using var loaded = LoadedOn(played, GameDataFileTests.Data, small);
        var look = MovementTests.Look.On(loaded);
        var (_, saved, walking) = look.Units()[0];
        Assert.True(small.Holds(saved) && small.Holds(walking.StepEnd) && !small.Holds(turn));

        for (var tick = 0; tick < 40; tick++)
        {
            loaded.Step();
            Assert.True(small.Holds(look.Units()[0].At), $"Off the map after {tick + 1} ticks.");
        }

        var (_, at, walk) = look.Units()[0];
        var end = walking.StepEnd;
        Assert.Equal((end, Walking.Standing(end)), (at, walk)); // the step it was on walked, and no step after it
    }

    [Fact]
    public void An_order_for_a_unit_whose_kind_crosses_no_tile_of_the_map_is_refused_for_that()
    {
        // The two kinds started on a shore both cross, saved, and loaded onto a map all water: the swimmer swims,
        // and the walker's kind crosses nothing, though the map isn't without a tile something crosses.
        var (data, factions) = MovementTests.TwoKindsData();
        var terrains = MessyTerrains.Of(data);
        using var played = new Sim(1, data, MessyStart.Of(data, factions), 1);
        MessySystems.Add(played, MovementTests.Map(16, static (_, y) => y == 8 ? "shore" : "grass", terrains));
        using var loaded = LoadedOn(played, data, MovementTests.Map(16, static (_, _) => "water", terrains));
        var look = MovementTests.Look.On(loaded);
        var units = look.Units();
        var to = new Position(3_500, 3_500);

        loaded.Send(0, new MoveUnit(units[0].Id, to));
        loaded.Send(0, new MoveUnit(units[1].Id, to));
        loaded.Step();

        // One walks, one is refused: which is the swimmer isn't this test's to know.
        var refused = Assert.Single(look.Rejected);
        Assert.Equal((int)MoveRefusal.NoWalkableTile, refused.Reason);
        var after = look.Units();
        Assert.Single(after, u => u.Walk.Goal == to);
        Assert.Single(after, u => u.Walk.Goal != to && u.At == u.Walk.Goal);
    }

    // A save of `sim` in a folder of its own, deleted after `use`.
    private static void Saved(Sim sim, Action<string, string> use)
    {
        var folder = Directory.CreateTempSubdirectory("messy-walk-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            using (var capture = sim.Capture())
                Write(capture, path);
            use(path, folder.FullName);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_save_taken_mid_step_on_dirt_carries_its_effort_over_and_arrives_on_time()
    {
        // All dirt, 5 tiles along a row: 8,000 effort a step, 80 ticks at 500. Saved after 21, 2,500 into the second
        // step: what's left of it, 5,500, comes back with the load, and the unit arrives on the 80th tick.
        var map = MovementTests.Map(64, static (_, _) => "dirt");
        using var played = MovementTests.New(map: map);
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        var goal = origin with { X = origin.X + 5_000 };
        played.Send(0, new MoveUnit(unit, goal));
        for (var tick = 0; tick < 21; tick++)
            played.Step();
        var (_, at, walk) = look.Units()[0];
        Assert.Equal((5_500, 8_000, origin.X + 1_312), (walk.Left, walk.Effort, at.X)); // 687.5 short of the step's end

        using var loaded = LoadedOn(played, GameDataFileTests.Data, map);
        var after = MovementTests.Look.On(loaded);

        Assert.Equal(look.Units(), after.Units());
        var (ticks, there) = UntilStill(loaded, after);
        Assert.Equal((59, goal), (ticks, there));
    }

    [Fact]
    public void A_sim_saved_with_units_mid_step_on_the_generated_map_continues_as_if_never_saved()
    {
        // Every unit sent to a corner of seed 1's map, where terrain changes tile by tile, and saved once unit 1 is
        // between two tiles' centres on a step onto or off dirt: a load makes the same map again from the seed and
        // the data, and keeps up, at 1 and 4 threads, with every column and the checksum.
        static Sim Played(int threads)
        {
            var sim = MovementTests.Walked(threads);
            var look = MovementTests.Look.On(sim);
            for (var tick = 0; tick < 400; tick++)
            {
                sim.Step();
                var (_, at, walk) = look.Units()[0];
                // A step from tile to tile that isn't grass's, 4,000 straight or 5,656 diagonal: dirt makes it dearer.
                var across =
                    (walk.StepStart.X / 1000, walk.StepStart.Y / 1000)
                    != (walk.StepEnd.X / 1000, walk.StepEnd.Y / 1000);
                var midStep = walk.Left > 0 && (at.X % 1000, at.Y % 1000) != (500, 500);
                if (midStep && across && walk.Effort is not (4_000 or 5_656))
                    return sim;
            }
            throw new InvalidOperationException("Unit 1 never stepped on dirt.");
        }

        Assert.Empty(
            SaveKit.Continuation(
                GameDataFileTests.Data,
                Played,
                static loaded => MessySystems.Add(loaded, GameDataFileTests.Data),
                ticks: 300
            )
        );
    }

    [Fact]
    public void A_load_makes_the_same_map_again_from_the_seed_and_the_data()
    {
        // A seed other than the tests' usual, its units walking: the load is handed the data alone, as a game's is.
        using var played = MovementTests.New(out var map, seed: 7);
        MovementTests.Send(played, MovementTests.Ids(played), 0);
        for (var tick = 0; tick < 30; tick++)
            played.Step();
        MessyMap? made = null;

        Saved(
            played,
            (path, _) =>
            {
                var load = Sim.Load(
                    path,
                    GameDataFileTests.Data,
                    SaveCheck.Strict,
                    loaded => made = MessySystems.Add(loaded, GameDataFileTests.Data),
                    threads: 1
                );
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                Assert.Equal(played.Checksum(), loaded.Checksum());
            }
        );

        Assert.NotNull(made);
        Assert.Equal(map.Size, made.Size);
        Assert.True(map.Tiles.SequenceEqual(made.Tiles));
    }

    // Messy's data with `from` replaced by `to` in GD.yaml's text, checked, from a folder of its own under `folder`.
    private static GameData Edited(string folder, string from, string to)
    {
        var text = File.ReadAllText(Path.Combine(GameDataFileTests.Folder, "GD.yaml"));
        Assert.Contains(from, text, StringComparison.Ordinal);
        var data = Directory.CreateDirectory(Path.Combine(folder, "data"));
        File.WriteAllText(Path.Combine(data.FullName, "GD.yaml"), text.Replace(from, to, StringComparison.Ordinal));
        var edited = GameData.LoadFolder(
            data.FullName,
            LoumGame.Definition,
            Path.Combine(GameDataFileTests.Root, "Messy", "Art")
        );
        return edited.Data ?? throw new InvalidOperationException(string.Join("\n", edited.Diagnostics));
    }

    private static readonly LoadNote WalkersMoved = new(
        LoadChange.Repaired,
        LoadItem.Component,
        "Messy::Game::Position",
        "walk"
    );

    [Fact]
    public void A_tolerant_load_onto_a_smaller_map_moves_each_unit_off_it_to_the_nearest_tile_it_crosses_and_says_so()
    {
        // Seed 1's units, walking, near the centre of its 64 tiles; the data edited to a map of 16: every one off it.
        using var played = MovementTests.Walked(threads: 1);
        for (var tick = 0; tick < 10; tick++)
            played.Step();
        var before = MovementTests.Look.On(played).Units();
        Assert.All(before, static u => Assert.True(u.At.X >= 16_000 || u.At.Y >= 16_000));
        MessyMap? small = null;

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(folder, "  size: 64  ", "  size: 16  ");
                var load = Sim.Load(
                    path,
                    edited,
                    SaveCheck.Tolerant,
                    loaded => small = MessySystems.Add(loaded, edited),
                    threads: 1
                );
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var look = MovementTests.Look.On(loaded);
                var walk = small!.Terrains.Kind(MessyTerrains.Walk); // !: the load added the systems

                // Each moved to the nearest point of the nearest tile it can cross, by the rule an order's point is,
                // and standing there; all of them, said once.
                Assert.Contains(WalkersMoved with { Count = before.Length }, load.Report);
                var after = look.Units();
                for (var i = 0; i < before.Length; i++)
                {
                    var to = small.Reachable(walk, before[i].At);
                    Assert.Equal((to!.Value, Walking.Standing(to.Value)), (after[i].At, after[i].Walk));
                    Assert.NotEqual(0, small.Cost(walk, to.Value.X / 1000, to.Value.Y / 1000));
                }
                // On the map's edge nearest the old centre, and they walk again.
                Assert.All(after, static u => Assert.True(u.At.X >= 15_000 || u.At.Y >= 15_000, $"{u.At}"));
                var reference = new PathReference(16, 16, small.Costs(walk));
                var goal = MovementTests.Reachable(small, reference, after[0].At, 8, 8);
                loaded.Send(0, new MoveUnit(after[0].Id, goal));
                for (var tick = 0; tick < 600 && look.Units()[0].At != goal; tick++)
                    loaded.Step();
                Assert.Empty(look.Rejected);
                Assert.Equal(goal, look.Units()[0].At);
            }
        );
    }

    [Fact]
    public void A_tolerant_load_moves_a_unit_on_a_terrain_its_kind_no_longer_crosses_and_leaves_the_others()
    {
        // Grass but one tile of dirt, east of unit 1's start, where it's sent and stands; then dirt made a terrain
        // nothing crosses. Saved and loaded across that edit onto the same ground.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        var dirt = (X: (start.X / 1000) + 3, Y: start.Y / 1000);
        string Ground(int x, int y) => (x, y) == dirt ? "dirt" : "grass";
        using var played = MovementTests.New(map: MovementTests.Map(64, Ground));
        var look = MovementTests.Look.On(played);
        var onDirt = new Position((dirt.X * 1000) + 700, (dirt.Y * 1000) + 400);
        played.Send(0, new MoveUnit(look.Units()[0].Id, onDirt));
        for (var tick = 0; tick < 100; tick++)
            played.Step();
        var before = look.Units();
        Assert.Equal(onDirt, before[0].At);

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(
                    folder,
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 } }",
                    "dirt:  { look: { name: Dirt },  cost: {} }"
                );
                var map = MovementTests.Map(64, Ground, MessyTerrains.Of(edited));
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, map), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded).Units();

                // To the nearest grass, the tile above, (x, y - 1), tied with three others and the lower row: the
                // point's nearest there. One unit, said once.
                var to = new Position(onDirt.X, (dirt.Y * 1000) - 1);
                Assert.Equal((to, Walking.Standing(to)), (after[0].At, after[0].Walk));
                Assert.Contains(WalkersMoved with { Count = 1 }, load.Report);
                Assert.Equal(before[1..], after[1..]);
            }
        );
    }

    [Fact]
    public void A_tolerant_load_reroutes_a_walker_whose_way_an_edit_closed_and_never_walks_it_onto_that()
    {
        // Grass, and dirt three tiles wide and nine high across unit 1's way east, 3 tiles on: sent 8 tiles east, its
        // route crosses it, cheaper than going round, a leg to the dirt's edge and one across it. Saved after 18
        // ticks, on grass, its step leading onto the dirt, and loaded with dirt made a terrain nothing crosses: it
        // asks its way again at the load, so it goes round to its goal, stands on no dirt, and is moved by no repair.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        int sx = start.X / 1000,
            sy = start.Y / 1000;
        string Ground(int x, int y) => x >= sx + 3 && x <= sx + 5 && Math.Abs(y - sy) <= 4 ? "dirt" : "grass";
        using var played = MovementTests.New(map: MovementTests.Map(64, Ground));
        var look = MovementTests.Look.On(played);
        var goal = start with { X = start.X + 8_000 };
        played.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        for (var tick = 0; tick < 18; tick++)
            played.Step();
        var (_, saved, walking) = look.Units()[0];
        Assert.Equal((sx + 2, start.Y), (saved.X / 1000, saved.Y)); // on grass, along its row
        Assert.Equal(MessyMap.Centre(sx + 3, sy), walking.StepEnd); // stepping onto the dirt

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(
                    folder,
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 } }",
                    "dirt:  { look: { name: Dirt },  cost: {} }"
                );
                var map = MovementTests.Map(64, Ground, MessyTerrains.Of(edited));
                var walk = map.Terrains.Kind(MessyTerrains.Walk);
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, map), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);
                Assert.DoesNotContain(load.Report, static n => n.Change == LoadChange.Repaired);

                var ticks = 0;
                while (after.Units()[0].At != goal && ticks < 500)
                {
                    loaded.Step();
                    ticks++;
                    var at = after.Units()[0].At;
                    Assert.True(map.Cost(walk, at.X / 1000, at.Y / 1000) != 0, $"On a closed tile at {at}.");
                }
                Assert.Equal(goal, after.Units()[0].At);
                Assert.Equal(Walking.Standing(goal), after.Units()[0].Walk);
                Assert.Empty(after.Rejected);
            }
        );
    }

    [Fact]
    public void A_tolerant_load_mid_step_that_changes_nothing_on_the_way_keeps_the_steps_effort()
    {
        // As above, all dirt, saved 21 ticks into a walk of 80, and loaded across an edit of a terrain's look: the
        // walker asks its way again, gets the same step, keeps its 5,500 left, and arrives on the 80th tick.
        var map = MovementTests.Map(64, static (_, _) => "dirt");
        using var played = MovementTests.New(map: map);
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        var goal = origin with { X = origin.X + 5_000 };
        played.Send(0, new MoveUnit(unit, goal));
        for (var tick = 0; tick < 21; tick++)
            played.Step();

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(folder, "{ look: { name: Dirt },", "{ look: { name: Mud },");
                var same = MovementTests.Map(64, static (_, _) => "dirt", MessyTerrains.Of(edited));
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, same), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);

                Assert.Equal(look.Units(), after.Units());
                Assert.Equal((59, goal), UntilStill(loaded, after));
            }
        );
    }

    [Fact]
    public void A_tolerant_load_past_a_tile_boundary_on_a_step_onto_dirt_keeps_the_tick_it_arrives_on()
    {
        // Grass up to the start's column and two more, dirt from there; sent 6 tiles along the row, 38,000 effort, 76
        // ticks. Saved after 23, on the step from grass onto dirt, 2,500 of its 6,000 left, so already on the dirt
        // tile; loaded across an edit of a terrain's look. The walker walks that step out at its effort and asks from
        // its end, so it arrives on the tick the sim never saved does, where setting off again from where it stands,
        // past the boundary, would cost the next step whole from there.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var column = MovementTests.Look.On(probe).Units()[0].At.X / 1000;
        string Ground(int x, int y) => x < column + 3 ? "grass" : "dirt";
        using var played = MovementTests.New(map: MovementTests.Map(64, Ground));
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        var goal = origin with { X = origin.X + 6_000 };
        played.Send(0, new MoveUnit(unit, goal));
        for (var tick = 0; tick < 23; tick++)
            played.Step();
        var (_, saved, walking) = look.Units()[0];
        Assert.Equal((2_500, 6_000, column + 3), (walking.Left, walking.Effort, saved.X / 1000));

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(folder, "{ look: { name: Dirt },", "{ look: { name: Mud },");
                var map = MovementTests.Map(64, Ground, MessyTerrains.Of(edited));
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, map), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);

                Assert.Equal((76 - 23, goal), UntilStill(loaded, after));
                Assert.Equal((76 - 23, goal), UntilStill(played, look));
            }
        );
    }

    [Fact]
    public void A_tolerant_load_lets_go_a_diagonal_past_a_tile_an_edit_closed_and_sets_off_from_where_it_stands()
    {
        // Grass but one tile of dirt east of the start; sent one tile north-east, the diagonal past the dirt, 3,535 for
        // the search, beats going round, 4,000. Saved 5 ticks into it, and loaded with dirt made a terrain nothing
        // crosses: the step's end is open still, but the search no longer passes the closed tile beside it, so the
        // unit doesn't walk the step out. It sets off from where it stands, north, the way round.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        int sx = start.X / 1000,
            sy = start.Y / 1000;
        string Ground(int x, int y) => (x, y) == (sx + 1, sy) ? "dirt" : "grass";
        using var played = MovementTests.New(map: MovementTests.Map(64, Ground));
        var look = MovementTests.Look.On(played);
        var goal = new Position(start.X + 1_000, start.Y - 1_000);
        played.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        for (var tick = 0; tick < 5; tick++)
            played.Step();
        var (_, saved, walking) = look.Units()[0];
        Assert.Equal((goal, 7_070 - 2_500), (walking.StepEnd, walking.Left));

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(
                    folder,
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 } }",
                    "dirt:  { look: { name: Dirt },  cost: {} }"
                );
                var map = MovementTests.Map(64, Ground, MessyTerrains.Of(edited));
                var walk = map.Terrains.Kind(MessyTerrains.Walk);
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, map), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);

                var (_, at, step) = after.Units()[0];
                Assert.Equal((saved, saved, MessyMap.Centre(sx, sy - 1)), (at, step.StepStart, step.StepEnd));
                for (var tick = 0; tick < 100 && after.Units()[0].At != goal; tick++)
                {
                    loaded.Step();
                    var now = after.Units()[0].At;
                    Assert.True(map.Cost(walk, now.X / 1000, now.Y / 1000) != 0, $"On a closed tile at {now}.");
                }
                Assert.Equal(goal, after.Units()[0].At);
            }
        );
    }

    [Fact]
    public void A_strict_load_leaves_a_unit_on_a_tile_its_kind_cant_cross_as_the_save_holds_it()
    {
        // Saved walking on grass, and loaded strictly, the same build and data, onto a map a test gives with rock on
        // the tile it's on: no repair runs on a load of the same, so the unit stays where it was, with its walk.
        using var played = OnItsFirstLeg(out _, out _, out _);
        var before = MovementTests.Look.On(played).Units();
        var at = before[0].At;
        var rocky = MovementTests.Grid(64, (x, y) => (x, y) == (at.X / 1000, at.Y / 1000));

        using var loaded = LoadedOn(played, GameDataFileTests.Data, rocky);

        Assert.Equal(before, MovementTests.Look.On(loaded).Units());
        Assert.Equal(0, rocky.Cost(rocky.Terrains.Kind(MessyTerrains.Walk), at.X / 1000, at.Y / 1000));
    }

    [Fact]
    public void An_order_to_a_unit_whose_step_leads_onto_a_tile_its_kind_cant_cross_sets_off_from_where_it_stands()
    {
        // Loaded strictly onto a map a test gives with rock where the unit's step ends: its step isn't walked out, as
        // a step mid-way is for an order, since it would walk onto the rock. It sets off from where it stands.
        using var played = OnItsFirstLeg(out var origin, out _, out _);
        var end = MovementTests.Look.On(played).Units()[0].Walk.StepEnd;
        var rocky = MovementTests.Grid(64, (x, y) => (x, y) == (end.X / 1000, end.Y / 1000));
        var walk = rocky.Terrains.Kind(MessyTerrains.Walk);
        using var loaded = LoadedOn(played, GameDataFileTests.Data, rocky);
        var look = MovementTests.Look.On(loaded);
        var goal = origin with { Y = origin.Y + 5_000 };

        loaded.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        var ticks = 0;
        while (look.Units()[0].At != goal && ticks < 200)
        {
            loaded.Step();
            ticks++;
            var at = look.Units()[0].At;
            Assert.True(rocky.Cost(walk, at.X / 1000, at.Y / 1000) != 0, $"On the rock at {at}.");
        }

        Assert.Equal(goal, look.Units()[0].At);
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void A_tolerant_load_says_each_kind_of_movements_units_it_moved_on_a_line_of_its_own()
    {
        // The two kinds started on a shore both cross, near the middle of 16 tiles; the data edited, and loaded onto a
        // map of 4, all shore: the walker and the swimmer are both off it, each moved back, one line each.
        var (data, factions) = MovementTests.TwoKindsData();
        using var played = new Sim(1, data, MessyStart.Of(data, factions), 1);
        MessySystems.Add(
            played,
            MovementTests.Map(16, static (_, y) => y == 8 ? "shore" : "grass", MessyTerrains.Of(data))
        );
        played.Step();

        Saved(
            played,
            (path, _) =>
            {
                var (edited, _) = MovementTests.TwoKindsData("shore: { cost: { walk: 3, swim: 1 } }");
                var small = MovementTests.Map(4, static (_, _) => "shore", MessyTerrains.Of(edited));
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, small), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");

                Assert.Equal(
                    [WalkersMoved with { Of = "swim", Count = 1 }, WalkersMoved with { Count = 1 }],
                    load.Report.AsValueEnumerable().Where(static n => n.Change == LoadChange.Repaired).ToArray()
                );
                Assert.All(MovementTests.Look.On(loaded).Units(), u => Assert.True(small.Holds(u.At), $"{u.At}"));
            }
        );
    }

    [Fact]
    public void A_tolerant_load_leaves_a_unit_whose_kind_crosses_no_tile_standing_and_says_nothing_of_it()
    {
        // The two kinds started on a shore both cross, both sent along it; the data edited (the shore dearer to walk)
        // and loaded onto a map all water: the walker's kind crosses nothing, so it stands where it was, moved
        // nowhere and counted nowhere, and its orders are refused as before. The swimmer swims on.
        var (data, factions) = MovementTests.TwoKindsData();
        var terrains = MessyTerrains.Of(data);
        using var played = new Sim(1, data, MessyStart.Of(data, factions), 1);
        MessySystems.Add(played, MovementTests.Map(16, static (_, y) => y == 8 ? "shore" : "grass", terrains));
        var look = MovementTests.Look.On(played);
        foreach (var unit in look.Units())
            played.Send(0, new MoveUnit(unit.Id, new Position(1_500, 8_500)));
        for (var tick = 0; tick < 3; tick++)
            played.Step();
        var before = look.Units();
        Assert.All(before, static u => Assert.NotEqual(0, u.Walk.Left)); // both walking

        Saved(
            played,
            (path, _) =>
            {
                var (edited, _) = MovementTests.TwoKindsData("shore: { cost: { walk: 3, swim: 1 } }");
                var water = MovementTests.Map(16, static (_, _) => "water", MessyTerrains.Of(edited));
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, water), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);
                var units = after.Units();

                Assert.DoesNotContain(load.Report, static n => n.Change == LoadChange.Repaired);
                Assert.Equal(
                    before.AsValueEnumerable().Select(static u => u.At).ToArray(),
                    units.AsValueEnumerable().Select(static u => u.At).ToArray()
                );
                var walker = Assert.Single(units, static u => u.Walk.Left == 0); // the swimmer's step goes on
                Assert.Equal(Walking.Standing(walker.At), walker.Walk);
                loaded.Send(0, new MoveUnit(units[0].Id, new Position(3_500, 3_500)));
                loaded.Send(0, new MoveUnit(units[1].Id, new Position(3_500, 3_500)));
                loaded.Step();
                var refused = Assert.Single(after.Rejected);
                Assert.Equal((int)MoveRefusal.NoWalkableTile, refused.Reason);
                Assert.Equal(walker.Id, units[(int)refused.Sequence - 1].Id);
            }
        );
    }
}
