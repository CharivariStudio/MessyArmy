using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Game.Systems;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// Movement across a save (decisions 416 and 425): a save holds a unit's goal, its next waypoint and the step it's on
/// with its effort left, never a route; the data's map it holds too (decision 449, <see cref="MapSaveTests"/>), a test's
/// exact grid never. A load walks on to the waypoint and asks the way again of the map it has, so most of these load
/// onto a map a test gives, the same or another; a tolerant load across a data edit moves a unit standing where its
/// kind can no longer go.
/// </summary>
public sealed class MovementSaveTests
{
    // On the sim's thread: an await would come back on another, which the sim refuses.
    private static void Write(SaveData capture, string path) => capture.WriteAsync(path).GetAwaiter().GetResult();

    // `sim` saved to a file, and that file loaded onto `map`, strictly: the same build, data and checksum, under the
    // search `sim` was made with. Onto another map than the one it was played on, that's JPSW's (decision 433),
    // which keeps no tables: under the Mosaic the tables' hash refuses such a load (decision 428), as
    // `A_strict_load_onto_another_map_is_refused_for_its_route_tables` says. Its turns wrapped unless `wraps` says not
    // (decision 470), as `sim`'s must be.
    private static Sim LoadedOn(Sim sim, GameData data, MessyMap map, bool wraps = true)
    {
        var search = SimColumns.Maps(sim)[0].Search;
        var folder = Directory.CreateTempSubdirectory("messy-walk-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            using (var capture = sim.Capture())
                Write(capture, path);
            var load = Sim.Load(
                path,
                data,
                SaveCheck.Strict,
                loaded => MessySystems.Add(loaded, map, search: search, wraps: wraps),
                threads: 1
            );
            return load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // What loading `sim`'s save onto `map` under `search` says, with `check`: the load itself, its sim disposed.
    private static (SaveRefusal? Refusal, string? Subject, LoadNote[] Report) LoadOf(
        Sim sim,
        MessyMap map,
        Search search,
        SaveCheck check
    )
    {
        var folder = Directory.CreateTempSubdirectory("messy-walk-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            using (var capture = sim.Capture())
                Write(capture, path);
            var load = Sim.Load(
                path,
                GameDataFileTests.Points,
                check,
                loaded => MessySystems.Add(loaded, map, search: search),
                threads: 1
            );
            load.Sim?.Dispose();
            return (load.Refusal, load.Subject, [.. load.Report]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_strict_load_onto_another_map_is_refused_for_its_route_tables()
    {
        // Decision 428: a save holds a hash of the tables its map's routes depend on, the Mosaic's, and a load of
        // the same build and data compares it with what it built. Another map builds other tables: refused, with
        // the map, the kind and both hashes. The same map loads; and so does any map under JPSW, which keeps no
        // tables, when the save was made under it too.
        var lake = MovementTests.Lake();
        using var played = MovementTests.New(map: lake);
        var hash = SimColumns.Maps(played)[0].TablesHash(lake.Terrains.Kind(MessyTerrains.Walk));
        Assert.NotEqual(0UL, hash);

        Assert.Null(LoadOf(played, lake, Search.Mosaic, SaveCheck.Strict).Refusal);
        var (refusal, subject, _) = LoadOf(played, MovementTests.Grid(64), Search.Mosaic, SaveCheck.Strict);
        Assert.Equal(SaveRefusal.MapTablesMismatch, refusal);
        Assert.StartsWith("map 0, kind ", subject, StringComparison.Ordinal);
        Assert.Contains($"saved {hash:x16}, built ", subject, StringComparison.Ordinal);
        // Another search is other tables too: none.
        var (other, under, _) = LoadOf(played, lake, Search.Jpsw, SaveCheck.Strict);
        Assert.Equal(SaveRefusal.MapTablesMismatch, other);
        Assert.EndsWith($"saved {hash:x16}, built {0:x16}, under another search", under, StringComparison.Ordinal);
        using var byJpsw = MovementTests.New(map: lake, search: Search.Jpsw);
        Assert.Null(LoadOf(byJpsw, MovementTests.Grid(64), Search.Jpsw, SaveCheck.Strict).Refusal);
        Assert.Equal(SaveRefusal.MapTablesMismatch, LoadOf(byJpsw, lake, Search.Mosaic, SaveCheck.Strict).Refusal);
    }

#if LOUM_NAMES
    [Fact]
    public void A_dev_load_onto_other_route_tables_carries_on_and_says_so()
    {
        // Decisions 396 and 428: what a strict load refuses, a dev load notes, and loads: `run --load a.sav --dev
        // --search jpsw` on a save the Mosaic made, to watch the two searches from one save.
        var lake = MovementTests.Lake();
        using var played = MovementTests.New(map: lake);

        var (refusal, _, report) = LoadOf(played, lake, Search.Jpsw, SaveCheck.Dev);

        Assert.Null(refusal);
        var note = Assert.Single(report, static n => n.Item == LoadItem.MapTables);
        Assert.EndsWith("under another search", note.Key, StringComparison.Ordinal);
        Assert.Empty(LoadOf(played, lake, Search.Mosaic, SaveCheck.Dev).Report); // the same tables: nothing to say
    }
#endif

#if LOUM_NAMES
    [Fact]
    public void A_walker_a_shape_shuts_in_off_its_cells_centre_stands_for_good_and_asks_no_more()
    {
        // Decision 463 through the ticks: unit 0 waits for its way on 300 and 100 milli-tiles off its tile's centre,
        // saved on grass where nothing stands, and loaded by a dev load of the same data, which repairs nothing, onto
        // the grass with a pen round it, every line out of the pen crossing its walls, the tile's centre outside. Taking
        // its way on, it stands where it is, its goal let go, and asks nothing more. Before, it walked to the tile's
        // centre through the pen.
        using var played = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(played);
        var (unit, start, _) = look.Units()[0];
        var inside = new Position(start.X + 300, start.Y + 100);
        played.Send(0, new MoveUnit(unit, inside));
        MovementTests.Steps(played, 40);
        played.Send(0, new MoveUnit(unit, new Position(inside.X + 10_000, inside.Y)));
        played.Step(); // the order taken: it waits on `inside` for its way on
        Assert.Equal((inside, inside), (look.Units()[0].At, look.Units()[0].Walk.Next));
        Assert.NotEqual(0, look.Units()[0].Walk.Due);

        Saved(
            played,
            (path, _) =>
            {
                Loum.Values.Shapes walls = new([
                    [
                        [(-60, -60), (60, -60), (60, 60), (-60, 60)],
                        [(-40, -40), (40, -40), (40, 40), (-40, 40)],
                    ],
                ]);
                var bare = MovementTests.Grid(64);
                var map = new MessyMap(
                    bare.Terrains,
                    bare.Size,
                    bare.Tiles.ToArray(),
                    new MessyObjects(5, [("pen", walls)]),
                    [new PlacedObject(inside, 0)]
                );
                var load = Sim.Load(
                    path,
                    GameDataFileTests.Points,
                    SaveCheck.Dev,
                    loaded => MessySystems.Add(loaded, map),
                    1
                );
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);

                MovementTests.Steps(loaded, MovementTests.Delay + 5);
                Assert.Equal((inside, MovementSystem.Standing(inside)), (after.Units()[0].At, after.Units()[0].Walk));
                MovementTests.Steps(loaded, 50);
                Assert.Equal((inside, MovementSystem.Standing(inside)), (after.Units()[0].At, after.Units()[0].Walk));
            }
        );
    }
#endif

    // `sim` saved to a file, and that file loaded strictly on the generated map, with `pathWorkers` path workers
    // (decision 415): a setting, no part of a save.
    private static Sim LoadedWith(Sim sim, GameData data, int pathWorkers)
    {
        var folder = Directory.CreateTempSubdirectory("messy-walk-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            using (var capture = sim.Capture())
                Write(capture, path);
            var load = SimColumns.LoadSplit(
                path,
                data,
                loaded => MessySystems.Add(loaded, data),
                threads: 1,
                rowsPerWorker: 4,
                pathWorkers
            );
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

    // A new sim on grass with a lake east of unit 1, which is sent across it, a route of several legs round an end
    // of the lake, and walked 5 ticks once its first waypoint came (decision 415): on its first leg, its waypoint
    // the turn, which the lake keeps from being pulled to the goal; wrapped round the lake's corner unless `wraps` says
    // not (decision 470).
    private static Sim OnItsFirstLeg(
        out Position origin,
        out Position goal,
        out Position turn,
        Search search = Search.Mosaic,
        TurnCuts? cuts = null,
        bool wraps = true
    )
    {
        var sim = MovementTests.New(map: MovementTests.Lake(), search: search, cuts: cuts, wraps: wraps);
        var look = MovementTests.Look.On(sim);
        var (unit, start, _) = look.Units()[0];
        origin = start;
        goal = new Position(44_700, start.Y + 250);
        sim.Send(0, new MoveUnit(unit, goal));
        MovementTests.Steps(sim, MovementTests.Delay + 5);
        turn = look.Units()[0].Walk.Next;
        Assert.Equal(goal, look.Units()[0].Walk.Goal);
        Assert.True(turn != goal && turn != origin, $"next {turn}, from {origin} to {goal}");
        Assert.NotEqual(origin, look.Units()[0].At);
        return sim;
    }

    [Fact]
    public void A_load_walks_on_to_its_waypoint_asks_again_and_arrives_when_the_sim_never_saved_does()
    {
        using var played = OnItsFirstLeg(out _, out var goal, out _);
        using var loaded = LoadedOn(played, GameDataFileTests.Points, MovementTests.Lake());

        var left = UntilStill(played, MovementTests.Look.On(played));
        var after = UntilStill(loaded, MovementTests.Look.On(loaded));

        Assert.Equal((goal, goal), (left.At, after.At));
        Assert.Equal(left.Ticks, after.Ticks);
        Assert.True(left.Ticks > 60, $"{left.Ticks} ticks"); // the way round the lake still to walk
        Assert.Equal(played.Checksum(), loaded.Checksum());
    }

    // A goblin spawned between two ticks, 3 ticks in, in two sims alike: one left to run, the other saved before the
    // unit's first tick and loaded with `check` on `data`. The run that never saved, the load, and the unit's id.
    private static (Sim Left, SimLoad Load, SimId Spawned) SavedUnticked(int threads, GameData data, SaveCheck check)
    {
        var left = MovementTests.New(threads: threads);
        try
        {
            var (load, spawned) = SavedUnticked(left, threads, data, check);
            return (left, load, spawned);
        }
        catch
        {
            left.Dispose();
            throw;
        }
    }

    private static (SimLoad Load, SimId Spawned) SavedUnticked(Sim left, int threads, GameData data, SaveCheck check)
    {
        using var played = MovementTests.New(threads: threads);
        MovementTests.Steps(left, 3);
        MovementTests.Steps(played, 3);
        var spawned = SimUnits.Spawn(left, GameDataFileTests.Points.Id(Units.Goblin));
        Assert.Equal(spawned, SimUnits.Spawn(played, GameDataFileTests.Points.Id(Units.Goblin)));
        var folder = Directory.CreateTempSubdirectory("messy-walk-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            using (var capture = played.Capture())
                Write(capture, path);
            var load = Sim.Load(
                path,
                data,
                check,
                sim => MessySystems.Add(sim, data),
                threads,
                rowsPerWorker: 4,
                pathWorkers: threads - 1
            );
            return (load, spawned);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_unit_spawned_and_saved_before_its_first_tick_loads_and_is_placed_as_in_the_run_that_never_saved(
        int threads
    )
    {
        // Decision 451 (#122): the saving sim's checksum is of a unit that has computed nothing yet. The load leaves
        // it so, still marked, and its first tick computes it and places it (#108), as in the run that never saved.
        var (unsaved, load, spawned) = SavedUnticked(threads, GameDataFileTests.Points, SaveCheck.Strict);
        using var left = unsaved;
        using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
        var (leftLook, loadedLook) = (MovementTests.Look.On(left), MovementTests.Look.On(loaded));
        Assert.Empty(load.Report);
        Assert.Equal(left.Checksum(), loaded.Checksum());

        left.Step();
        loaded.Step();

        var at = leftLook.Units().AsValueEnumerable().First(u => u.Id == spawned).At;
        Assert.NotEqual(Position.Nowhere, at);
        Assert.Equal(at, loadedLook.Units().AsValueEnumerable().First(u => u.Id == spawned).At);
        Assert.Equal(left.Checksum(), loaded.Checksum());
        MovementTests.Steps(left, 40);
        MovementTests.Steps(loaded, 40);
        Assert.Equal(left.Checksum(), loaded.Checksum());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_unit_spawned_and_saved_before_its_first_tick_loads_across_a_data_edit_and_is_computed_and_placed(
        int threads
    )
    {
        // A tolerant load across a data edit (a trait nothing holds added) compares no checksum, and its rebuild
        // computes every unit still marked (decision 451's note): the goblin's stats by the load, all of them cleared
        // by the end of the first tick, and the goblin placed by it on the tile of the run that never saved, a
        // placing drawn by its id and the tick.
        var edited = GameDataFileTests.EditedPoints(
            "traits.yaml",
            static text =>
                text.Replace(
                    "    cheerful:",
                    "    reloaded: { look: { name: R, description: \"\" } }\n    cheerful:",
                    StringComparison.Ordinal
                )
        );
        var (unsaved, load, spawned) = SavedUnticked(threads, edited, SaveCheck.Tolerant);
        using var left = unsaved;
        using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
        var (leftLook, loadedLook) = (MovementTests.Look.On(left), MovementTests.Look.On(loaded));
        Assert.Contains(
            load.Report,
            static n => n is { Item: LoadItem.Bit, Change: LoadChange.New, Key: "traits.reloaded" }
        );
        Assert.DoesNotContain(SimColumns.Of(loaded).Rows, static r => r.Column == "StatsDirty" && r.Values[0] != 0);

        left.Step();
        loaded.Step();

        var at = leftLook.Units().AsValueEnumerable().First(u => u.Id == spawned).At;
        Assert.NotEqual(Position.Nowhere, at);
        Assert.Equal(at, loadedLook.Units().AsValueEnumerable().First(u => u.Id == spawned).At);
        Assert.DoesNotContain(SimColumns.Of(loaded).Rows, static r => r.Column == "StatsDirty" && r.Values[0] != 0);
    }

    // The game's data with a trait added that nothing uses: a data edit that changes nothing a walk reads.
    internal static GameData TraitAdded() =>
        GameDataFileTests.EditedPoints(
            "traits.yaml",
            static text =>
                text.Replace(
                    "    cheerful:",
                    "    reloaded: { look: { name: R, description: \"\" } }\n    cheerful:",
                    StringComparison.Ordinal
                )
        );

#if LOUM_NAMES
    // Decision 422: a reload across a data edit is a load (its searches asked again on the first tick, decision 415),
    // so a walker in flight walks on and arrives when the sim never reloaded does. Its turns cut and wrapped, as the
    // game's: a wrap's held bends that still hold are kept (decision 475), what it asked from the last asked again.
    [Fact]
    public void A_reload_across_a_data_edit_walks_on_and_arrives_when_the_sim_never_reloaded_does()
    {
        using var played = OnItsFirstLeg(out _, out var goal, out _);
        var edited = TraitAdded();

        var load = played.Reload(edited, sim => MessySystems.Add(sim, MovementTests.Lake()));

        using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
        Assert.Contains(
            load.Report,
            static n => n is { Item: LoadItem.Bit, Change: LoadChange.New, Key: "traits.reloaded" }
        );
        var left = UntilStill(played, MovementTests.Look.On(played));
        var after = UntilStill(loaded, MovementTests.Look.On(loaded));
        Assert.Equal((goal, goal), (left.At, after.At));
        Assert.Equal(left.Ticks, after.Ticks);
        Assert.True(left.Ticks > 60, $"{left.Ticks} ticks");
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(2UL)]
    [InlineData(3UL)]
    public void A_hot_reload_mid_walk_lets_no_walker_arrive_later_than_the_sim_never_reloaded(ulong seed)
    {
        // Decision 475: 6 walkers sent across the seed's generated map, its terrains, trees and boulders, and the sim
        // reloaded across a trivial data edit at 8 moments of their walks. Each keeps the way it holds, its waypoint,
        // a wrap's bend or a cut's point as often as not, and the points after it, which all still hold, so it walks on
        // as the sim never reloaded does. Pulled afresh, every cut let go, 4, 7 and 9 of the 48 arrivals of seeds 1, 2
        // and 3 came later; keeping held points after the waypoint alone, 4, 7 and 6.
        var edited = TraitAdded();
        var later = 0;
        for (var moment = 0; moment < 8; moment++)
        {
            using var played = SentAcross(seed, 1);
            MovementTests.Steps(played, 4 + (moment * 10)); // 5 + 10 × moment ticks in
            var load = played.Reload(edited, sim => MessySystems.Add(sim, edited));
            using var loaded =
                load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");

            var never = Arrivals(played);
            var after = Arrivals(loaded);
            for (var i = 0; i < Walkers; i++)
                later += Late(after[i]) > Late(never[i]) ? 1 : 0;
        }
        Assert.True(later == 0, $"{later} of {8 * Walkers} arrivals later");
        static int Late(int tick) => tick < 0 ? int.MaxValue : tick; // never: the latest of all
    }

    [Fact]
    public void A_hot_reload_mid_walk_gives_one_sim_at_1_and_4_threads()
    {
        // Decision 475's kept ways, and the ways pulled afresh, the same whatever the threads: a reload 25 ticks into
        // the walks, then 200 ticks walked, gives one checksum.
        var edited = TraitAdded();
        var sums = new ulong[2];
        int[] threads = [1, 4];
        for (var i = 0; i < threads.Length; i++)
        {
            using var played = SentAcross(1, threads[i]);
            MovementTests.Steps(played, 24);
            var load = played.Reload(edited, sim => MessySystems.Add(sim, edited));
            using var loaded =
                load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
            MovementTests.Steps(loaded, 200);
            sums[i] = loaded.Checksum();
        }
        Assert.Equal(sums[0], sums[1]);
    }

    // A new sim of `seed` on its generated map, at `threads` threads, its first `Walkers` units, by id, sent across
    // the map to the point mirroring theirs, or the nearest each crosses, and stepped once, every order taken.
    private static Sim SentAcross(ulong seed, int threads)
    {
        var played = MovementTests.New(out var map, seed, threads);
        var look = MovementTests.Look.On(played);
        var walks = map.Terrains.Kind(MessyTerrains.Walk);
        var side = map.Size * MessyMap.TileSize;
        foreach (var (unit, at, _) in look.Units()[..Walkers])
        {
            var across = map.Reachable(walks, new Position(side - 1 - at.X, side - 1 - at.Y));
            played.Send(0, new MoveUnit(unit, across ?? at));
        }
        played.Step();
        Assert.Empty(look.Rejected);
        return played;
    }

    // How many walkers `SentAcross` sends.
    private const int Walkers = 6;

    // The tick each of `sim`'s first `Walkers` units, by id, stands still on its goal from now, 3,000 at most, -1 never.
    private static int[] Arrivals(Sim sim)
    {
        var look = MovementTests.Look.On(sim);
        var ticks = new int[Walkers];
        Array.Fill(ticks, -1);
        for (var tick = 0; tick < 3_000 && ticks.AsValueEnumerable().Contains(-1); tick++)
        {
            var units = look.Units();
            for (var i = 0; i < Walkers; i++)
            {
                var (_, at, walk) = units[i];
                if (ticks[i] < 0 && at == walk.Goal && at == walk.Next && walk.Left == 0)
                    ticks[i] = tick;
            }
            sim.Step();
        }
        return ticks;
    }
#endif

    [Fact]
    public void A_unit_whose_route_is_gone_when_it_asks_again_stands_at_its_waypoint()
    {
        using var played = OnItsFirstLeg(out var origin, out var goal, out var turn, Search.Jpsw);
        // The same ground with water all round the goal's tile: where it stood and its waypoint still walked on.
        int gx = goal.X / 1000,
            gy = goal.Y / 1000;
        var lake = MovementTests.Lake();
        var walled = MovementTests.Map(
            64,
            (x, y) =>
                Math.Max(Math.Abs(x - gx), Math.Abs(y - gy)) == 1 ? "water"
                : lake.Cost(lake.Terrains.Kind(MessyTerrains.Walk), x, y) == 0 ? "water"
                : "grass"
        );
        using var loaded = LoadedOn(played, GameDataFileTests.Points, walled);
        var look = MovementTests.Look.On(loaded);

        var (ticks, at) = UntilStill(loaded, look);

        Assert.Equal(turn, at); // it walked its leg out, asked, and no route answered
        Assert.True(ticks is > 2 and < 200, $"{ticks} ticks");
        Assert.Equal((turn, turn), (look.Units()[0].Walk.Goal, look.Units()[0].Walk.Next));
        Assert.Empty(look.Rejected); // no order to reject: it only stands
        Assert.NotEqual(origin, at);
    }

    [Fact]
    public void A_unit_a_load_of_the_same_data_leaves_off_a_smaller_map_faults_nothing_and_no_route_answers_it()
    {
        // A map a test gives a load of the same data, smaller: every unit near the old centre is off it. Only a
        // tolerant load across a data edit moves it back (below); here its step is gone, and it stands.
        using var played = OnItsFirstLeg(out _, out _, out _, Search.Jpsw);
        var small = MovementTests.Grid(16);
        using var loaded = LoadedOn(played, GameDataFileTests.Points, small);
        var look = MovementTests.Look.On(loaded);
        var (unit, saved, _) = look.Units()[0];
        Assert.False(small.Holds(saved));

        var (ticks, at) = UntilStill(loaded, look);
        Assert.Equal((1, saved), (ticks, at)); // it stands on the first tick

        // An order to a point of the map: no route from where it stands. Its sequence number counts on from the
        // save's, the saving run having sent one (#108).
        loaded.Send(0, new MoveUnit(unit, new Position(8_500, 8_500)));
        loaded.Step();
        Assert.Equal([new CommandRejected(0, 2, (int)MoveRefusal.Unreachable)], look.Rejected);
        Assert.Equal(saved, look.Units()[0].At);
    }

    [Fact]
    public void A_unit_whose_waypoint_a_smaller_map_no_longer_holds_ends_its_step_and_stands_on_the_map()
    {
        // A map that ends between the unit and its waypoint: 2 tiles on from its start, each way.
        using var played = OnItsFirstLeg(out var origin, out _, out var turn, Search.Jpsw);
        var size = (Math.Max(origin.X, origin.Y) / 1000) + 2;
        var small = MovementTests.Grid(size);
        using var loaded = LoadedOn(played, GameDataFileTests.Points, small);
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
        Assert.Equal((end, MovementSystem.Standing(end)), (at, walk)); // the step it was on walked, and no step after it
    }

    [Fact]
    public void An_order_for_a_unit_whose_kind_crosses_no_tile_of_the_map_is_refused_for_that()
    {
        // The two kinds started on a shore both cross, saved, and loaded onto a map all water: the swimmer swims,
        // and the walker's kind crosses nothing, though the map isn't without a tile something crosses.
        var (data, factions) = MovementTests.TwoKindsData();
        var terrains = MessyTerrains.Of(data);
        using var played = new Sim(1, data, MessyStart.Of(data, factions), 1);
        MessySystems.Add(
            played,
            MovementTests.Map(16, static (_, y) => y == 8 ? "shore" : "grass", terrains),
            search: Search.Jpsw
        );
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

    // A system that keeps what a load's repairs are told of the routes (decision 475).
    private sealed class RoutesProbe : ISystem, ILoadRepair
    {
        public bool? Kept { get; private set; }

        public void Run(in Tick tick) { }

        public void Repair(LoadRepairs repairs) => Kept = repairs.RoutesKept;
    }

    [Theory]
    [InlineData(Search.Mosaic, false, true)]
    [InlineData(Search.Mosaic, true, false)]
    [InlineData(Search.Jpsw, false, false)]
    public void A_load_across_a_data_edit_tells_its_repairs_whether_the_routes_are_the_saves(
        Search search,
        bool dearer,
        bool kept
    )
    {
        // Decision 475 (LoadRepairs.RoutesKept): an edit of a terrain's look leaves the Mosaic's tables as the save
        // holds them; dirt made dearer, on a map with dirt, changes them; JPSW keeps none, so whether its routes
        // changed is never known.
        string Ground(int x, int y) => x < 20 ? "dirt" : "grass";
        using var played = MovementTests.New(map: MovementTests.Map(64, Ground), search: search);
        Saved(
            played,
            (path, folder) =>
            {
                var edited = dearer
                    ? Edited(
                        folder,
                        "dirt:  { look: { name: Dirt },  cost: { walk: 2 }, buildable: true }",
                        "dirt:  { look: { name: Dirt },  cost: { walk: 5 }, buildable: true }"
                    )
                    : Edited(folder, "{ look: { name: Dirt },", "{ look: { name: Mud },");
                var map = MovementTests.Map(64, Ground, MessyTerrains.Of(edited));
                RoutesProbe? probe = null;
                var load = Sim.Load(
                    path,
                    edited,
                    SaveCheck.Tolerant,
                    loaded =>
                    {
                        MessySystems.Add(loaded, map, search: search);
                        loaded.Add(_ => probe = new RoutesProbe());
                    },
                    1
                );
                using var sim = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                Assert.Equal(kept, probe!.Kept); // !: Add ran the factory
            }
        );
    }

    // Grass, 64 tiles a side, a tile cut into 5 sub-tiles a side, with one map object standing at `at`, of `shapes`.
    private static MessyMap WithPost(Position at, Loum.Values.Shapes shapes)
    {
        var bare = MovementTests.Grid(64);
        return new MessyMap(
            bare.Terrains,
            bare.Size,
            bare.Tiles.ToArray(),
            new MessyObjects(5, [("post", shapes)]),
            [new PlacedObject(at, 0)]
        );
    }

    // `played` saved, and loaded across a data edit that changes nothing a walk reads onto `map`: `use` given the
    // loaded sim and what its repairs were told of the routes.
    private static void ReloadedOnto(Sim played, MessyMap map, Action<Sim, bool?> use) =>
        Saved(
            played,
            (path, _) =>
            {
                RoutesProbe? probe = null;
                var load = Sim.Load(
                    path,
                    TraitAdded(),
                    SaveCheck.Tolerant,
                    loaded =>
                    {
                        MessySystems.Add(loaded, map);
                        loaded.Add(_ => probe = new RoutesProbe());
                    },
                    1
                );
                using var sim = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                use(sim, probe!.Kept); // !: Add ran the factory
            }
        );

    [Fact]
    public void A_load_onto_a_shape_grown_across_a_held_line_with_the_same_sub_tiles_pulls_the_walker_afresh()
    {
        // Decision 475's line test, where the route tables are the save's: a post 3 tiles east of unit 1, on its row,
        // two shapes, one blocking the sub-tile 200 milli-tiles south of the row and one beside it covering no
        // sub-tile's centre, 30 milli-tiles off the row. Sent 8 tiles east, it walks straight along the row, its
        // waypoint its goal. Saved there and loaded with the second shape grown 60 milli-tiles north, across the row:
        // still no sub-tile's centre covered, so the same masks and tables, but the held line now crosses a shape, so
        // the repair pulls it afresh, round the post, and it gets to its goal. Onto the post as it was, it keeps it.
        using var bare = MovementTests.New(seed: MovementTests.EastSeed, map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(bare).Units()[0].At;
        var post = start with { X = start.X + 3_000 };
        (int, int)[] blocking = [(-50, 150), (50, 150), (50, 250), (-50, 250)];
        Loum.Values.Shapes Post(int top) =>
            new([
                [blocking],
                [
                    [(60, top), (90, top), (90, 140), (60, 140)],
                ],
            ]);
        var map = WithPost(post, Post(30));
        using var played = MovementTests.New(seed: MovementTests.EastSeed, map: map);
        var look = MovementTests.Look.On(played);
        var goal = start with { X = start.X + 8_000 };
        played.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        MovementTests.Steps(played, MovementTests.Delay + 3);
        var walk = look.Units()[0].Walk;
        Assert.Equal((goal, 0), (walk.Next, walk.CutsLeft));

        ReloadedOnto(
            played,
            map,
            (loaded, kept) => Assert.Equal((true, walk), (kept, MovementTests.Look.On(loaded).Units()[0].Walk))
        );
        ReloadedOnto(
            played,
            WithPost(post, Post(-30)),
            (loaded, kept) =>
            {
                var after = MovementTests.Look.On(loaded);
                Assert.True(kept);
                Assert.NotEqual(goal, after.Units()[0].Walk.Next);
                Assert.Equal(goal, UntilStill(loaded, after).At);
            }
        );
    }

    [Fact]
    public void A_load_that_cuts_a_goal_off_its_cells_centre_with_the_same_sub_tiles_moves_it_and_pulls_afresh()
    {
        // Decisions 464, 467 and 475: a goal 260 milli-tiles west of a tile's centre, 5 tiles east of unit 1 on its
        // row, in a tile a post masks (a sub-tile 400 south and 200 east of the centre blocked), a thin wall west of
        // the goal's sub-tile's centre. Saved on the way there, its waypoint its goal, and loaded with the wall grown
        // to stand between the goal and that centre: no sub-tile's centre covered, so the same masks and tables, but
        // the goal is cut off its cell's centre, so the repair moves it as an order onto it goes, and the walker, its
        // goal moved, is pulled afresh and gets there.
        using var bare = MovementTests.New(map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(bare).Units()[0].At;
        var post = start with { X = start.X + 5_000 };
        var goal = post with { X = post.X - 260 };
        (int, int)[] blocking = [(150, 350), (250, 350), (250, 450), (150, 450)];
        Loum.Values.Shapes Post(int top) =>
            new([
                [blocking],
                [
                    [(-240, top), (-220, top), (-220, 90), (-240, 90)],
                ],
            ]);
        using var played = MovementTests.New(map: WithPost(post, Post(50)));
        var look = MovementTests.Look.On(played);
        played.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        MovementTests.Steps(played, MovementTests.Delay + 3);
        Assert.Equal((goal, goal), (look.Units()[0].Walk.Next, look.Units()[0].Walk.Goal));

        ReloadedOnto(
            played,
            WithPost(post, Post(-90)),
            (loaded, kept) =>
            {
                var after = MovementTests.Look.On(loaded);
                var moved = after.Units()[0].Walk.Goal;
                Assert.True(kept);
                Assert.NotEqual(goal, moved);
                Assert.Equal(moved, UntilStill(loaded, after).At);
            }
        );
    }

    [Fact]
    public void A_save_taken_mid_step_on_dirt_carries_its_effort_over_and_arrives_on_time()
    {
        // All dirt, 5 tiles along a row: 4,000 effort for the half tile from its centre, then 8,000 a tile, 80 ticks
        // at 500. Saved after 21 of them, 6,500 into the second stretch: what's left of it, 1,500, comes back with
        // the load, and the unit arrives on the 80th tick.
        var map = MovementTests.Map(64, static (_, _) => "dirt");
        using var played = MovementTests.New(map: map);
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        var goal = origin with { X = origin.X + 5_000 };
        played.Send(0, new MoveUnit(unit, goal));
        MovementTests.Steps(played, MovementTests.Delay + 21);
        var (_, at, walk) = look.Units()[0];
        Assert.Equal((1_500, 8_000, origin.X + 1_312), (walk.Left, walk.Effort, at.X)); // 187.5 short of the stretch's end

        using var loaded = LoadedOn(played, GameDataFileTests.Points, map);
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
                GameDataFileTests.Points,
                Played,
                static loaded => MessySystems.Add(loaded, GameDataFileTests.Points),
                ticks: 300
            )
        );
    }

    // Seed 1's units on the generated map, saved with searches in flight of both kinds (decision 415): unit 1 sent to
    // a corner and walking, the way on from its next waypoint asked and not yet come; every other unit ordered to
    // another corner on every tick, the last order's first waypoint still to come, so each stands where it waits.
    private static Sim PlayedWithSearchesInFlight(int threads, int workers = -1)
    {
        var sim = MovementTests.New(threads: threads, workers: workers);
        var look = MovementTests.Look.On(sim);
        var ids = MovementTests.Ids(sim);
        sim.Send(0, new MoveUnit(ids[0], new Position(1_500, 1_500)));
        for (var tick = 1; tick <= 400; tick++)
        {
            MovementTests.Send(sim, ids.GetRange(1, ids.Count - 1), tick);
            sim.Step();
            var units = look.Units();
            var (_, at, first) = units[0];
            // Unit 1 walking with its way on asked, and another unit standing where it waits for its own: the first
            // tick both kinds are in flight, whichever search answers (decision 433).
            var walking = first.Left > 0 && first.Due > sim.Tick && at != first.Next && first.Next != first.Goal;
            if (walking && units[1..].AsValueEnumerable().Any(static u => u.Walk.Left == 0 && u.At == u.Walk.Next))
                return sim;
        }
        throw new InvalidOperationException("Unit 1 never had its way on asked while walking as another unit waited.");
    }

    [Fact]
    public void The_sim_saved_with_searches_in_flight_holds_a_walker_asking_its_way_on_and_units_waiting_for_their_first()
    {
        using var sim = PlayedWithSearchesInFlight(threads: 1);

        var units = MovementTests.Look.On(sim).Units();

        var (_, at, walking) = units[0];
        Assert.True(walking.Left > 0 && walking.Due > sim.Tick && at != walking.Next && walking.Next != walking.Goal);
        // Ordered to another corner every tick: each has an order's answer still to come, due on the tick the first
        // order's was or, once it set off, the delay after its last (#114's rule), and none is on its goal.
        Assert.All(units[1..], unit => Assert.True(unit.Walk.Due > sim.Tick, $"{unit.Walk} at {sim.Tick}"));
        Assert.All(units[1..], static unit => Assert.NotEqual(unit.At, unit.Walk.Goal));
        Assert.Contains(units[1..], static unit => unit.Walk.Left == 0 && unit.At == unit.Walk.Next); // waiting
    }

    [Fact]
    public void A_sim_saved_with_searches_in_flight_continues_as_if_never_saved()
    {
        // Decision 415: what's in flight is each unit's `Walk`, which a save holds. A load asks again, and takes each
        // answer on the tick it was due: as saved and with its rows the other way round, at 1 and 4 threads, the
        // loaded sim keeps up with the one never saved, every column and the checksum, tick by tick.
        Assert.Empty(
            SaveKit.Continuation(
                GameDataFileTests.Points,
                static threads => PlayedWithSearchesInFlight(threads),
                static loaded => MessySystems.Add(loaded, GameDataFileTests.Points),
                ticks: 300
            )
        );
    }

    [Fact]
    public void A_loads_first_tick_searches_what_is_due_on_it_as_it_is_taken_and_asks_the_rest_the_delay_ahead()
    {
        // Decision 415, #119: a load asks again, on its first tick, what the save holds in flight, except what's due
        // on that very tick, searched on the sim's thread as each unit takes it: one unasked answer for each such
        // unit, and never one after, each later answer asked the delay before.
        using var played = PlayedWithSearchesInFlight(threads: 1);
        var dueNow = MovementTests
            .Look.On(played)
            .Units()
            .AsValueEnumerable()
            .Count(unit => unit.Walk.Due == played.Tick + 1);
        Assert.True(dueNow > 0, "No unit's answer is due on the load's first tick.");
        using var loaded = LoadedWith(played, GameDataFileTests.Points, pathWorkers: 1);

        loaded.Step();
        Assert.Equal(dueNow, SimColumns.UnaskedAnswers(loaded));
        MovementTests.Steps(loaded, 100);

        Assert.Equal(dueNow, SimColumns.UnaskedAnswers(loaded));
        Assert.Equal(0L, SimColumns.UnaskedAnswers(played));
    }

    [Theory]
    [InlineData(0)] // every search the sim's thread's, as its answer is due
    [InlineData(5)]
    public void A_save_at_one_path_worker_count_loads_at_another_and_continues_as_if_never_saved(int pathWorkers)
    {
        // Decision 415: the path workers are a setting of the sim's, no part of a save, and a tick is the same at any
        // count. Saved with searches in flight by a sim of 3, loaded by one of `pathWorkers`: tick by tick, the same
        // checksum as the sim played on.
        using var played = PlayedWithSearchesInFlight(threads: 1, workers: 3);
        using var loaded = LoadedWith(played, GameDataFileTests.Points, pathWorkers);
        Assert.Equal(pathWorkers, loaded.PathWorkers);
        Assert.Equal(3, played.PathWorkers);

        for (var tick = 0; tick < 100; tick++)
        {
            played.Step();
            loaded.Step();
            Assert.Equal(played.Checksum(), loaded.Checksum());
        }

        Assert.Equal(played.Tick, loaded.Tick);
        if (pathWorkers > 0)
            Assert.True(SimColumns.PathSearches(loaded).ByWorkers > 0, "No path worker searched after the load.");
        else
            Assert.Equal(0L, SimColumns.PathSearches(loaded).ByWorkers);
    }

    [Fact]
    public void A_loaded_step_in_a_tile_its_kind_cant_cross_is_let_go_and_the_unit_stands_where_it_is()
    {
        // Saved mid-step on grass, and loaded strictly onto a map a test gives with rock on the step's tile, which
        // only a file no build wrote could hold on the map the save was played on (#119): the step isn't walked, as
        // it would carry the unit through the rock at a pace no tile sets; the unit stands where the save put it, as a
        // unit on a closed tile does (decision 416's note), and keeps standing.
        using var played = MovementTests.New(map: MovementTests.Grid(64), search: Search.Jpsw);
        var origin = MovementTests.Look.On(played).Units()[0].At;
        played.Send(0, new MoveUnit(MovementTests.Look.On(played).Units()[0].Id, origin with { X = origin.X + 5_000 }));
        MovementTests.Steps(played, MovementTests.Delay + 6); // the first stretch, 4 ticks, then a quarter of the next
        var before = MovementTests.Look.On(played).Units()[0];
        Assert.Equal((origin.X + 750, 3_000), (before.At.X, before.Walk.Left));
        var tile = (before.At.X / 1000, before.At.Y / 1000);
        var rocky = MovementTests.Grid(64, (x, y) => (x, y) == tile);

        using var loaded = LoadedOn(played, GameDataFileTests.Points, rocky);
        var look = MovementTests.Look.On(loaded);
        Assert.Equal(before, look.Units()[0]); // as the save holds it: a strict load repairs nothing
        loaded.Step();

        Assert.Equal((before.At, MovementSystem.Standing(before.At)), (look.Units()[0].At, look.Units()[0].Walk));
        MovementTests.Steps(loaded, 20);
        Assert.Equal((before.At, MovementSystem.Standing(before.At)), (look.Units()[0].At, look.Units()[0].Walk));
    }

    [Fact]
    public void A_loaded_waypoint_across_a_tile_its_kind_cant_cross_is_walked_to_the_last_step_before_it_then_round_it()
    {
        // As above, the rock two tiles ahead on the line to the waypoint instead: the step the unit is on is still
        // one its kind crosses, so it walks it out, and the next; the stretch ending on the rock's edge, a point on
        // the rock by `TileOf`, where no order could reach the unit, isn't set (#119), and the unit stands where the
        // last one ended, never on the rock, where it walked through at the cheapest pace. From there it asks its
        // way on, as a walker does whose way an edit of the map cut (decision 432): the answer, the delay later,
        // leads it round the rock to its goal.
        using var played = MovementTests.New(map: MovementTests.Grid(64), search: Search.Jpsw);
        var origin = MovementTests.Look.On(played).Units()[0].At;
        var goal = origin with { X = origin.X + 5_000 };
        played.Send(0, new MoveUnit(MovementTests.Look.On(played).Units()[0].Id, goal));
        MovementTests.Steps(played, MovementTests.Delay + 6);
        var before = MovementTests.Look.On(played).Units()[0];
        Assert.Equal(goal, before.Walk.Next); // pulled to the goal: open grass
        var rock = ((before.At.X / 1000) + 2, before.At.Y / 1000);
        var rocky = MovementTests.Grid(64, (x, y) => (x, y) == rock);
        var byFoot = rocky.Terrains.Kind(MessyTerrains.Walk);
        var stood = new Position((rock.Item1 - 1) * 1000, origin.Y); // the last step's end: the tile before the rock

        using var loaded = LoadedOn(played, GameDataFileTests.Points, rocky);
        var look = MovementTests.Look.On(loaded);
        var waited = 0;
        for (var tick = 0; tick < 120; tick++)
        {
            loaded.Step();
            var (_, at, walk) = look.Units()[0];
            Assert.True(rocky.Cost(byFoot, at.X / 1000, at.Y / 1000) != 0, $"On the rock at {at}.");
            // Standing before the rock, its goal kept, the way on asked and still to come.
            var waiting = MovementSystem.Standing(stood) with
            {
                Goal = goal,
                Due = walk.Due,
            };
            if (at == stood && walk.Due != 0 && walk.Equals(waiting))
                waited++;
        }
        Assert.Equal(MovementTests.Delay, waited); // the tick it stopped on, and those before the answer's
        Assert.Equal((goal, MovementSystem.Standing(goal)), (look.Units()[0].At, look.Units()[0].Walk));
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void A_load_whose_answer_is_due_further_off_than_this_build_asks_has_the_unit_ask_again()
    {
        // Saved by a sim whose answers take 20 ticks, the unit standing, its first waypoint due on tick 21; loaded by
        // one whose answers take the game's delay. No build asks that far ahead, so what the file says is in flight
        // isn't waited for: the unit asks again on its first tick, and sets off the delay later.
        using var played = MovementTests.New(map: MovementTests.Grid(64), delay: 20);
        var (unit, origin, _) = MovementTests.Look.On(played).Units()[0];
        var goal = origin with { X = origin.X + 3_000 };
        played.Send(0, new MoveUnit(unit, goal));
        played.Step();
        Assert.Equal(
            MovementSystem.Standing(origin) with
            {
                Goal = goal,
                Due = 21,
            },
            MovementTests.Look.On(played).Units()[0].Walk
        );

        using var loaded = LoadedOn(played, GameDataFileTests.Points, MovementTests.Grid(64));
        var look = MovementTests.Look.On(loaded);
        loaded.Step(); // tick 2

        Assert.Equal(
            MovementSystem.Standing(origin) with
            {
                Goal = goal,
                Due = 2 + MovementTests.Delay,
            },
            look.Units()[0].Walk
        );
        MovementTests.Steps(loaded, MovementTests.Delay);
        Assert.Equal(origin with { X = origin.X + 125 }, look.Units()[0].At); // set off on tick 2 + Delay
        Assert.Equal((24 - 1, goal), UntilStill(loaded, look)); // 3 steps of grass, 24 ticks
    }

    [Fact]
    public void A_load_of_a_walker_whose_way_on_is_due_further_off_than_this_build_asks_asks_it_again_in_time()
    {
        // Sent across the lake by a sim whose answers take 20 ticks: it asks the way on from its first turn 20 ticks
        // ahead, and is saved 2 ticks after. Loaded by a sim of the game's delay, that answer is further off than it
        // asks: asked again as it nears the turn, it's there as the unit is, and no tick is lost: the loaded sim and
        // the one played on arrive together. Unwrapped (decision 470): wrapped, its leg across the lake's end is 2 tiles,
        // 16 ticks, which a sim whose answers take 20 waits on, where the loaded one doesn't.
        var map = MovementTests.Lake();
        using var played = MovementTests.New(map: map, delay: 20, wraps: false);
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        var goal = new Position(44_700, origin.Y + 250);
        played.Send(0, new MoveUnit(unit, goal));
        var asked = 0L;
        for (var tick = 1; tick <= 500 && asked == 0; tick++)
        {
            played.Step();
            var walking = look.Units()[0].Walk;
            if (walking.Left > 0 && walking.Due > played.Tick && walking.Next != walking.Goal)
                asked = played.Tick;
        }
        Assert.True(asked > 20, $"asked at {asked}");
        MovementTests.Steps(played, 2);
        Assert.True(look.Units()[0].Walk.Due - played.Tick > MovementTests.Delay, "not further off than the game asks");

        using var loaded = LoadedOn(played, GameDataFileTests.Points, map, wraps: false);
        var after = MovementTests.Look.On(loaded);
        loaded.Step();

        Assert.Equal(0L, after.Units()[0].Walk.Due); // not waited for: nothing is asked yet
        var (ticks, at) = UntilStill(loaded, after);
        Assert.Equal((goal, goal), (at, UntilStill(played, look).At));
        Assert.True(ticks > 0 && loaded.Tick == played.Tick, $"loaded at {loaded.Tick}, played at {played.Tick}");
    }

    [Fact]
    public void A_tolerant_load_that_gives_a_walker_another_waypoint_lets_go_what_it_asked_from_the_old_one()
    {
        // The zigzag's walls, the first's gap a tile of dirt on the way to the next: sent 10 tiles south by a sim
        // whose answers take 20 ticks, its route goes through the dirt, and it asks the way on from its first
        // waypoint 20 ticks ahead. Saved then, on a stretch, and loaded with dirt made a terrain nothing crosses: its
        // way asked again from the stretch's end goes through the other gap, to another waypoint, and what it had
        // asked from the old one is let go, asked again in time for the new.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        int sx = start.X / 1000,
            sy = start.Y / 1000;
        string Ground(int x, int y) =>
            (x, y) == (sx - 6, sy + 2) ? "dirt"
            : y > sy
            && y < sy + 10
            && (y - sy) % 2 == 0
            && x >= sx - 6
            && x <= sx + 6
            && x != ((y - sy) % 4 == 0 ? sx - 6 : sx + 6)
                ? "rock"
            : "grass";
        using var played = MovementTests.New(map: MovementTests.Map(64, Ground), delay: 20);
        var look = MovementTests.Look.On(played);
        var goal = start with { Y = start.Y + 10_000 };
        played.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        Walk walking = default;
        Position saved = default;
        for (var tick = 1; tick <= 500 && walking.Due == 0; tick++)
        {
            played.Step();
            (_, saved, walking) = look.Units()[0];
            if (walking.Left == 0 || walking.Due <= played.Tick || walking.Next == walking.Goal)
                walking.Due = 0;
        }
        Assert.True(walking.Due > played.Tick, $"due {walking.Due} at tick {played.Tick}");
        Assert.NotEqual(walking.StepEnd, walking.Next); // its waypoint is further on
        var dirt = MessyMap.Centre(sx - 6, sy + 2);
        Assert.True(walking.Next.X < start.X, $"its way is through the dirt at {dirt}, not toward {walking.Next}");

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(
                    folder,
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 }, buildable: true }",
                    "dirt:  { look: { name: Dirt },  cost: {}, buildable: true }"
                );
                var map = MovementTests.Map(64, Ground, MessyTerrains.Of(edited));
                var walk = map.Terrains.Kind(MessyTerrains.Walk);
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, map, 20), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);

                var (_, at, rerouted) = after.Units()[0];
                Assert.Equal((saved, walking.StepEnd, walking.Left), (at, rerouted.StepEnd, rerouted.Left)); // its step kept
                Assert.NotEqual(walking.Next, rerouted.Next);
                Assert.Equal(0L, rerouted.Due);
                var ticks = 0;
                while (after.Units()[0].At != goal && ticks < 500)
                {
                    loaded.Step();
                    ticks++;
                    var now = after.Units()[0].At;
                    Assert.True(map.Cost(walk, now.X / 1000, now.Y / 1000) != 0, $"On a closed tile at {now}.");
                }
                Assert.Equal((goal, MovementSystem.Standing(goal)), (after.Units()[0].At, after.Units()[0].Walk));
            }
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
                    GameDataFileTests.Points,
                    SaveCheck.Strict,
                    loaded => made = MessySystems.Add(loaded, GameDataFileTests.Points),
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

    // Messy's data with `from` replaced by `to` in map.yaml's text, checked, from a folder of its own under `folder`.
    private static GameData Edited(string folder, string from, string to)
    {
        var text = GameDataFileTests.PointsText("map.yaml");
        Assert.Contains(from, text, StringComparison.Ordinal);
        var data = Directory.CreateDirectory(Path.Combine(folder, "data"));
        GameDataFileTests.WritePoints(data.FullName, ("map.yaml", text.Replace(from, to, StringComparison.Ordinal)));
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

    [Theory]
    [InlineData(SaveCheck.Tolerant)]
#if LOUM_NAMES
    [InlineData(SaveCheck.Dev)]
#endif
    public void A_load_across_an_edit_keeps_the_saved_map_and_says_where_its_route_tables_differ(SaveCheck check)
    {
        // Decisions 428 and 449: the map is the save's, so the data edited to a map of 16 loads the map of 64 it was
        // played on; dirt made dearer builds other tables from that grid, which a load across the edit says, never
        // refusing, a dev load no more than a player's.
        using var played = MovementTests.New();
        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(folder, "  size: 64  ", "  size: 16  ");
                MessyMap? kept = null;
                var load = Sim.Load(path, edited, check, loaded => kept = MessySystems.Add(loaded, edited), threads: 1);
                using (var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}"))
                {
                    Assert.Equal(64, kept!.Size); // !: the load added the systems
                    Assert.DoesNotContain(load.Report, static note => note.Item == LoadItem.MapTables);
                }

                var dearer = Edited(folder, "cost: { walk: 2 },", "cost: { walk: 3 },");
                var other = Sim.Load(path, dearer, check, loaded => MessySystems.Add(loaded, dearer), threads: 1);
                using var after = other.Sim ?? throw new InvalidOperationException($"Refused: {other.Refusal}");
                var note = Assert.Single(other.Report, static n => n.Item == LoadItem.MapTables);
                Assert.Equal(LoadChange.New, note.Change);
            }
        );
    }

    [Fact]
    public void Two_sims_alike_but_for_their_search_part_at_the_checksum_and_jpsws_holds_no_tables_hash()
    {
        // Decisions 428 and 430: the checksum covers the tables' hashes, so two builds whose tables differ part at
        // the first one compared; under JPSW, which keeps none, it's what it was before the Mosaic (the checksums
        // CI compares under `--search jpsw` are master's, byte for byte).
        var lake = MovementTests.Lake();
        using var mosaic = MovementTests.New(map: lake);
        using var again = MovementTests.New(map: lake);
        using var jpsw = MovementTests.New(map: lake, search: Search.Jpsw);

        Assert.Equal(mosaic.Checksum(), again.Checksum());
        Assert.NotEqual(mosaic.Checksum(), jpsw.Checksum());
        Assert.Equal(0UL, SimColumns.Maps(jpsw)[0].TablesHash(lake.Terrains.Kind(MessyTerrains.Walk)));
    }

    [Fact]
    public void A_tolerant_load_onto_a_smaller_map_moves_each_unit_off_it_to_the_nearest_tile_it_crosses_and_says_so()
    {
        // Seed 1's units, walking, near the centre of a grass map of 64 tiles a test gives, no save holding it; loaded
        // across a data edit onto one of 16 the test gives: every one off it.
        using var played = MovementTests.New(map: MovementTests.Grid(64));
        MovementTests.Send(played, MovementTests.Ids(played), 0);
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
                    loaded => small = MessySystems.Add(loaded, MovementTests.Grid(16)),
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
                    Assert.Equal((to!.Value, MovementSystem.Standing(to.Value)), (after[i].At, after[i].Walk));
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
        using var probe = MovementTests.New(seed: MovementTests.EastSeed, map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        var dirt = (X: (start.X / 1000) + 3, Y: start.Y / 1000);
        string Ground(int x, int y) => (x, y) == dirt ? "dirt" : "grass";
        using var played = MovementTests.New(seed: MovementTests.EastSeed, map: MovementTests.Map(64, Ground));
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
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 }, buildable: true }",
                    "dirt:  { look: { name: Dirt },  cost: {}, buildable: true }"
                );
                var map = MovementTests.Map(64, Ground, MessyTerrains.Of(edited));
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, map), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded).Units();

                // To the nearest grass by the point (decision 416's note, #108): the tile east, (x + 1, y), 300 off,
                // where the one above is 401; the point's nearest there. One unit, said once.
                var to = new Position((dirt.X * 1000) + 1000, onDirt.Y);
                Assert.Equal((to, MovementSystem.Standing(to)), (after[0].At, after[0].Walk));
                Assert.Contains(WalkersMoved with { Count = 1 }, load.Report);
                Assert.Equal(before[1..], after[1..]);
            }
        );
    }

