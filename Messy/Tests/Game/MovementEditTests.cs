using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Game.Systems;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// The map edited in play (decision 432): <see cref="SetTerrain"/> changes the map's tiles and its routes together,
/// first in its tick; a walker keeps its step, stands where its way is cut and asks on from there, round the edit
/// or, sealed off, for good; an order no route answers any more is refused the tick it runs (decision 425); and the
/// sim is the same whatever its threads and whoever searched, the edit taking its turn among the searches.
/// </summary>
public sealed class MovementEditTests
{
    private const int Delay = MovementTests.Delay;

    // The real data with its units as points (#213), as MovementTests', under either search.
    private static GameData Data => GameDataFileTests.Points;

    private static SetTerrain Rock(int x, int y, int width, int height) =>
        SetTerrain.Of(Data, Terrains.Rock, x, y, width, height);

    private static SetTerrain Grass(int x, int y, int width, int height) =>
        SetTerrain.Of(Data, Terrains.Grass, x, y, width, height);

    // Unit 1's walk: its id, where it stands and its tile.
    private static (SimId Unit, Position At, int X, int Y) First(MovementTests.Look look)
    {
        var (unit, at, _) = look.Units()[0];
        return (unit, at, at.X / 1000, at.Y / 1000);
    }

    // The tick unit 1 stands on its goal, from now: -1 when it doesn't within 2,000 ticks. Each tick, it stands on
    // no tile its kind can't cross.
    private static int UntilThere(Sim sim, MovementTests.Look look, MessyMap map, Position goal)
    {
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);
        for (var tick = 1; tick <= 2_000; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            Assert.True(map.Cost(byFoot, at) != 0, $"On a closed point at {at}, tick {sim.Tick}.");
            if (at == goal && walk.Left == 0)
                return tick;
        }
        return -1;
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_SetTerrain_changes_the_maps_tiles_what_they_cost_and_what_a_unit_reaches(Search search)
    {
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64), search: search);
        var look = MovementTests.Look.On(sim);
        var (unit, origin, x, y) = First(look);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);
        var rock = map.Terrains.Place(Terrains.Rock);
        Assert.Equal((0L, 1), (map.Edits, map.Cost(byFoot, x + 3, y)));

        // A box of rock round the three tiles east of it: the middle one is cut off.
        sim.Send(0, Rock(x + 2, y - 1, 3, 3));
        sim.Send(0, Grass(x + 3, y, 1, 1));
        sim.Step();

        Assert.Equal(2L, map.Edits);
        for (var tile = 0; tile < 9; tile++)
        {
            var (tx, ty) = (x + 2 + (tile % 3), y - 1 + (tile / 3));
            var open = (tx, ty) == (x + 3, y);
            Assert.Equal(open ? map.Terrains.Place(Terrains.Grass) : rock, map.At(tx, ty));
            Assert.Equal(open ? 1 : 0, map.Cost(byFoot, tx, ty));
        }
        Assert.Equal(map.Terrains.Place(Terrains.Grass), map.At(x + 1, y)); // and no tile beside the rectangle
        Assert.Equal((2L, 0L), SimColumns.MapEdits(sim));
        Assert.Empty(look.Rejected);

        // An order into the box is refused the tick it runs, no route leading there (decision 425): the unit stays.
        sim.Send(0, new MoveUnit(unit, MessyMap.Centre(x + 3, y)));
        sim.Step();
        Assert.Equal([new CommandRejected(0, 3, (int)MoveRefusal.Unreachable)], look.Rejected);
        Assert.Equal((origin, MovementSystem.Standing(origin)), (look.Units()[0].At, look.Units()[0].Walk));
    }

    [Fact]
    public void A_rectangle_off_the_map_or_a_terrain_that_is_none_of_the_datas_is_rejected_and_changes_nothing()
    {
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(sim);
        var before = map.Tiles.ToArray();
        var rock = Data.Id(Terrains.Rock).AsRef;

        sim.Send(0, new SetTerrain(-1, 0, 2, 2, rock));
        sim.Send(0, new SetTerrain(0, -1, 2, 2, rock));
        sim.Send(0, new SetTerrain(0, 0, 0, 2, rock));
        sim.Send(0, new SetTerrain(0, 0, 2, 0, rock));
        sim.Send(0, new SetTerrain(63, 0, 2, 1, rock));
        sim.Send(0, new SetTerrain(0, 63, 1, 2, rock));
        sim.Send(0, new SetTerrain(0, 0, int.MaxValue, int.MaxValue, rock));
        sim.Send(0, new SetTerrain(0, 0, 2, 2, default)); // it points at nothing
        sim.Send(0, new SetTerrain(63, 63, 1, 1, Data.Id(Terrains.Grass).AsRef)); // whole on the map: no refusal
        sim.Step();

        Assert.Equal(
            [
                .. ValueEnumerable
                    .Range(1, 8)
                    .Select(static sequence => new CommandRejected(
                        0,
                        sequence,
                        (int)(sequence == 8 ? TerrainRefusal.NoSuchTerrain : TerrainRefusal.OffMap)
                    )),
            ],
            look.Rejected
        );
        Assert.Equal(before, map.Tiles.ToArray());
        // The terrain the tiles have already is no edit: the last command's, grass on grass.
        Assert.Equal((0L, (0L, 0L)), (map.Edits, SimColumns.MapEdits(sim)));
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_wall_sealing_a_units_way_stops_it_before_the_wall_and_an_order_across_is_refused_until_it_opens(
        Search search
    )
    {
        // A wall of rock six tiles east of unit 1, top to bottom but for a gap of three tiles on its row: the one way
        // across. Sent through the gap, it walks; the gap is walled while it's on its way. It walks on to the end of
        // the last step it can take, never onto the rock, and stands there, its goal let go: no route leaves for it
        // (Map.Reaches). An order across is refused the tick it runs (decision 425), until the gap is opened again.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var (_, _, px, py) = First(MovementTests.Look.On(probe));
        using var sim = MovementTests.New(
            out var map,
            map: MovementTests.Grid(64, (x, y) => x == px + 6 && Math.Abs(y - py) > 1),
            search: search
        );
        var look = MovementTests.Look.On(sim);
        var (unit, origin, x, y) = First(look);
        Assert.Equal((px, py), (x, y));
        var goal = MessyMap.Centre(x + 12, y);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);

        sim.Send(0, new MoveUnit(unit, goal));
        MovementTests.Steps(sim, Delay + 10);
        Assert.Equal(goal, look.Units()[0].Walk.Next); // pulled straight through the gap
        sim.Send(0, Rock(x + 6, y - 1, 1, 3));
        var stood = new Position((x + 5) * 1000, origin.Y); // the last step's end: the west edge of the tile before the wall
        for (var tick = 0; tick < 80; tick++)
        {
            sim.Step();
            var at = look.Units()[0].At;
            Assert.True(map.Cost(byFoot, at.X / 1000, at.Y / 1000) != 0, $"On the rock at {at}.");
            Assert.True(at.X <= stood.X, $"Past the wall at {at}.");
        }
        Assert.Equal((stood, MovementSystem.Standing(stood)), (look.Units()[0].At, look.Units()[0].Walk));
        Assert.Empty(look.Rejected);

        sim.Send(0, new MoveUnit(unit, goal));
        sim.Step();
        Assert.Equal([new CommandRejected(0, 3, (int)MoveRefusal.Unreachable)], look.Rejected);
        Assert.Equal((stood, MovementSystem.Standing(stood)), (look.Units()[0].At, look.Units()[0].Walk));

        // One tile of the gap opened: the same order is taken, and it arrives.
        sim.Send(0, Grass(x + 6, y, 1, 1));
        sim.Send(0, new MoveUnit(unit, goal));
        Assert.True(UntilThere(sim, look, map, goal) > 0, "It never arrived through the gap.");
        Assert.Single(look.Rejected);
        Assert.Equal(0L, SimColumns.UnaskedAnswers(sim));
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_wall_across_a_units_way_with_a_way_round_has_it_ask_on_where_it_stops_and_arrive(Search search)
    {
        // Open grass, unit 1 sent twelve tiles east; a wall of seven tiles is put across its line while it walks. It
        // walks to the end of the last step before the wall, stands there the delay, its goal kept and its way on
        // asked (decision 432), then goes round the wall's end to its goal: later than on the map left open, and
        // never on the rock.
        int open;
        using (var left = MovementTests.New(out var plain, map: MovementTests.Grid(64), search: search))
        {
            var seen = MovementTests.Look.On(left);
            var (walker, _, sx, sy) = First(seen);
            left.Send(0, new MoveUnit(walker, MessyMap.Centre(sx + 12, sy)));
            open = UntilThere(left, seen, plain, MessyMap.Centre(sx + 12, sy));
        }
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64), search: search);
        var look = MovementTests.Look.On(sim);
        var (unit, origin, x, y) = First(look);
        var goal = MessyMap.Centre(x + 12, y);
        var stood = new Position((x + 5) * 1000, origin.Y);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);

        sim.Send(0, new MoveUnit(unit, goal));
        MovementTests.Steps(sim, Delay + 10);
        sim.Send(0, Rock(x + 6, y - 3, 1, 7));
        var waited = 0;
        var arrived = -1;
        for (var tick = Delay + 11; tick <= 400 && arrived < 0; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            Assert.True(map.Cost(byFoot, at.X / 1000, at.Y / 1000) != 0, $"On the rock at {at}.");
            var waiting = MovementSystem.Standing(stood) with { Goal = goal, Due = walk.Due };
            if (at == stood && walk.Due != 0 && walk.Equals(waiting))
                waited++;
            if (at == goal && walk.Left == 0)
                arrived = tick;
        }

        Assert.Equal(Delay, waited); // the tick it stopped on and those before the answer's
        Assert.True(arrived > open + Delay, $"Arrived on tick {arrived}, {open} on the map left open.");
        Assert.Empty(look.Rejected);
        Assert.Equal(0L, SimColumns.UnaskedAnswers(sim)); // the way on it took was the one it asked
        Assert.Equal(1L, SimColumns.MapEdits(sim).Edits);
    }

    [Fact]
    public void A_way_on_asked_before_an_edit_is_asked_again_of_the_map_as_edited_and_comes_on_its_tick()
    {
        // Decision 450, amending 432: an order's way on is asked the tick it runs and comes the delay later; a wall is
        // put right in front of the unit on the tick between. The edit asks the way on again, of the map as edited,
        // due on the same tick: the answer leads round the wall, and the unit sets off on that tick, never asking
        // again from where it stands. Never onto the rock, and every answer it took one it asked.
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(sim);
        var (unit, origin, x, y) = First(look);
        var goal = MessyMap.Centre(x + 8, y);

        sim.Send(0, new MoveUnit(unit, goal));
        sim.Step(); // tick 1: the order, its way on due on tick 1 + Delay
        Assert.Equal(MovementSystem.Standing(origin) with { Goal = goal, Due = 1 + Delay }, look.Units()[0].Walk);
        sim.Send(0, Rock(x + 1, y - 2, 1, 5));
        MovementTests.Steps(sim, Delay); // the edit, then the tick its answer, asked again, is taken on

        Assert.Equal((long)(1 + Delay), sim.Tick);
        Assert.NotEqual(origin, look.Units()[0].At); // set off on the answer's tick
        Assert.NotEqual(
            MovementSystem.Standing(origin) with
            {
                Goal = goal,
                Due = 1 + (2 * Delay),
            },
            look.Units()[0].Walk
        );
        Assert.Equal(1L, SimColumns.MapEdits(sim).AskedAgain);
        var arrived = UntilThere(sim, look, map, goal);
        // Round the wall's end, three tiles up or down and back: longer than the eight tiles straight there.
        Assert.True(arrived >= 8 * 8, $"Arrived {arrived} ticks after setting off.");
        Assert.Empty(look.Rejected);
        Assert.Equal(0L, SimColumns.UnaskedAnswers(sim));
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void An_order_sent_before_an_edit_of_the_same_tick_is_answered_on_the_map_as_edited(Search search)
    {
        // Commands run in the order sent, and a tick's orders are given to their units once every command of the
        // tick ran: an order across a gap sent before the edit that walls the gap, on the same tick, finds no
        // route, as one sent after it does.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var (_, _, px, py) = First(MovementTests.Look.On(probe));
        using var sim = MovementTests.New(
            map: MovementTests.Grid(64, (x, y) => x == px + 6 && y != py),
            search: search
        );
        var look = MovementTests.Look.On(sim);
        var (unit, origin, x, y) = First(look);

        sim.Send(0, new MoveUnit(unit, MessyMap.Centre(x + 12, y)));
        sim.Send(0, Rock(x + 6, y, 1, 1));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 1, (int)MoveRefusal.Unreachable)], look.Rejected);
        Assert.Equal((origin, MovementSystem.Standing(origin)), (look.Units()[0].At, look.Units()[0].Walk));
    }

#if LOUM_NAMES
    // A sim of the real data's start on open grass, the Dev check asked for before Messy's systems are added or
    // after, or not at all.
    private static Sim Checked(bool? before, Search search = Search.Mosaic)
    {
        HashSet<Id<FactionEntry>> picks = [Data.Id(Factions.Goblin), Data.Id(Factions.Orc)];
        var sim = new Sim(1, Data, MessyStart.Of(Data, picks));
        if (before == true)
            sim.CheckMapEdits();
        MessySystems.Add(sim, MovementTests.Grid(64), search: search);
        if (before == false)
            sim.CheckMapEdits();
        return sim;
    }

    [Theory]
    [InlineData(true)] // asked for before the system that searches paths is added
    [InlineData(false)]
    public void A_sim_asked_to_check_its_maps_edits_builds_each_edited_map_anew_and_finds_them_alike(bool before)
    {
        // Decision 430's Dev check, through the sim's own doors: once a tick that edited, however many edits; an
        // edit that leaves a fresh build's tables is no mismatch. Unasked, nothing is checked; and JPSW keeps no
        // tables to check.
        using var sim = Checked(before);
        using var plain = Checked(null);
        using var jpsw = Checked(before, Search.Jpsw);
        var found = new List<MapEditMismatch>();

        foreach (var each in new[] { sim, plain, jpsw })
        {
            each.Send(0, Rock(10, 12, 3, 7));
            each.Send(0, Rock(40, 40, 1, 1));
            each.Step();
            each.Send(0, Grass(10, 12, 3, 7));
            each.Step();
            each.Step();
            each.TakeMapEditMismatches(found, wait: true);
        }

        Assert.Empty(found);
        Assert.Equal(
            (2L, 0L, 0L),
            (SimColumns.MapEditChecks(sim), SimColumns.MapEditChecks(plain), SimColumns.MapEditChecks(jpsw))
        );
        Assert.Equal(3L, SimColumns.MapEdits(sim).Edits);
    }