    [Fact]
    public void A_tolerant_load_moves_a_unit_and_a_goal_a_shape_now_covers_where_an_order_onto_them_goes()
    {
        // Decision 464: saved on grass where nothing stands, unit 1 standing off its tile's centre and unit 0 walking to
        // a point off another's; loaded across a data edit onto the same grass with a tree beside each point, its
        // diamond covering the point and not the centre of its sub-tile. Each is moved where an order onto it goes, that
        // centre, from which no straight line comes to it (decision 460's note): unit 1 among the moved, unit 0 arriving
        // on its goal so moved. Before, unit 1 stood inside the trunk and unit 0 asked its way on there for good.
        using var played = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(played);
        var units = look.Units();
        var off = new Position(units[1].At.X + 130, units[1].At.Y);
        var goal = new Position(units[0].At.X + 8_130, units[0].At.Y);
        played.Send(0, new MoveUnit(units[1].Id, off));
        played.Send(0, new MoveUnit(units[0].Id, goal));
        MovementTests.Steps(played, MovementTests.Delay + 10);
        Assert.Equal(off, look.Units()[1].At);
        Assert.NotEqual(goal, look.Units()[0].At); // still on its way

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(
                    folder,
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 }, buildable: true }",
                    "dirt:  { look: { name: Dirt },  cost: { walk: 3 }, buildable: true }"
                );
                var bare = MovementTests.Map(64, static (_, _) => "grass", MessyTerrains.Of(edited));
                var map = FootprintTests.With(
                    bare,
                    new PlacedObject(new Position(off.X - 110, off.Y), 0),
                    new PlacedObject(new Position(goal.X - 110, goal.Y), 0)
                );
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, map), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);
                // Each point's sub-tile, 200 milli-tiles a side, and its centre.
                static Position CentreOf(Position point) =>
                    new((point.X / 200 * 200) + 100, (point.Y / 200 * 200) + 100);

                Assert.Equal(
                    (CentreOf(off), MovementSystem.Standing(CentreOf(off))),
                    (after.Units()[1].At, after.Units()[1].Walk)
                );
                Assert.Equal(CentreOf(goal), after.Units()[0].Walk.Goal);
                Assert.Contains(WalkersMoved with { Count = 1 }, load.Report);
                MovementTests.Steps(loaded, 300);
                Assert.Equal(
                    (CentreOf(goal), MovementSystem.Standing(CentreOf(goal))),
                    (after.Units()[0].At, after.Units()[0].Walk)
                );
            }
        );
    }

    [Fact]
    public void A_tolerant_load_leaves_a_walker_mid_step_beside_a_shape_on_its_way()
    {
        // Decision 464 moves a unit inside a shape, not one on a step a shape is merely near: unit 0 walks down its
        // tile 320 milli-tiles in, west of a slab between it and the tile's centre, and is saved mid-step there, cut
        // off from that centre but in no shape; loaded across a data edit onto the same map, it walks on and arrives.
        var walls = new MessyObjects(
            5,
            [
                (
                    "slab",
                    new([
                        [
                            [(-10, -80), (10, -80), (10, 80), (-10, 80)],
                        ],
                    ])
                ),
            ]
        );
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        var (left, top) = (start.X / 1000 * 1000, start.Y / 1000 * 1000);
        var placed = new PlacedObject(new Position(left + 340, top + 500), 0);
        MessyMap Slab(MessyTerrains terrains)
        {
            var bare = MovementTests.Map(64, static (_, _) => "grass", terrains);
            return new MessyMap(bare.Terrains, bare.Size, bare.Tiles.ToArray(), walls, [placed]);
        }
        using var played = MovementTests.New(map: Slab(MovementTests.Terrains));
        var look = MovementTests.Look.On(played);
        var unit = look.Units()[0].Id;
        var (north, south) = (new Position(left + 320, top + 100), new Position(left + 320, top + 900));
        played.Send(0, new MoveUnit(unit, north));
        MovementTests.Steps(played, 60);
        Assert.Equal(north, look.Units()[0].At);
        played.Send(0, new MoveUnit(unit, south));
        for (var tick = 0; tick < 100 && look.Units()[0].At.Y < top + 440; tick++)
            played.Step();
        var (_, at, walk) = look.Units()[0];
        Assert.InRange(at.Y, top + 440, top + 560); // the slab between it and the tile's centre
        Assert.NotEqual(0, walk.Left);

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(
                    folder,
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 }, buildable: true }",
                    "dirt:  { look: { name: Dirt },  cost: { walk: 3 }, buildable: true }"
                );
                var load = Sim.Load(
                    path,
                    edited,
                    SaveCheck.Tolerant,
                    loaded => MessySystems.Add(loaded, Slab(MessyTerrains.Of(edited))),
                    1
                );
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);

                Assert.Equal((at, walk), (after.Units()[0].At, after.Units()[0].Walk));
                Assert.DoesNotContain(load.Report, static note => (note with { Count = 0 }) == WalkersMoved);
                MovementTests.Steps(loaded, 40);
                Assert.Equal((south, MovementSystem.Standing(south)), (after.Units()[0].At, after.Units()[0].Walk));
            }
        );
    }

    [Fact]
    public void A_tolerant_load_moves_a_walker_a_shape_shuts_in_on_its_step_to_its_cells_centre()
    {
        // Decision 464 for a walker whose step a shape now cuts: unit 0, walking down its tile on grass where nothing
        // stands, is saved mid-step, and loaded across a data edit onto the grass with a pen round where it is. Its step
        // crosses the pen's walls, so it isn't one it goes on with: it's moved as a unit standing there would be, to its
        // tile's centre, among the moved, its goal let go. Before, it stood in the pen for good.
        using var played = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(played);
        var (unit, start, _) = look.Units()[0];
        var (left, top) = (start.X / 1000 * 1000, start.Y / 1000 * 1000);
        var (north, south) = (new Position(left + 320, top + 100), new Position(left + 320, top + 900));
        played.Send(0, new MoveUnit(unit, north));
        MovementTests.Steps(played, 60);
        played.Send(0, new MoveUnit(unit, south));
        for (var tick = 0; tick < 100 && look.Units()[0].At.Y < top + 440; tick++)
            played.Step();
        var at = look.Units()[0].At;
        Assert.NotEqual(0, look.Units()[0].Walk.Left);
        Assert.InRange(at.Y, top + 440, top + 580); // its sub-tile's centre, (300, 500) in, inside the pen's hole

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(
                    folder,
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 }, buildable: true }",
                    "dirt:  { look: { name: Dirt },  cost: { walk: 3 }, buildable: true }"
                );
                Loum.Values.Shapes walls = new([
                    [
                        [(-100, -100), (100, -100), (100, 100), (-100, 100)],
                        [(-80, -80), (80, -80), (80, 80), (-80, 80)],
                    ],
                ]);
                var bare = MovementTests.Map(64, static (_, _) => "grass", MessyTerrains.Of(edited));
                var map = new MessyMap(
                    bare.Terrains,
                    bare.Size,
                    bare.Tiles.ToArray(),
                    new MessyObjects(5, [("pen", walls)]),
                    [new PlacedObject(at, 0)]
                );
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, map), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var centre = new Position(left + 500, top + 500);

                Assert.Equal(
                    (centre, MovementSystem.Standing(centre)),
                    (MovementTests.Look.On(loaded).Units()[0].At, MovementTests.Look.On(loaded).Units()[0].Walk)
                );
                Assert.Contains(WalkersMoved with { Count = 1 }, load.Report);
            }
        );
    }

    [Fact]
    public void At_eight_a_tolerant_load_moves_a_unit_inside_a_shape_to_a_place_the_routes_reach()
    {
        // Decisions 464 and 466: the first unit, on grass where nothing stands, sent to (40_030, 32_050) and saved;
        // loaded across a data edit onto the grass with decision 466's rectangle at eight a side at the corner of tile
        // (40, 32) (FootprintTests.Edged), it stands inside it, on that tile's first sub-tile, which the routes close
        // by its floored centre on the rectangle's edge. It's moved to the nearest open sub-tile's nearest point, the
        // one east, which the routes reach. Before, the mask left that sub-tile open, and the unit was moved to its
        // centre, (40_062, 32_062), which they close: it stood there for good.
        using var played = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(played);
        var inside = new Position(40_030, 32_050);
        played.Send(0, new MoveUnit(look.Units()[0].Id, inside));
        MovementTests.Steps(played, 200);
        Assert.Equal(inside, look.Units()[0].At);

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(
                    folder,
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 }, buildable: true }",
                    "dirt:  { look: { name: Dirt },  cost: { walk: 3 }, buildable: true }"
                );
                var bare = MovementTests.Map(64, static (_, _) => "grass", MessyTerrains.Of(edited));
                var map = new MessyMap(
                    bare.Terrains,
                    bare.Size,
                    bare.Tiles.ToArray(),
                    FootprintTests.Edged,
                    FootprintTests.EdgedPlaced
                );
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, map), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded).Units();
                var walk = map.Terrains.Kind(MessyTerrains.Walk);

                var moved = new Position(40_125, 32_050);
                Assert.Equal((moved, MovementSystem.Standing(moved)), (after[0].At, after[0].Walk));
                Assert.Contains(WalkersMoved with { Count = 1 }, load.Report);
                Assert.True(
                    SimColumns.Maps(loaded)[0].Reaches(walk, new MapPoint(moved.X, moved.Y), new MapPoint(500, 500))
                );
            }
        );
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_tolerant_load_that_closes_a_walkers_goal_tile_moves_the_goal_where_an_order_goes_and_it_arrives(
        Search search
    )
    {
        // Decision 467: grass but one tile of dirt six tiles east of the first unit, which is sent to its centre and
        // saved on its way; loaded across a data edit that makes dirt a terrain nothing crosses. Whatever closed it,
        // a terrain here, under either search, its goal goes where an order onto it would (decision 440): the nearest
        // point of the tile nearest it, east and south both 500 off, the lower row first, so the east tile's west
        // edge. The goal's move counts no unit moved. It walks round the dirt to it, never onto it.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        var dirt = (X: (start.X / 1000) + 6, Y: start.Y / 1000);
        string Ground(int x, int y) => (x, y) == dirt ? "dirt" : "grass";
        using var played = MovementTests.New(map: MovementTests.Map(64, Ground), search: search);
        var look = MovementTests.Look.On(played);
        var goal = MessyMap.Centre(dirt.X, dirt.Y);
        played.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        MovementTests.Steps(played, MovementTests.Delay + 10);
        Assert.Equal(goal, look.Units()[0].Walk.Goal);
        Assert.NotEqual(goal, look.Units()[0].At); // still on its way

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(
                    folder,
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 }, buildable: true }",
                    "dirt:  { look: { name: Dirt },  cost: {}, buildable: true }"
                );
                var map = MovementTests.Map(64, Ground, MessyTerrains.Of(edited));
                var walk = map.Terrains.Kind(MessyTerrains.Walk);
                var load = Sim.Load(
                    path,
                    edited,
                    SaveCheck.Tolerant,
                    loaded => MessySystems.Add(loaded, map, search: search),
                    1
                );
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);
                var moved = new Position((dirt.X + 1) * 1000, goal.Y);

                Assert.Equal(moved, after.Units()[0].Walk.Goal);
                Assert.DoesNotContain(load.Report, static n => n.Change == LoadChange.Repaired);
                for (var tick = 0; tick < 300 && after.Units()[0].At != moved; tick++)
                {
                    loaded.Step();
                    var at = after.Units()[0].At;
                    Assert.True(map.Cost(walk, at.X / 1000, at.Y / 1000) != 0, $"On the dirt at {at}.");
                }
                Assert.Equal((moved, MovementSystem.Standing(moved)), (after.Units()[0].At, after.Units()[0].Walk));
                Assert.Empty(after.Rejected);
            }
        );
    }

    [Fact]
    public void A_tolerant_load_reroutes_a_walker_whose_way_an_edit_closed_and_never_walks_it_onto_that()
    {
        // Grass, and dirt three tiles wide and nine high across unit 1's way east, 3 tiles on: sent 8 tiles east, its
        // route crosses it, cheaper than going round, one line. Saved after 18 ticks, on grass, its stretch ending on
        // the dirt's edge, and loaded with dirt made a terrain nothing crosses: that end is on the closed tile, so the
        // stretch is let go and it asks its way again from where it stands, goes round to its goal, stands on no
        // dirt, and is moved by no repair.
        using var probe = MovementTests.New(seed: MovementTests.EastSeed, map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        int sx = start.X / 1000,
            sy = start.Y / 1000;
        string Ground(int x, int y) => x >= sx + 3 && x <= sx + 5 && Math.Abs(y - sy) <= 4 ? "dirt" : "grass";
        using var played = MovementTests.New(seed: MovementTests.EastSeed, map: MovementTests.Map(64, Ground));
        var look = MovementTests.Look.On(played);
        var goal = start with { X = start.X + 8_000 };
        played.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        MovementTests.Steps(played, MovementTests.Delay + 18);
        var (_, saved, walking) = look.Units()[0];
        Assert.Equal((sx + 2, start.Y), (saved.X / 1000, saved.Y)); // on grass, along its row
        Assert.Equal(start with { X = start.X + 2_500 }, walking.StepEnd); // the stretch ends on the dirt's edge

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(
                    folder,
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 }, buildable: true }",
                    "dirt:  { look: { name: Dirt },  cost: {}, buildable: true }"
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
                Assert.Equal(MovementSystem.Standing(goal), after.Units()[0].Walk);
                Assert.Empty(after.Rejected);
            }
        );
    }

    [Fact]
    public void A_tolerant_load_mid_step_that_changes_nothing_on_the_way_keeps_the_steps_effort()
    {
        // As above, all dirt, saved 21 ticks into a walk of 80, and loaded across an edit of a terrain's look: the
        // walker asks its way again, gets the same line, keeps its stretch's 1,500 left, and arrives on the 80th tick.
        var map = MovementTests.Map(64, static (_, _) => "dirt");
        using var played = MovementTests.New(map: map);
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        var goal = origin with { X = origin.X + 5_000 };
        played.Send(0, new MoveUnit(unit, goal));
        MovementTests.Steps(played, MovementTests.Delay + 21);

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

    // A sim on open grass saved by `played` with a search in flight, loaded across an edit of a terrain's look, a
    // load that asks every walker's way again (the repair): the ticks the loaded sim and the one never saved take
    // until unit 1 stands still, and where. Both walk as the game does, their turns cut and wrapped.
    private static ((int Ticks, Position At) Loaded, (int Ticks, Position At) Played) AcrossAnEdit(
        Sim played,
        Func<int, int, string>? ground = null
    )
    {
        ((int, Position), (int, Position)) both = default;
        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(folder, "{ look: { name: Dirt },", "{ look: { name: Mud },");
                ground ??= static (_, _) => "grass";
                var map = MovementTests.Map(64, ground);
                var same = MovementTests.Map(64, ground, MessyTerrains.Of(edited));
                Assert.True(map.Tiles.SequenceEqual(same.Tiles));
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, same), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);
                Assert.Equal(MovementTests.Look.On(played).Units(), after.Units()); // the repair changed nothing
                both = (UntilStill(loaded, after), UntilStill(played, MovementTests.Look.On(played)));
            }
        );
        return both;
    }

    [Fact]
    public void A_tolerant_load_with_a_unit_waiting_for_its_first_waypoint_gives_it_on_the_tick_it_was_due()
    {
        // Ordered on tick 1 and saved there: standing, its way asked, due on tick 1 + Delay. The repair leaves what
        // it asked as it is, and the answer comes on its tick, of the map the load has.
        using var played = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        var goal = new Position(origin.X + 6_000, origin.Y + 2_000);
        played.Send(0, new MoveUnit(unit, goal));
        played.Step();
        Assert.Equal(
            MovementSystem.Standing(origin) with
            {
                Goal = goal,
                Due = 1 + MovementTests.Delay,
            },
            look.Units()[0].Walk
        );

        var (loaded, never) = AcrossAnEdit(played);

        Assert.Equal(never, loaded);
        Assert.Equal(goal, loaded.At);
        // The delay left of its wait, then the line, 6,325 milli-tiles at 4, 25,298 effort: 51 ticks.
        Assert.Equal(MovementTests.Delay - 1 + 51, loaded.Ticks);
    }

    [Fact]
    public void A_tolerant_load_with_an_order_in_flight_mid_step_walks_the_step_out_and_takes_its_answer_on_its_tick()
    {
        // Walking east, then ordered south 3 ticks into its first stretch and saved the tick the order ran, which
        // landed it on the stretch's end and the next's start: on the stretch to the point it asked from, the answer
        // still to come. The repair asks nothing again for it: nothing of its way is older than that answer.
        using var played = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        played.Send(0, new MoveUnit(unit, origin with { X = origin.X + 6_000 }));
        MovementTests.Steps(played, MovementTests.Delay + 3);
        var south = origin with { Y = origin.Y + 4_000 };
        played.Send(0, new MoveUnit(unit, south));
        played.Step();
        var walk = look.Units()[0].Walk;
        var end = origin with { X = origin.X + 1_500 };
        Assert.Equal(
            (end, end, south, played.Tick + MovementTests.Delay, 4_000),
            (walk.StepEnd, walk.Next, walk.Goal, walk.Due, walk.Left)
        );

        var (loaded, never) = AcrossAnEdit(played);

        Assert.Equal(never, loaded);
        Assert.Equal(south, loaded.At);
    }

    [Fact]
    public void A_tolerant_load_with_the_way_on_asked_as_a_walker_nears_its_waypoint_keeps_the_tick_it_arrives_on()
    {
        // Sent 1 tile down then 2 across round a rock, its turn wrapped round the rock's corner (decision 470): saved
        // on its first leg, the way on asked a tick or so before it gets to where it asked from, due the tick it gets
        // there. The repair keeps the way it holds, which still holds (decision 475), and what it asked from its last
        // point is asked again on its tick: no tick lost at the turn.
        using var probe = MovementTests.New(seed: MovementTests.EastSeed, map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        var rock = ((start.X / 1000) + 1, start.Y / 1000);
        string Ground(int x, int y) => (x, y) == rock ? "rock" : "grass";
        using var played = MovementTests.New(seed: MovementTests.EastSeed, map: MovementTests.Map(64, Ground));
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        Assert.Equal(start, origin);
        var goal = new Position(origin.X + 2_000, origin.Y + 1_000);
        played.Send(0, new MoveUnit(unit, goal));
        MovementTests.Steps(played, MovementTests.Delay);
        for (var tick = 0; tick < 50 && look.Units()[0].Walk is not { Left: > 0, Due: > 0 }; tick++)
            played.Step();
        var walk = look.Units()[0].Walk;
        Assert.True(walk.Left > 0 && walk.Due > played.Tick, $"{walk} at tick {played.Tick}");
        Assert.NotEqual(goal, walk.Next);

        var (loaded, never) = AcrossAnEdit(played, Ground);

        Assert.Equal(never, loaded);
        Assert.Equal(goal, loaded.At);
    }

    [Fact]
    public void A_tolerant_load_that_makes_the_way_to_a_waypoint_dearer_asks_the_way_on_again_in_time()
    {
        // A runner, 12,000 effort a tick, through the zigzag's walls: its first leg, pulled to a tile above the
        // first wall, past its end, is 7 tiles, and it asks the way on from there a tick in, within 2 ticks of it,
        // with 4 tiles still to go. Saved then, and loaded with grass made to cost 3: the repair asks its waypoint again,
        // the same, the wall letting no line past it, and what's left to it is now 3 ticks' worth, more than the
        // ticks left to the answer, which would come before the unit is there and be lost. The load lets that ask go
        // and the unit asks again in time, so it takes the way on the tick it reaches the turn, waiting on no tick.
        // The turns sharp and unwrapped, so the walk the repair keeps is the one saved: it pulls afresh, letting a cut go
        // (decision 469) and a wrap's bend (decision 470).
        var load = MovementTests.LoadText(Runner);
        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        var factions = new HashSet<Id<FactionEntry>> { data.Find<FactionEntry>("band") };
        var terrains = MessyTerrains.Of(data);
        Position start;
        using (var probe = new Sim(1, data, MessyStart.Of(data, factions), 1))
        {
            MessySystems.Add(probe, MovementTests.Map(64, static (_, _) => "grass", terrains));
            start = MovementTests.Look.On(probe).Units()[0].At;
        }
        string Ground(int x, int y) => MovementTests.ZigzagWall(start, x, y) ? "rock" : "grass";
        using var played = new Sim(1, data, MessyStart.Of(data, factions), 1);
        MessySystems.Add(played, MovementTests.Map(64, Ground, terrains), cuts: TurnCuts.None, wraps: false);
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        Assert.Equal(start, origin);
        played.Send(0, new MoveUnit(unit, origin with { Y = origin.Y + 10_000 }));
        Walk walking = default;
        for (var tick = 1; tick <= 200 && !Ahead(walking, played.Tick); tick++)
        {
            played.Step();
            walking = look.Units()[0].Walk;
        }
        Assert.True(Ahead(walking, played.Tick), $"{walking} at {played.Tick}");
        var turn = walking.Next;
        Assert.True(turn != origin && turn.Y / 1000 == (start.Y / 1000) + 1, $"turn {turn}"); // above the first wall
        static bool Ahead(Walk walk, long tick) => walk.Left > 0 && walk.Due > tick && walk.StepEnd != walk.Next;

        var dearer = MovementTests.LoadText(
            Runner.Replace("grass: { cost: { walk: 1 } }", "grass: { cost: { walk: 3 } }", StringComparison.Ordinal)
        );
        var edited = dearer.Data ?? throw new InvalidOperationException(string.Join("\n", dearer.Diagnostics));
        Saved(
            played,
            (path, _) =>
            {
                var map = MovementTests.Map(64, Ground, MessyTerrains.Of(edited));
                var loaded = Sim.Load(
                    path,
                    edited,
                    SaveCheck.Tolerant,
                    l => MessySystems.Add(l, map, cuts: TurnCuts.None, wraps: false),
                    1
                );
                using var sim = loaded.Sim ?? throw new InvalidOperationException($"Refused: {loaded.Refusal}");
                var after = MovementTests.Look.On(sim);
                var kept = after.Units()[0].Walk;
                Assert.Equal(
                    (walking.Next, walking.StepEnd, walking.Left, walking.Due),
                    (kept.Next, kept.StepEnd, kept.Left, kept.Due)
                );
                // What's left to the turn at these costs, the stretch it's on kept at its effort: the tick it gets
                // there, at 12,000 a tick, on which it takes the way on, waiting there on no tick.
                var left = kept.Left + MovementTests.Line(map, kept.StepEnd, turn);
                Assert.True(left > 24_000, $"{left} left: within the delay already");
                sim.Step();
                Assert.Equal(0L, after.Units()[0].Walk.Due); // let go: out of reach by its tick at these costs
                var ticks = 1;
                while (after.Units()[0].Walk.Next == turn && ticks < 200)
                {
                    sim.Step();
                    ticks++;
                    var (_, at, walk) = after.Units()[0];
                    Assert.False(
                        walk.Left == 0 && at == turn && walk.Next == turn,
                        $"waiting on the turn at tick {ticks}"
                    );
                }
                Assert.Equal((left + 11_999) / 12_000, ticks); // the way on taken the tick it got there
            }
        );
    }

    private static string LakeOrGrass(int x, int y) => x is 37 or 38 && y is >= 20 and < 44 ? "water" : "grass";

    // Messy's terrains and one unit, a runner at 60 tiles a second: 3,000 milli-tiles a tick, 12,000 effort.
    private const string Runner = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 64, sub_tiles: 5 }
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
    public void A_tolerant_load_past_a_tile_boundary_on_a_step_onto_dirt_keeps_the_tick_it_arrives_on()
    {
        // Grass up to the start's column and two more, dirt from there; sent 6 tiles along the row, 38,000 effort, 76
        // ticks. Saved after 23, on the first stretch of dirt, 6,500 of its 8,000 left; loaded across an edit of a
        // terrain's look. The walker walks that stretch out at its effort and asks from its end, so it arrives on the
        // tick the sim never saved does.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var column = MovementTests.Look.On(probe).Units()[0].At.X / 1000;
        string Ground(int x, int y) => x < column + 3 ? "grass" : "dirt";
        using var played = MovementTests.New(map: MovementTests.Map(64, Ground));
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        var goal = origin with { X = origin.X + 6_000 };
        played.Send(0, new MoveUnit(unit, goal));
        MovementTests.Steps(played, MovementTests.Delay + 23);
        var (_, saved, walking) = look.Units()[0];
        Assert.Equal((6_500, 8_000, column + 3), (walking.Left, walking.Effort, saved.X / 1000));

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
        // the search, beats going round, 4,000: the line through the corner, its first stretch to the corner. Saved 5
        // ticks into it, and loaded with dirt made a terrain nothing crosses: the corner is the closed tile's, so
        // the unit doesn't walk the stretch out. It sets off from where it stands toward the tile north, the way
        // round, the line to the goal refused for that corner.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        int sx = start.X / 1000,
            sy = start.Y / 1000;
        string Ground(int x, int y) => (x, y) == (sx + 1, sy) ? "dirt" : "grass";
        using var played = MovementTests.New(map: MovementTests.Map(64, Ground));
        var look = MovementTests.Look.On(played);
        var goal = new Position(start.X + 1_000, start.Y - 1_000);
        played.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        MovementTests.Steps(played, MovementTests.Delay + 5);
        var (_, saved, walking) = look.Units()[0];
        Assert.Equal((new Position(start.X + 500, start.Y - 500), 2_828 - 2_500), (walking.StepEnd, walking.Left));

        Saved(
            played,
            (path, folder) =>
            {
                var edited = Edited(
                    folder,
                    "dirt:  { look: { name: Dirt },  cost: { walk: 2 }, buildable: true }",
                    "dirt:  { look: { name: Dirt },  cost: {}, buildable: true }"
                );
                var map = MovementTests.Map(64, Ground, MessyTerrains.Of(edited));
                var walk = map.Terrains.Kind(MessyTerrains.Walk);
                var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, map), 1);
                using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
                var after = MovementTests.Look.On(loaded);

                var (_, at, step) = after.Units()[0];
                Assert.Equal((saved, saved, MessyMap.Centre(sx, sy - 1)), (at, step.StepStart, step.Next));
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
        using var played = OnItsFirstLeg(out _, out _, out _, Search.Jpsw);
        var before = MovementTests.Look.On(played).Units();
        var at = before[0].At;
        var rocky = MovementTests.Grid(64, (x, y) => (x, y) == (at.X / 1000, at.Y / 1000));

        using var loaded = LoadedOn(played, GameDataFileTests.Points, rocky);

        Assert.Equal(before, MovementTests.Look.On(loaded).Units());
        Assert.Equal(0, rocky.Cost(rocky.Terrains.Kind(MessyTerrains.Walk), at.X / 1000, at.Y / 1000));
    }

    [Fact]
    public void A_strict_load_leaves_a_walkers_goal_on_a_tile_its_kind_cant_cross_as_the_save_holds_it()
    {
        // Decision 467: a strict load runs no repair, as no load of the same build and data does, strict or tolerant.
        // The first unit sent across the grass, saved on its way, and loaded strictly onto a map a test gives with rock
        // on its goal's tile: its goal is left where the save holds it, and so is every unit.
        using var played = MovementTests.New(map: MovementTests.Grid(64), search: Search.Jpsw);
        var look = MovementTests.Look.On(played);
        var start = look.Units()[0].At;
        var goal = new Position(start.X + 6_000, start.Y);
        played.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        MovementTests.Steps(played, MovementTests.Delay + 10);
        var before = look.Units();
        Assert.Equal(goal, before[0].Walk.Goal);
        var rocky = MovementTests.Grid(64, (x, y) => (x, y) == (goal.X / 1000, goal.Y / 1000));

        using var loaded = LoadedOn(played, GameDataFileTests.Points, rocky);

        Assert.Equal(before, MovementTests.Look.On(loaded).Units());
        Assert.Equal(0, rocky.Cost(rocky.Terrains.Kind(MessyTerrains.Walk), goal.X / 1000, goal.Y / 1000));
    }

    [Fact]
    public void An_order_to_a_unit_whose_step_leads_onto_a_tile_its_kind_cant_cross_sets_off_from_where_it_stands()
    {
        // Loaded strictly onto a map a test gives with rock on the tile the unit's stretch ends on: its stretch isn't
        // walked out, as one mid-way is for an order, since it would end on the rock. It sets off from where it
        // stands. Saved 3 ticks into that stretch: the order is looked at once its tick is walked, a fourth, which
        // leaves it short of the rock's tile still.
        using var played = MovementTests.New(map: MovementTests.Grid(64), search: Search.Jpsw);
        var origin = MovementTests.Look.On(played).Units()[0].At;
        played.Send(
            0,
            new MoveUnit(MovementTests.Look.On(played).Units()[0].Id, new Position(origin.X + 10_000, origin.Y + 3_000))
        );
        MovementTests.Steps(played, MovementTests.Delay + 3);
        var end = MovementTests.Look.On(played).Units()[0].Walk.StepEnd;
        Assert.Equal(new Position(origin.X + 500, origin.Y + 150), end); // the line's first stretch, to its tile's edge
        var rocky = MovementTests.Grid(64, (x, y) => (x, y) == (end.X / 1000, end.Y / 1000));
        var walk = rocky.Terrains.Kind(MessyTerrains.Walk);
        using var loaded = LoadedOn(played, GameDataFileTests.Points, rocky);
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
                Assert.Equal(MovementSystem.Standing(walker.At), walker.Walk);
                loaded.Send(0, new MoveUnit(units[0].Id, new Position(3_500, 3_500)));
                loaded.Send(0, new MoveUnit(units[1].Id, new Position(3_500, 3_500)));
                loaded.Step();
                var refused = Assert.Single(after.Rejected);
                Assert.Equal((int)MoveRefusal.NoWalkableTile, refused.Reason);
                // Its sequence number counts on from the save's two (#108): the loaded run's first is 3.
                Assert.Equal(walker.Id, units[(int)refused.Sequence - 3].Id);
            }
        );
    }
}