#endif

    [Fact]
    public void Under_the_mosaic_a_tile_under_a_footprint_keeps_its_mask_its_open_sub_tiles_following_its_terrain()
    {
        // Decisions 432, 437 and 460. A wall of rock six tiles east of unit 1, top to bottom but for one tile, on which
        // a tree stands: under the Mosaic the trunk closes its sub-tile alone, and the unit crosses beside it, never on
        // it. The whole wall's column turned to grass, the tree's tile with it: the tile keeps its mask, its trunk's
        // sub-tile closed, the routes a map's made so from the start. Turned back to rock, the tile with it: sealed,
        // and the way back refused.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var (_, _, px, py) = First(MovementTests.Look.On(probe));
        var tree = new PlacedObject(MessyMap.Centre(px + 6, py), 0);
        var walled = FootprintTests.With(MovementTests.Grid(64, (x, y) => x == px + 6 && y != py), tree);
        using var sim = MovementTests.New(out var map, map: walled, search: Search.Mosaic);
        using var open = MovementTests.New(
            map: FootprintTests.With(MovementTests.Grid(64), tree),
            search: Search.Mosaic
        );
        var look = MovementTests.Look.On(sim);
        var (unit, origin, x, y) = First(look);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);
        var goal = MessyMap.Centre(x + 12, y);
        var trunk = MessyMap.Centre(x + 6, y);
        var mask = map.Mask(x + 6, y);
        Assert.NotEqual(0UL, mask);

        sim.Send(0, new MoveUnit(unit, goal));
        Assert.True(UntilThere(sim, look, map, goal) > 0, "It never arrived through the gap, beside the trunk.");
        Assert.Empty(look.Rejected);
        Assert.Equal((1, 0), (map.Cost(byFoot, x + 6, y), map.Cost(byFoot, trunk)));

        sim.Send(0, Grass(x + 6, 0, 1, 64));
        sim.Step();
        Assert.Equal((mask, 1, 0), (map.Mask(x + 6, y), map.Cost(byFoot, x + 6, y), map.Cost(byFoot, trunk)));
        // The routes are a map's made so from the start, by their tables' hash.
        Assert.Equal(SimColumns.Maps(open)[0].TablesHash(0), SimColumns.Maps(sim)[0].TablesHash(0));

        // Back to rock, top to bottom: the tree's tile closed with it, and the way back refused.
        sim.Send(0, Rock(x + 6, 0, 1, 64));
        sim.Send(0, new MoveUnit(unit, origin));
        sim.Step();
        Assert.Equal((mask, 0), (map.Mask(x + 6, y), map.Cost(byFoot, x + 6, y)));
        Assert.Equal([new CommandRejected(0, 4, (int)MoveRefusal.Unreachable)], look.Rejected);
    }

    [Fact]
    public void Under_jpsw_a_tile_under_a_footprint_keeps_its_mask_and_stays_closed_whatever_terrain_an_edit_gives_it()
    {
        // Decisions 432, 433 and 437. A wall of rock six tiles east of unit 1, top to bottom but for one tile, on which a
        // tree stands: no way across. The whole wall's column turned to grass, the tree's tile with it: every tile
        // of it opens but that one, whose mask is the tree's still, so the routes are those of a map made so from
        // the start, and the unit crosses beside the tree, never over it. Turned back to rock, it's sealed again.
        using var probe = MovementTests.New(map: MovementTests.Grid(64));
        var (_, _, px, py) = First(MovementTests.Look.On(probe));
        var tree = new PlacedObject(MessyMap.Centre(px + 6, py), 0);
        var walled = FootprintTests.With(MovementTests.Grid(64, (x, y) => x == px + 6 && y != py), tree);
        using var sim = MovementTests.New(out var map, map: walled, search: Search.Jpsw);
        using var open = MovementTests.New(map: FootprintTests.With(MovementTests.Grid(64), tree), search: Search.Jpsw);
        var look = MovementTests.Look.On(sim);
        var (unit, origin, x, y) = First(look);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);
        var goal = MessyMap.Centre(x + 12, y);
        var mask = map.Mask(x + 6, y);
        Assert.NotEqual(0UL, mask);

        sim.Send(0, new MoveUnit(unit, goal));
        sim.Step();
        Assert.Equal([new CommandRejected(0, 1, (int)MoveRefusal.Unreachable)], look.Rejected);

        sim.Send(0, Grass(x + 6, 0, 1, 64));
        sim.Step();
        Assert.Equal((mask, 0), (map.Mask(x + 6, y), map.Cost(byFoot, x + 6, y)));
        Assert.Equal(map.Terrains.Place(Terrains.Grass), map.At(x + 6, y));
        Assert.Equal((1, 1), (map.Cost(byFoot, x + 6, y - 1), map.Cost(byFoot, x + 6, y + 1)));
        // The routes are a map's made so from the start: the Mosaic's tables by their hash, JPSW keeping none.
        Assert.Equal(SimColumns.Maps(open)[0].TablesHash(0), SimColumns.Maps(sim)[0].TablesHash(0));
        sim.Send(0, new MoveUnit(unit, goal));
        Assert.True(UntilThere(sim, look, map, goal) > 0, "It never arrived beside the tree.");
        Assert.Single(look.Rejected);

        // Back to rock, top to bottom: the tree's tile closed twice over, and the way back refused.
        sim.Send(0, Rock(x + 6, 0, 1, 64));
        sim.Send(0, new MoveUnit(unit, origin));
        sim.Step();
        Assert.Equal((mask, 0), (map.Mask(x + 6, y), map.Cost(byFoot, x + 6, y)));
        Assert.Equal(2, look.Rejected.Count);
        Assert.Equal((int)MoveRefusal.Unreachable, look.Rejected[1].Reason);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_unit_standing_on_a_tile_an_edit_closes_is_moved_to_the_nearest_place_it_crosses_and_takes_orders(
        Search search
    )
    {
        // Decision 442, on open grass: unit 1's tile turned to rock under it. On the tick the edit runs it's moved
        // by the rule an order's point is (decision 425): the nearest point of the tile nearest it, the tiles east
        // and south both 500 milli-tiles from its centre, the lower row first, so onto the east tile's west edge.
        // It stands there, and an order is taken from there: it arrives.
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64), search: search);
        var look = MovementTests.Look.On(sim);
        var (unit, origin, x, y) = First(look);
        Assert.Equal(MessyMap.Centre(x, y), origin);

        sim.Send(0, Rock(x, y, 1, 1));
        sim.Step();

        var moved = new Position((x + 1) * 1000, origin.Y);
        Assert.Equal((moved, MovementSystem.Standing(moved)), (look.Units()[0].At, look.Units()[0].Walk));
        var goal = MessyMap.Centre(x - 4, y);
        sim.Send(0, new MoveUnit(unit, goal));
        Assert.True(UntilThere(sim, look, map, goal) > 0, "It never arrived, round its old tile.");
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void A_tile_closed_and_opened_again_by_two_edits_of_one_tick_moves_no_unit()
    {
        // Decision 442 looks at the map the tick's commands leave: unit 1's tile turned to rock, then back to grass,
        // before the same tick. It stands where it stood.
        using var sim = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(sim);
        var (_, origin, x, y) = First(look);

        sim.Send(0, Rock(x, y, 1, 1));
        sim.Send(0, Grass(x, y, 1, 1));
        sim.Step();

        Assert.Equal((origin, MovementSystem.Standing(origin)), (look.Units()[0].At, look.Units()[0].Walk));
        Assert.Empty(look.Rejected);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_walker_whose_tile_an_edit_closes_is_moved_off_it_keeps_its_goal_and_still_arrives(Search search)
    {
        // Decision 442: the tile unit 1 is walking across, part-way through a step, turned to rock under it. It's
        // moved the tick the edit runs, as a load's repair moves a unit (MessyMap.Reachable), its step let go; it
        // keeps its goal and asks its way on from where it was put, the answer the delay later; then it goes round
        // the rock to its goal, never onto it.
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64), search: search);
        var look = MovementTests.Look.On(sim);
        var (unit, _, x, y) = First(look);
        var goal = MessyMap.Centre(x + 8, y);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);
        sim.Send(0, new MoveUnit(unit, goal));
        MovementTests.Steps(sim, Delay + 11);
        var (_, at, before) = look.Units()[0];
        Assert.True(before.Left > 0 && before.Left < before.Effort, "Not part-way through a step.");

        sim.Send(0, Rock(at.X / 1000, at.Y / 1000, 1, 1));
        sim.Step();

        var moved = map.Reachable(byFoot, at);
        Assert.NotNull(moved);
        Assert.NotEqual(at, moved);
        var (_, now, walk) = look.Units()[0];
        Assert.Equal(moved, now);
        Assert.Equal(MovementSystem.Standing(now) with { Goal = goal, Due = sim.Tick + Delay }, walk);
        Assert.True(UntilThere(sim, look, map, goal) > Delay, "It never arrived round the rock.");
        Assert.Empty(look.Rejected);
        Assert.Equal(0L, SimColumns.UnaskedAnswers(sim));
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_unit_whose_kind_an_edit_leaves_no_tile_to_cross_stands_where_it_is_its_orders_refused(Search search)
    {
        // Decision 442: nowhere crossable within reach, the whole map turned to rock while unit 1 walks and the
        // others stand. Each stands where it was, its walk let go; an order is refused, no tile being walkable.
        using var sim = MovementTests.New(map: MovementTests.Grid(64), search: search);
        var look = MovementTests.Look.On(sim);
        var (unit, _, x, y) = First(look);
        sim.Send(0, new MoveUnit(unit, MessyMap.Centre(x + 8, y)));
        MovementTests.Steps(sim, Delay + 11);
        var before = look.Units();
        Assert.True(before[0].Walk.Left > 0, "Unit 1 isn't walking.");

        sim.Send(0, Rock(0, 0, 64, 64));
        sim.Step();

        Assert.Equal(
            [.. before.AsValueEnumerable().Select(static u => (u.Id, u.At, MovementSystem.Standing(u.At)))],
            look.Units()
        );
        sim.Send(0, new MoveUnit(unit, MessyMap.Centre(x, y)));
        sim.Step();
        Assert.Equal([new CommandRejected(0, 3, (int)MoveRefusal.NoWalkableTile)], look.Rejected);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_walker_whose_goal_tile_an_edit_closes_walks_on_to_where_an_order_onto_it_goes(Search search)
    {
        // Decision 440 for a walk under way (#150): unit 1 sent twelve tiles east, its goal's tile turned to rock
        // while it walks. Its goal is moved that tick as an order onto the tile is (MessyMap.Reachable): the tiles
        // east and south of the goal's both 500 milli-tiles from its centre, the lower row first, so the east
        // tile's west edge. It walks on, round the rock, and arrives there, never on the rock, every answer it
        // took one it asked.
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64), search: search);
        var look = MovementTests.Look.On(sim);
        var (unit, origin, x, y) = First(look);
        var goal = MessyMap.Centre(x + 12, y);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);
        sim.Send(0, new MoveUnit(unit, goal));
        MovementTests.Steps(sim, Delay + 10);
        Assert.Equal(goal, look.Units()[0].Walk.Goal);
        Assert.True(look.Units()[0].At.X < (x + 6) * 1000, "Not on its way still."); // half way at the most

        sim.Send(0, Rock(x + 12, y, 1, 1));
        sim.Step();

        var moved = new Position((x + 13) * 1000, origin.Y);
        Assert.Equal(moved, map.Reachable(byFoot, goal));
        Assert.Equal(moved, look.Units()[0].Walk.Goal);
        Assert.True(UntilThere(sim, look, map, moved) > 0, "It never arrived where its goal was moved.");
        Assert.Empty(look.Rejected);
        Assert.Equal(0L, SimColumns.UnaskedAnswers(sim));
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_walker_whose_goal_an_edit_closes_takes_a_players_order_of_the_same_tick_instead(Search search)
    {
        // The moved goal is given as an order is, before the tick's orders: a player's order of that tick, west
        // this time, is the one the unit follows, and it arrives there.
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64), search: search);
        var look = MovementTests.Look.On(sim);
        var (unit, _, x, y) = First(look);
        sim.Send(0, new MoveUnit(unit, MessyMap.Centre(x + 12, y)));
        MovementTests.Steps(sim, Delay + 10);

        var back = MessyMap.Centre(x - 3, y);
        sim.Send(0, Rock(x + 12, y, 1, 1));
        sim.Send(0, new MoveUnit(unit, back));
        sim.Step();

        Assert.Equal(back, look.Units()[0].Walk.Goal);
        Assert.True(UntilThere(sim, look, map, back) > 0, "It never arrived where the player sent it.");
        Assert.Empty(look.Rejected);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void Units_left_on_a_map_their_kind_crossed_nowhere_go_to_the_first_tiles_an_edit_opens(Search search)
    {
        // #150, decision 442: the whole map turned to rock, every unit left standing where it was; then a patch of
        // grass. Each is moved that tick, wherever it stands, as an edit closing its tile would move it: to the
        // nearest point of the patch (MessyMap.Reachable), standing there. Then an order is taken again, and it
        // arrives. A second patch, the kind crossing tiles already, moves nobody.
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64), search: search);
        var look = MovementTests.Look.On(sim);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);
        sim.Send(0, Rock(0, 0, 64, 64));
        sim.Step();
        var stranded = look.Units();
        Assert.NotEmpty(stranded);

        sim.Send(0, Grass(10, 10, 4, 4));
        sim.Step();

        var after = look.Units();
        for (var i = 0; i < stranded.Length; i++)
        {
            var to = map.Reachable(byFoot, stranded[i].At);
            Assert.NotNull(to);
            Assert.InRange(to.Value.X, 10_000, 13_999);
            Assert.InRange(to.Value.Y, 10_000, 13_999);
            Assert.Equal((stranded[i].Id, to.Value, MovementSystem.Standing(to.Value)), after[i]);
        }
        sim.Send(0, Grass(50, 50, 2, 2));
        sim.Step();
        Assert.Equal(after, look.Units());

        var goal = MessyMap.Centre(11, 11);
        sim.Send(0, new MoveUnit(after[0].Id, goal));
        Assert.True(UntilThere(sim, look, map, goal) > 0, "It never arrived on the patch.");
        Assert.Empty(look.Rejected);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void Sims_whose_units_an_edit_moves_tick_alike_at_any_threads_and_path_workers(Search search)
    {
        // Decisions 415 and 442. Seed 1's generated map, every unit sent to a corner; on tick 15 a block of rock
        // put round each of the first three units where they then stand, and a lake of water over the map's middle:
        // the units on those tiles moved off them that tick, walkers asking on from where they're put. At 1 and 4
        // threads, with the searches on the sim's thread and on 3 path workers, each tick leaves the same sim.
        Sim Edited(int threads, int workers)
        {
            var sim = MovementTests.New(threads: threads, workers: workers, search: search);
            MovementTests.Send(sim, MovementTests.Ids(sim), 0);
            return sim;
        }
        using var one = Edited(1, workers: 0);
        using var four = Edited(4, workers: 0);
        using var oneWorkers = Edited(1, workers: 3);
        using var fourWorkers = Edited(4, workers: 3);
        Sim[] sims = [one, four, oneWorkers, fourWorkers];
        var look = MovementTests.Look.On(one);
        var moved = 0;

        for (var tick = 1; tick <= 150; tick++)
        {
            SetTerrain[] edits = [];
            if (tick == 15)
            {
                var units = look.Units();
                edits =
                [
                    .. units
                        .AsValueEnumerable()
                        .Take(3)
                        .Select(static u =>
                            Rock(Math.Max(0, (u.At.X / 1000) - 1), Math.Max(0, (u.At.Y / 1000) - 1), 3, 3)
                        ),
                    SetTerrain.Of(Data, Terrains.Water, 26, 26, 12, 12),
                ];
            }
            var before = tick == 15 ? look.Units() : [];
            foreach (var sim in sims)
            {
                foreach (var edit in edits)
                    sim.Send(0, edit);
                sim.Step();
            }
            if (tick == 15)
            {
                var after = look.Units();
                for (var i = 0; i < before.Length; i++)
                {
                    moved += Within(edits, before[i].At) ? 1 : 0;
                    Assert.False(Within(edits, after[i].At), $"Unit {after[i].Id.Value} left on the edits' tiles.");
                }
            }
            var checksum = one.Checksum();
            Assert.Equal(checksum, four.Checksum());
            Assert.Equal(checksum, oneWorkers.Checksum());
            Assert.Equal(checksum, fourWorkers.Checksum());
        }

        Assert.True(moved >= 3, $"{moved} units moved off the edits' tiles.");
        var positions = look.Units();
        foreach (var sim in sims)
            Assert.Equal(positions, MovementTests.Look.On(sim).Units());
    }

    // True when `point` is on a tile of one of `edits`' rectangles.
    private static bool Within(SetTerrain[] edits, Position point) =>
        edits
            .AsValueEnumerable()
            .Any(edit =>
                point.X / 1000 >= edit.X
                && point.Y / 1000 >= edit.Y
                && point.X / 1000 < edit.X + edit.Width
                && point.Y / 1000 < edit.Y + edit.Height
            );

    [Fact]
    public void A_tile_made_dearer_under_a_units_line_slows_it_there_and_no_more()
    {
        // One tile of its straight way east turned to dirt, costing 2: the line stays open, so it asks nothing
        // again and walks it, at the dirt's pace on that tile, 8 ticks more than a tile of grass takes.
        int open;
        using (var left = MovementTests.New(out var plain, map: MovementTests.Grid(64)))
        {
            var seen = MovementTests.Look.On(left);
            var (walker, _, sx, sy) = First(seen);
            left.Send(0, new MoveUnit(walker, MessyMap.Centre(sx + 12, sy)));
            open = UntilThere(left, seen, plain, MessyMap.Centre(sx + 12, sy));
        }
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(sim);
        var (unit, _, x, y) = First(look);
        var goal = MessyMap.Centre(x + 12, y);
        sim.Send(0, new MoveUnit(unit, goal));
        MovementTests.Steps(sim, Delay + 10);

        sim.Send(0, SetTerrain.Of(Data, Terrains.Dirt, x + 6, y, 1, 1));
        var arrived = Delay + 10 + UntilThere(sim, look, map, goal);

        Assert.Equal(open + 8, arrived);
        Assert.Equal((1L, 2), (map.Edits, map.Cost(map.Terrains.Kind(MessyTerrains.Walk), x + 6, y)));
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void Sims_edited_tick_alike_at_any_threads_and_path_workers_and_with_them_late(Search search)
    {
        // Decisions 415 and 432. Seed 1's generated map, every unit sent to a corner, a waypoint asked at nearly
        // every tile; walls put across the map's middle on ticks 12, 13 and 40, and pulled down on tick 70, while
        // ways on are in flight. Whoever searches and whenever it ends, each tick leaves the same sim: an answer due
        // after an edit is the edited map's, asked again by the edit when it was asked before (decision 450), on the
        // sim's thread alone, on path workers, and on workers that hold what they take until someone waits for it.
        Sim Edited(int threads, int workers = -1)
        {
            var sim = MovementTests.New(threads: threads, workers: workers, search: search);
            MovementTests.Send(sim, MovementTests.Ids(sim), 0);
            return sim;
        }
        using var one = Edited(1);
        using var four = Edited(4);
        using var many = Edited(1, workers: 7);
        using var late = Edited(4);
        SimColumns.HoldPathWorkers(late);
        Sim[] sims = [one, four, many, late];
        using var unedited = Edited(1);

        for (var tick = 1; tick <= 150; tick++)
        {
            foreach (var sim in sims)
            {
                if (tick == 12)
                    sim.Send(0, Rock(20, 30, 24, 1));
                if (tick == 13)
                    sim.Send(0, Rock(30, 20, 1, 24));
                if (tick == 40)
                    sim.Send(0, SetTerrain.Of(Data, Terrains.Water, 26, 26, 12, 12));
                if (tick == 70)
                    sim.Send(0, Grass(20, 20, 30, 30));
                sim.Step();
            }
            unedited.Step();
            var checksum = one.Checksum();
            Assert.Equal(checksum, four.Checksum());
            Assert.Equal(checksum, many.Checksum());
            Assert.Equal(checksum, late.Checksum());
            if (tick == 1)
                Assert.True(SimColumns.PathWorkerSearching(late, TimeSpan.FromSeconds(60)), "No worker took one.");
        }

        var positions = MovementTests.Look.On(one).Units();
        foreach (var sim in sims)
        {
            Assert.Equal(positions, MovementTests.Look.On(sim).Units());
            Assert.Equal(4L, SimColumns.MapEdits(sim).Edits);
            Assert.Equal(0L, SimColumns.UnaskedAnswers(sim));
        }
        // Ways on were in flight at the edits, each asked again of the edited map (decision 450).
        Assert.True(SimColumns.MapEdits(one).AskedAgain > 0, "No way on was in flight at an edit.");
        Assert.True(SimColumns.PathSearches(late).ByWorkers > 0, "No search by the held workers.");
        Assert.NotEqual(positions, MovementTests.Look.On(unedited).Units()); // and the edits did change the walks
    }

    [Fact]
    public void An_edit_of_more_costs_than_one_band_holds_goes_in_bands_of_whole_storage_tiles_rows()
    {
        // A map of 200 tiles a side turned to dirt but for its first ten rows by one command, the walk made to hand
        // the routes about 16,000 bytes at once where it hands a million (`MapSystem.PatchBytes`): 80 rows of 200
        // would fit, so a band is 64, a storage tile's, and ends where storage tiles do. Rows 10 to 63, 64 to 127,
        // 128 to 191 and 192 to 199: four edits, each storage tile rebuilt by one of them. The routes' tables are
        // then those of a map made so from the start (decision 430), by their hash.
        const int Side = 200;
        HashSet<Id<FactionEntry>> picks = [Data.Id(Factions.Goblin), Data.Id(Factions.Orc)];
        using var sim = new Sim(1, Data, MessyStart.Of(Data, picks));
        var map = MessySystems.Add(sim, MovementTests.Map(Side, static (_, _) => "grass"), patch: 16_000);
        using var dirt = MovementTests.New(map: MovementTests.Map(Side, static (_, y) => y < 10 ? "grass" : "dirt"));

        sim.Send(0, SetTerrain.Of(Data, Terrains.Dirt, 0, 10, Side, Side - 10));
        sim.Step();

        Assert.Equal((1L, 4L), (map.Edits, SimColumns.MapEdits(sim).Edits));
        Assert.Equal(SimColumns.Maps(dirt)[0].TablesHash(0), SimColumns.Maps(sim)[0].TablesHash(0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MessySystems.Add(sim, MovementTests.Map(Side, static (_, _) => "grass"), patch: 0)
        );
    }

    // A system after the map's that keeps, each tick, the rectangles the map's system says that tick's edits changed:
    // what the walk reads in its pass.
    private sealed class EditedSeen : ISystem
    {
        private readonly MapSystem _mapping;

        public EditedSeen(MapSystem mapping) => _mapping = mapping;

        [NotSimState("a test's record, read between ticks")]
        public List<(long Tick, (int X, int Y, int Width, int Height) Rectangle)> Seen { get; } = new(8);

        public void Run(in Tick tick)
        {
            foreach (var rectangle in _mapping.EditedOn(tick))
                Seen.Add((tick.Number, rectangle));
        }
    }

    // The map's system alone on `map`, with no walk, on a sim of the real data with no unit (decision 507), and what
    // a system after it sees of each tick's edits.
    private static (Sim Sim, MapSystem MapSystem, EditedSeen Seen) MapSystemAlone(MessyMap map)
    {
        var sim = new Sim(1, Data, SimStart.Empty, 1);
        MapSystem? mapping = null;
        sim.Add(setup => mapping = new MapSystem(setup, map, saved: false));
        var made = mapping!; // !: Add ran the factory
        EditedSeen? seen = null;
        sim.Add(_ => seen = new EditedSeen(made));
        return (sim, made, seen!); // !: as above
    }

    [Fact]
    public void The_maps_system_alone_handles_a_SetTerrain_and_edits_the_routes_with_the_map()
    {
        // Decision 507: MapSystem owns the map and its routes, and handles SetTerrain, with no walk at all. A wall of rock
        // edited in leaves the routes' tables those of a map made so from the start (decision 430), by their hash.
        var (sim, mapping, _) = MapSystemAlone(MovementTests.Grid(64));
        using var edited = sim;
        var (fresh, _, _) = MapSystemAlone(MovementTests.Grid(64, static (x, y) => x == 36 && y < 40));
        using var walled = fresh;

        sim.Send(0, Rock(36, 0, 1, 40));
        sim.Step();

        Assert.Equal((1L, 1L), (mapping.Map.Edits, SimColumns.MapEdits(sim).Edits));
        var routes = SimColumns.Maps(sim)[0];
        for (var kind = 0; kind < routes.Kinds; kind++)
            Assert.Equal(SimColumns.Maps(fresh)[0].TablesHash(kind), routes.TablesHash(kind));
    }

    [Fact]
    public void The_rectangles_an_edit_changed_are_read_on_its_tick_alone()
    {
        // Decision 507: the map's system lists what each tick's edits changed for a system after it, the walk, to read
        // on that tick; the tick after, with no edit, it lists nothing, and a later tick's edits only their own.
        var (sim, _, seen) = MapSystemAlone(MovementTests.Grid(64));
        using var edited = sim;

        sim.Send(0, Rock(36, 0, 1, 40));
        sim.Send(0, Rock(10, 10, 2, 2));
        sim.Step();
        sim.Step();
        sim.Send(0, Rock(20, 20, 1, 1));
        sim.Step();

        // Tick 3's edit listed alone: its first edit let tick 1's go.
        Assert.Equal([(1L, (36, 0, 1, 40)), (1L, (10, 10, 2, 2)), (3L, (20, 20, 1, 1))], seen.Seen);
    }

    [Fact]
    public void An_edit_off_the_map_is_rejected_by_the_maps_system_alone()
    {
        // Decision 507: MapSystem checks a SetTerrain, with no walk: a rectangle not whole on the map changes nothing.
        var (sim, mapping, seen) = MapSystemAlone(MovementTests.Grid(64));
        using var edited = sim;
        var look = MovementTests.Look.On(sim);

        sim.Send(0, Rock(63, 0, 2, 1));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 1, (int)TerrainRefusal.OffMap)], look.Rejected);
        Assert.Equal(0L, mapping.Map.Edits);
        Assert.Empty(seen.Seen);
    }

    [Fact]
    public void A_unit_spawned_after_an_edit_closed_the_middle_is_placed_on_the_tiles_then_nearest_it()
    {
        // #108's two tiles nearest the centre are worked out again when an edit changes them: the centre walled, a
        // unit spawned in play is placed beside the wall, never on it.
        using var sim = MovementTests.New(out var map, map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(sim);
        var before = map.SpawnPlaces();
        Assert.Equal([MessyMap.Centre(32, 32), MessyMap.Centre(32, 31)], before);

        sim.Send(0, Rock(31, 31, 3, 3));
        sim.Step();
        var spawned = SimUnits.Spawn(sim, Data.Id(Units.Goblin));
        sim.Step();

        var at = look.Units().AsValueEnumerable().First(u => u.Id == spawned).At;
        Assert.Equal([MessyMap.Centre(32, 30), MessyMap.Centre(30, 32)], map.SpawnPlaces());
        Assert.Contains(at, map.SpawnPlaces());
    }

    [Fact]
    public void Whether_an_edit_may_have_changed_the_spawn_places_is_said_without_a_pass_over_the_map()
    {
        // `MessyMap.SpawnPlacesChanged`, which spares an edit away from the centre the pass that finds them again:
        // never false when they did change. Rectangles of rock and of grass drawn all over a small map, the places
        // found again after each whatever it says.
        var map = MovementTests.Grid(16);
        var random = new Random(5); // a test's draw, seeded: the same edits on every run
        byte rock = (byte)map.Terrains.Place(Terrains.Rock),
            grass = (byte)map.Terrains.Place(Terrains.Grass);
        int changed = 0,
            spared = 0;
        for (var edit = 0; edit < 400; edit++)
        {
            int width = random.Next(1, 5),
                height = random.Next(1, 5),
                left = random.Next(0, 17 - width),
                top = random.Next(0, 17 - height);
            var before = map.SpawnPlaces();
            if (!map.Set(left, top, width, height, random.Next(3) == 0 ? grass : rock))
                continue;
            var said = map.SpawnPlacesChanged(before, left, top, width, height);
            var after = map.SpawnPlaces();
            Assert.True(said || before.AsSpan().SequenceEqual(after), $"Edit {edit}: changed, and said not to.");
            changed += before.AsSpan().SequenceEqual(after) ? 0 : 1;
            spared += said ? 0 : 1;
        }
        Assert.True(changed > 10 && spared > 10, $"{changed} edits changed them, {spared} were spared the pass.");
        // None before: any tile a unit stands on is one.
        var open = MovementTests.Grid(16);
        Assert.True(open.SpawnPlacesChanged([], 0, 0, 1, 1));
        Assert.False(open.SpawnPlacesChanged(open.SpawnPlaces(), 0, 0, 5, 5)); // far from the centre
    }
}

/// <summary>Units moved off an edit's tiles allocate nothing (CSharpRules X5, decision 442): the native counts are process-wide, so alone.</summary>
[Collection(MovementAllocations.Name)]
public sealed class MovementEditAllocationTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(4, 3)]
    public void Moving_units_off_the_tiles_an_edit_closes_allocates_nothing_more_than_the_edit(int threads, int workers)
    {
        // A block of rock put over the start's units where they stand, then pulled down, and each sent back to its
        // tile: a cycle whose edit moves every one of them off the block on the tick it runs. The same cycle on a
        // sim whose units stand away from the block, the same edits of the same map, moves none. An edit rebuilds
        // the routes and allocates as it does (decision 432), never a tick's work; moving the units adds nothing
        // to it, managed or native: both cycles allocate alike.
        (long, long, long) Cycled(bool onTheBlock)
        {
            using var sim = MovementTests.New(map: MovementTests.Grid(64), threads: threads, workers: workers);
            var look = MovementTests.Look.On(sim);
            var units = look.Units();
            int left = units.AsValueEnumerable().Min(static u => u.At.X / 1000),
                top = units.AsValueEnumerable().Min(static u => u.At.Y / 1000),
                right = units.AsValueEnumerable().Max(static u => u.At.X / 1000),
                bottom = units.AsValueEnumerable().Max(static u => u.At.Y / 1000);
            bool OnTheBlock(Position at) =>
                at.X / 1000 >= left && at.X / 1000 <= right && at.Y / 1000 >= top && at.Y / 1000 <= bottom;
            void Home()
            {
                for (var i = 0; i < units.Length; i++)
                {
                    var to = onTheBlock ? units[i].At : new Position(8_500 + (i * 2_000), 8_500);
                    sim.Send(0, new MoveUnit(units[i].Id, to));
                }
                MovementTests.Steps(sim, 120);
            }
            var rock = Rock(left, top, right - left + 1, bottom - top + 1);
            var grass = rock with { Terrain = GameDataFileTests.Points.Id(Terrains.Grass).AsRef };
            Home();
            // A few cycles before the measure: a move is a job (decision 513), each order and arrival moving its unit to
            // a table with its job and back, and in a Release build Flecs grows what that takes once, on the third
            // cycle or so of the units standing away from the block, whose moves end on the tick they're given.
            for (var warm = 0; warm < 4; warm++)
            {
                sim.Send(0, rock);
                sim.Step();
                sim.Send(0, grass);
                sim.Step();
                Home();
            }

            var cycled = Allocated.By(
                () =>
                {
                    sim.Send(0, rock);
                    sim.Step();
                    sim.Send(0, grass);
                    sim.Step();
                    Home();
                },
                times: 5
            );

            var standing = look.Units().AsValueEnumerable().Count(u => OnTheBlock(u.At));
            Assert.Equal(onTheBlock ? units.Length : 0, standing);
            sim.Send(0, rock);
            sim.Step();
            Assert.DoesNotContain(look.Units(), u => OnTheBlock(u.At)); // each moved off it, or never on it
            Assert.Empty(look.Rejected);
            return cycled;
        }

        // A first cycle's sim thrown away: Flecs makes once in the process what the first sim moving units' jobs to
        // their tables and back needs (decision 513: a move is a job), in whichever case runs first.
        _ = Cycled(onTheBlock: false);
        Assert.Equal(Cycled(onTheBlock: false), Cycled(onTheBlock: true));
    }

    private static SetTerrain Rock(int x, int y, int width, int height) =>
        SetTerrain.Of(GameDataFileTests.Points, Terrains.Rock, x, y, width, height);
}
