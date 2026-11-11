using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

// Every mobile unit, as a presenter reads it: its id, where it is, where it walks.
[Loum.Ecs.Read<SimId>, Loum.Ecs.Read<Position>, Loum.Ecs.Read<Walk>]
public readonly partial struct LookQuery;

/// <summary>
/// Movement (decisions 374, 411, 412, 416, 420 and 425): the map and its terrains, positions in milli-tiles, where
/// units start, <c>MoveUnit</c>, the cheapest route round what a unit can't cross, waypoint by waypoint, and the pace
/// a tile's cost sets, on the real data and on exact grids.
/// </summary>
public sealed class MovementTests
{
    private static GameData Data => GameDataFileTests.Data;

    /// <summary>The real data's terrains: grass, dirt, water and rock, and the one kind of movement, walk.</summary>
    internal static readonly MessyTerrains Terrains = MessyTerrains.Of(Data);

    private static readonly int ByFoot = Terrains.Kind("walk");

    /// <summary>What a presenter's watcher reads, between ticks too: each mobile unit and every rejection.</summary>
    internal sealed class Look : IWatcher
    {
        private readonly LookQuery _units;
        private readonly WatchReader<CommandRejected> _rejected;

        public Look(WatchSetup setup)
        {
            _units = LookQuery.Build(setup.View);
            _rejected = setup.Events<CommandRejected>();
        }

        public List<CommandRejected> Rejected { get; } = [];

        public void Watch(in Tick tick) => Rejected.AddRange(_rejected.Read());

        /// <summary>Every mobile unit, by its id.</summary>
        public (SimId Id, Position At, Walk Walk)[] Units()
        {
            var units = new List<(SimId, Position, Walk)>();
            foreach (var chunk in _units)
            {
                for (var i = 0; i < chunk.Count; i++)
                    units.Add((chunk.SimId[i], chunk.Position[i], chunk.Walk[i]));
            }
            return [.. units.AsValueEnumerable().OrderBy(static u => u.Item1)];
        }

        public static Look On(Sim sim)
        {
            Look? look = null;
            sim.Watch(setup => look = new Look(setup));
            return look!; // !: Watch ran the factory
        }
    }

    private static readonly HashSet<Id<FactionEntry>> Picks = [Data.Id(Factions.Goblin), Data.Id(Factions.Orc)];

    // The real data's start, Messy's systems added: on the generated map, or on `map`.
    internal static Sim New(ulong seed = 1, int threads = 1, MessyMap? map = null) => New(out _, seed, threads, map);

    internal static Sim New(out MessyMap made, ulong seed = 1, int threads = 1, MessyMap? map = null)
    {
        // Split from 4 rows a worker past one thread, so Loum's passes split even this small world.
        var sim = SimColumns.NewSplit(seed, Data, MessyStart.Of(Data, Picks), threads, rowsPerWorker: 4);
        made = map is null ? MessySystems.Add(sim, Data) : MessySystems.Add(sim, map);
        return sim;
    }

    // A map of `size` tiles a side, all grass but the tiles `blocked` gives as rock.
    internal static MessyMap Grid(int size, Func<int, int, bool>? blocked = null) =>
        Map(size, (x, y) => blocked?.Invoke(x, y) == true ? "rock" : "grass");

    // A map of `size` tiles a side, each tile the terrain whose key `terrain` gives.
    internal static MessyMap Map(int size, Func<int, int, string> terrain, MessyTerrains? terrains = null)
    {
        terrains ??= Terrains;
        var tiles = new byte[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
                tiles[(y * size) + x] = (byte)terrains.Place(terrain(x, y));
        }
        return new MessyMap(terrains, size, tiles);
    }

    private static byte Place(string key) => (byte)Terrains.Place(key);

    [Fact]
    public void The_same_seed_makes_the_same_map_and_another_seed_another()
    {
        using var first = New(out var one, seed: 1);
        using var again = New(out var same, seed: 1);
        using var other = New(out var another, seed: 2);

        Assert.Equal(64, one.Size); // the data's map.size
        Assert.True(one.Tiles.SequenceEqual(same.Tiles));
        Assert.False(one.Tiles.SequenceEqual(another.Tiles));
    }

    [Fact]
    public void The_generator_draws_every_terrain_in_its_share()
    {
        using var sim = New(out var map);

        var tiles = map.Tiles.ToArray();
        int Count(string key) => tiles.AsValueEnumerable().Count(tile => tile == Place(key));
        // Of 4,096 tiles: 60 % grass, 25 % dirt, 8 % water and 7 % rock, give or take the draw.
        Assert.InRange(Count("grass"), 2_300, 2_600);
        Assert.InRange(Count("dirt"), 920, 1_130);
        Assert.InRange(Count("water"), 260, 400);
        Assert.InRange(Count("rock"), 220, 360);
        Assert.Equal(tiles.Length, Count("grass") + Count("dirt") + Count("water") + Count("rock"));
    }

    [Fact]
    public void A_map_reads_each_tile_and_refuses_one_off_it()
    {
        var map = Grid(4, static (x, y) => x == 3 && y == 1);

        Assert.Equal(Place("rock"), map.At(3, 1));
        Assert.Equal(Place("grass"), map.At(1, 3));
        Assert.Equal(0, map.Cost(ByFoot, 3, 1));
        Assert.Equal(1, map.Cost(ByFoot, 1, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.At(4, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.At(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Cost(ByFoot, 0, 4));
    }

    [Fact]
    public void The_datas_terrains_cost_a_walker_what_they_say_and_what_they_dont_list_it_cant_cross()
    {
        Assert.Equal(["dirt", "grass", "rock", "water"], Terrains.Keys); // by place: the data's order of keys
        Assert.Equal(["walk"], Terrains.Moves);
        Assert.Equal((ByFoot, -1), (MessyTerrains.KindIn(Data, "walk"), MessyTerrains.KindIn(Data, "swim")));
        Assert.Equal(Place("water"), Terrains.Place(Messy.Content.Terrains.Water)); // by its handle, as a presenter names it
        Assert.Equal(1, Terrains.Cost(ByFoot, Place("grass")));
        Assert.Equal(2, Terrains.Cost(ByFoot, Place("dirt")));
        Assert.Equal(0, Terrains.Cost(ByFoot, Place("water")));
        Assert.Equal(0, Terrains.Cost(ByFoot, Place("rock")));
        Assert.True(Terrains.Used(ByFoot));
        // A kind or a terrain that isn't one crosses nothing, and names nothing.
        Assert.Equal(0, Terrains.Cost(ByFoot + 1, Place("grass")));
        Assert.Equal(0, Terrains.Cost(-1, Place("grass")));
        Assert.Equal(0, Terrains.Cost(ByFoot, Terrains.Count));
        Assert.False(Terrains.Used(-1));
        Assert.False(Terrains.Used(ByFoot + 1));
        Assert.Equal(-1, Terrains.Kind("swim"));
        Assert.Equal(-1, Terrains.Place("lava"));
    }

    [Fact]
    public void A_map_whose_tiles_arent_its_square_or_name_no_terrain_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MessyMap(Terrains, 2, new byte[3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MessyMap(Terrains, 0, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MessyMap(Terrains, 1, [(byte)Terrains.Count]));
    }

    [Fact]
    public void Units_start_on_walkable_tiles_near_the_centre_one_a_tile()
    {
        using var sim = New(out var map);
        var look = Look.On(sim);

        var units = look.Units();
        Assert.Equal(6, units.Length);
        Assert.Equal(
            6,
            units.AsValueEnumerable().Select(static u => (u.At.X / 1000, u.At.Y / 1000)).Distinct().Count()
        );
        foreach (var (_, at, walk) in units)
        {
            Assert.NotEqual(0, map.Cost(ByFoot, at.X / 1000, at.Y / 1000));
            Assert.Equal(500, at.X % 1000); // a tile's centre
            Assert.InRange(at.X / 1000, 32 - 3, 32 + 3); // among the 12 walkable tiles nearest the centre
            Assert.InRange(at.Y / 1000, 32 - 3, 32 + 3);
            Assert.Equal(at, walk.Goal); // standing still
            Assert.Equal(at, walk.Next);
        }
    }

    [Fact]
    public void The_same_seed_starts_the_units_alike_and_another_seed_elsewhere()
    {
        using var first = New(seed: 1);
        using var again = New(seed: 1);
        using var other = New(seed: 2, map: Grid(64));
        using var otherAgain = New(seed: 3, map: Grid(64));

        Assert.Equal(Look.On(first).Units(), Look.On(again).Units());
        Assert.NotEqual(Look.On(other).Units(), Look.On(otherAgain).Units()); // the same map, another draw
    }

    [Fact]
    public void A_map_with_fewer_walkable_tiles_than_units_is_refused()
    {
        using var sim = new Sim(1, Data, MessyStart.Of(Data, Picks), 1);

        var error = Assert.Throws<InvalidOperationException>(() => MessySystems.Add(sim, Grid(2)));

        Assert.StartsWith("The map has 4 walkable tiles for 6 units", error.Message);
    }

    // The walk to `to`, from unit 1's start, sent before tick 1, on `map`: the ticks until it stands on `to`, -1
    // past 2,000.
    private static long TicksTo(
        Func<Position, Position> to,
        int threads,
        out Position arrived,
        out Position start,
        MessyMap? map = null
    )
    {
        using var sim = New(threads: threads, map: map ?? Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        start = origin;
        var goal = to(origin);
        sim.Send(0, new MoveUnit(unit, goal));
        for (var tick = 1; tick <= 2_000; tick++)
        {
            sim.Step();
            var at = look.Units()[0].At;
            if (at == goal)
            {
                arrived = at;
                return tick;
            }
        }
        arrived = look.Units()[0].At;
        return -1;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_unit_arrives_exactly_on_the_point_at_the_tick_its_speed_and_its_route_say(int threads)
    {
        // A goblin, 2.5 tiles a second at 20 ticks: 125 milli-tiles a tick, 500 effort, on grass, where a straight
        // step is 4,000 and a diagonal one 5,656 (1,414 milli-tiles at 4).
        Assert.Equal(40, TicksTo(static p => p with { X = p.X + 5_000 }, threads, out _, out _)); // 20,000 / 500
        // 3 tiles across and 4 down: 3 diagonal steps and a straight one, 20,968, so 41.9 ticks: what a step leaves
        // of a tick goes on into the next, and into the next leg.
        Assert.Equal(42, TicksTo(static p => new Position(p.X - 3_000, p.Y + 4_000), threads, out _, out _));
        // 7,321 by -2,468, to a point off its tile's centre: 2 diagonal steps, 11,312, 4 straight ones, 16,000, then
        // the last, from the centre of the tile before the goal's straight to the point, 1,401 milli-tiles at 4:
        // 32,916, 65.8 ticks.
        Assert.Equal(
            66,
            TicksTo(static p => new Position(p.X + 7_321, p.Y - 2_468), threads, out var arrived, out var start)
        );
        Assert.Equal(new Position(start.X + 7_321, start.Y - 2_468), arrived);
        // A long walk: 8 diagonal steps, 45,248, then 16 straight ones, 64,000: 218.5 ticks, no rounding added up.
        Assert.Equal(219, TicksTo(static p => new Position(p.X - 24_000, p.Y + 8_000), threads, out _, out _));
    }

    [Fact]
    public void A_unit_walks_its_speed_each_tick_along_the_diagonal_then_along_the_row()
    {
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var goal = new Position(origin.X - 24_000, origin.Y + 8_000); // on the map from any start near the centre
        var turn = new Position(origin.X - 8_000, origin.Y + 8_000); // where the diagonal meets the goal's row
        sim.Send(0, new MoveUnit(unit, goal));

        var before = origin;
        for (var tick = 1; tick <= 219; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            long dx = at.X - before.X,
                dy = at.Y - before.Y;
            var walked = Walking.SquareRoot((dx * dx) + (dy * dy));
            if (tick <= 90)
            {
                Assert.Equal(turn, walk.Next);
                Assert.Equal(origin.X - at.X, at.Y - origin.Y); // on the diagonal
                Assert.InRange(walked, 124, 126);
            }
            else if (tick == 91)
            {
                // 8 diagonal steps are 45,248 effort: 248 of this tick's 500 end them on the turn, where it asks the
                // way on, and the other 252 walk 63 milli-tiles of the row, with no pause.
                Assert.Equal(goal, walk.Next); // the goal itself, the last leg
                Assert.Equal(new Position(turn.X - 63, turn.Y), at);
            }
            else
            {
                Assert.Equal(goal.Y, at.Y); // along the goal's row
                Assert.Equal(tick == 219 ? 62 : 125, walked); // and the last tick ends on the goal, the rest let go
            }
            before = at;
        }
        Assert.Equal(goal, before);
    }

    [Fact]
    public void A_unit_sent_to_a_point_of_its_own_tile_walks_straight_to_it()
    {
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var corner = new Position(origin.X + 499, origin.Y - 500); // its tile's far corner: 706.4 milli-tiles
        sim.Send(0, new MoveUnit(unit, corner));

        sim.Step();
        Assert.Equal((corner, corner), (look.Units()[0].Walk.Goal, look.Units()[0].Walk.Next)); // the last leg at once
        for (var tick = 1; tick < 6; tick++)
            sim.Step();

        Assert.Equal(corner, look.Units()[0].At); // 706 at 4 effort each, 2,824, at 500 a tick: on the 6th
        Assert.Equal(0, look.Units()[0].Walk.Left);
    }

    [Fact]
    public void A_unit_standing_still_stays_where_it_is()
    {
        using var sim = New();
        var look = Look.On(sim);
        var before = look.Units();

        for (var tick = 0; tick < 20; tick++)
            sim.Step();

        Assert.Equal(before, look.Units());
    }

    [Fact]
    public void An_order_replaces_the_one_before_it()
    {
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 10_000 }));
        sim.Step();
        var back = origin with { X = origin.X - 1_000 };
        sim.Send(0, new MoveUnit(unit, back));

        for (var tick = 0; tick < 30; tick++)
            sim.Step();

        Assert.Equal(back, look.Units()[0].At);
        Assert.Equal(back, look.Units()[0].Walk.Goal);
    }

    [Fact]
    public void Two_orders_on_one_tick_run_by_player_then_sequence_the_last_kept()
    {
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var player1 = origin with { X = origin.X + 1_000 };
        var player0First = origin with { X = origin.X - 1_000 };
        var player0Second = origin with { Y = origin.Y + 1_000 };
        sim.Send(1, new MoveUnit(unit, player1));
        sim.Send(0, new MoveUnit(unit, player0First));
        sim.Send(0, new MoveUnit(unit, player0Second));
        sim.Step();

        Assert.Equal(player1, look.Units()[0].Walk.Goal); // player 1 after player 0, whatever order they were sent in
        Assert.Empty(look.Rejected); // replaced, not rejected
    }

    [Fact]
    public void A_points_rejections_come_as_the_orders_run_then_a_units_after_the_walks_pass()
    {
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var on = new Position(1_000, 1_000);
        sim.Send(1, new MoveUnit(look.Units()[0].Id, new Position(64_000, 0))); // off the map, x past its edge
        sim.Send(0, new MoveUnit(default, on)); // no unit has id 0
        sim.Send(0, new MoveUnit(look.Units()[0].Id, new Position(-1, 5)));
        sim.Send(0, new MoveUnit(look.Units()[0].Id, new Position(5, 64_000)));
        sim.Step();

        Assert.Equal(
            [
                new CommandRejected(0, 2, (int)MoveRefusal.OffMap),
                new CommandRejected(0, 3, (int)MoveRefusal.OffMap),
                new CommandRejected(1, 1, (int)MoveRefusal.OffMap),
                new CommandRejected(0, 1, (int)MoveRefusal.NoSuchUnit),
            ],
            look.Rejected
        );
    }

    [Fact]
    public void A_map_with_no_walkable_tile_rejects_every_order()
    {
        using var sim = new Sim(1, Data, SimStart.Empty, 1);
        MessySystems.Add(sim, Grid(8, static (_, _) => true));
        var look = Look.On(sim);

        sim.Send(0, new MoveUnit(default, new Position(500, 500)));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 1, (int)MoveRefusal.NoWalkableTile)], look.Rejected);
    }

    // Rock everywhere but the tiles `open` lists: what a blocked point's nearest walkable tile is chosen among.
    private static Position? Reached(Position point, params (int X, int Y)[] open) =>
        Grid(16, (x, y) => !open.AsValueEnumerable().Contains((x, y))).Reachable(ByFoot, point);

    [Fact]
    public void A_point_on_a_blocked_tile_goes_to_the_nearest_walkable_one_ties_to_the_lower_row_then_column()
    {
        var click = new Position(10_500, 10_250);

        // Its own tile walkable: the point itself.
        Assert.Equal(click, Reached(click, (10, 10)));
        // Nearest first: one tile away beats two, whatever their rows.
        Assert.Equal(new Position(10_500, 11_000), Reached(click, (10, 11), (10, 8)));
        // Tied, the lower row: (10, 9) above (9, 10) and (11, 10); the point the nearest of the tile.
        Assert.Equal(new Position(10_500, 9_999), Reached(click, (11, 10), (9, 10), (10, 9)));
        // Tied in a row, the lower column.
        Assert.Equal(new Position(9_999, 10_250), Reached(click, (11, 10), (9, 10)));
        // A diagonal (2 away squared) loses to a straight one (1).
        Assert.Equal(new Position(11_000, 10_250), Reached(click, (9, 9), (11, 10)));
        // Rings past the first: (13, 10) is 9 away squared, (12, 13) 13: the nearest though found in a later ring.
        Assert.Equal(new Position(13_000, 10_250), Reached(click, (12, 13), (13, 10)));
        // No tile it can cross: nowhere to go, and a kind that isn't one crosses none.
        Assert.Null(Reached(click));
        Assert.Null(Grid(16).Reachable(ByFoot + 1, click));
    }

    [Fact]
    public void A_unit_sent_onto_rock_walks_to_the_nearest_walkable_point()
    {
        using var sim = New(map: Grid(64, static (x, y) => x == 40 && y == 32));
        var look = Look.On(sim);
        sim.Send(0, new MoveUnit(look.Units()[0].Id, new Position(40_700, 32_500)));
        sim.Step();

        // (40, 31), (39, 32), (41, 32), (40, 33) are tied: the lower row, (40, 31), its nearest point.
        Assert.Equal(new Position(40_700, 31_999), look.Units()[0].Walk.Goal);
    }

    // A tile's place row by row, as the path grid and the reference name it.
    internal static int TileOf(MessyMap map, Position point) => ((point.Y / 1000) * map.Size) + (point.X / 1000);

    // Unit 1 of a new sim on `map` sent to `to`: each tick's position until it stands still again, the tiles it was
    // told to walk to one after the other, its own first, and its orders' rejections. Fails when the unit ever
    // stands on a tile a walker can't cross.
    private static (List<Position> Path, List<int> Route, Position From, List<CommandRejected> Rejected) Sent(
        MessyMap map,
        Func<Position, Position> to,
        int threads = 1
    )
    {
        using var sim = New(threads: threads, map: map);
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, to(origin)));
        var path = new List<Position>();
        var route = new List<int> { TileOf(map, origin) };
        var asked = origin;
        for (var tick = 0; tick < 5_000; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            Assert.True(
                map.Cost(ByFoot, at.X / 1000, at.Y / 1000) != 0,
                $"At {at} after {tick + 1} ticks, on a tile a walker can't cross."
            );
            path.Add(at);
            if (walk.Next != asked)
            {
                asked = walk.Next;
                route.Add(TileOf(map, asked));
            }
            if (at == walk.Goal)
                break;
        }
        return (path, route, origin, look.Rejected);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_unit_sent_across_water_walks_round_it_and_arrives_on_the_exact_point(int threads)
    {
        // A lake down the map east of the centre, 24 tiles long: the straight line to the point crosses it.
        var map = Map(64, static (x, y) => x is 37 or 38 && y is >= 20 and < 44 ? "water" : "grass");
        Position goal = default;

        var (path, route, from, rejected) = Sent(map, origin => goal = new Position(44_700, origin.Y + 250), threads);

        Assert.Empty(rejected);
        Assert.Equal(goal, path[^1]); // the exact point, not its tile's centre
        Assert.InRange(from.X / 1000, 29, 35); // it started west of the lake, level with it
        Assert.InRange(from.Y / 1000, 29, 35);
        // Round an end of the lake: north of row 20 or south of row 43 on the way.
        Assert.Contains(path, static at => at.Y / 1000 is < 20 or >= 44);
        // The cheapest way round: its waypoints, walked straight from each to the next, cost what the reference
        // says the cheapest route from its tile to the goal's does.
        var reference = new PathReference(64, 64, map.Costs(ByFoot));
        Assert.Equal(reference.Cost(TileOf(map, from), TileOf(map, goal)), reference.WalkCost([.. route]));
        Assert.True(route.Count > 2, $"{route.Count} waypoints");
    }

    [Fact]
    public void A_unit_takes_the_cheapest_route_on_the_generated_map_waypoint_by_waypoint()
    {
        using var probe = New(out var map);
        var reference = new PathReference(64, 64, map.Costs(ByFoot));
        var waypoints = 0;
        // To the tile nearest each of these a route leads to: far from the centre, every way.
        foreach (var (x, y) in new[] { (4, 5), (58, 6), (57, 59), (6, 57), (20, 40), (45, 20) })
        {
            Position goal = default;
            var (path, route, from, rejected) = Sent(map, origin => goal = Reachable(map, reference, origin, x, y));

            Assert.Empty(rejected);
            Assert.Equal(goal, path[^1]);
            Assert.Equal(reference.Cost(TileOf(map, from), TileOf(map, goal)), reference.WalkCost([.. route]));
            waypoints += route.Count;
        }
        Assert.True(waypoints > 60, $"{waypoints} waypoints"); // terrain changing tile by tile: one nearly every tile
    }

    // The centre of the tile nearest (x, y), looking along its row, that a route leads to from `from`.
    internal static Position Reachable(MessyMap map, PathReference reference, Position from, int x, int y)
    {
        for (var dx = 0; dx < map.Size; dx++)
        {
            foreach (var tx in new[] { x + dx, x - dx })
            {
                if (tx >= 0 && tx < map.Size && reference.Cost(TileOf(map, from), (y * map.Size) + tx) > 0)
                    return MessyMap.Centre(tx, y);
            }
        }
        throw new InvalidOperationException($"No tile of row {y} has a route from {from}.");
    }

    [Fact]
    public void A_unit_on_dirt_takes_twice_as_long_a_tile_exactly()
    {
        // 5 tiles along a row, a goblin at 500 effort a tick: a step is 4,000 on grass, 8 ticks, and 8,000 on dirt, 16.
        var onGrass = TicksTo(
            static p => p with { X = p.X + 5_000 },
            1,
            out _,
            out var start,
            Map(64, static (_, _) => "grass")
        );
        var onDirt = TicksTo(
            static p => p with { X = p.X + 5_000 },
            1,
            out _,
            out var dirtStart,
            Map(64, static (_, _) => "dirt")
        );

        Assert.Equal(40, onGrass);
        Assert.Equal(80, onDirt);
        Assert.Equal(start, dirtStart); // the same walk: both maps walkable everywhere, the same draw
        // Diagonally too: 4 steps of 1,414 milli-tiles, at 4 effort each on grass, 22,624 and 46 ticks, and at 8 on
        // dirt, 45,248 and 91.
        Assert.Equal(
            46,
            TicksTo(
                static p => new Position(p.X + 4_000, p.Y + 4_000),
                1,
                out _,
                out _,
                Map(64, static (_, _) => "grass")
            )
        );
        Assert.Equal(
            91,
            TicksTo(
                static p => new Position(p.X + 4_000, p.Y + 4_000),
                1,
                out _,
                out _,
                Map(64, static (_, _) => "dirt")
            )
        );
    }

    [Fact]
    public void A_unit_walks_each_step_at_its_own_cost_and_back_in_as_many_ticks()
    {
        // Grass up to the start's column and two more, dirt from there: two steps of grass, 4,000 each, the step
        // onto dirt, 6,000 (its two tiles' costs, 1 and 2, added, twice, a milli-tile), and two of dirt, 8,000
        // each: 30,000 effort at 500 a tick.
        using var probe = New(map: Grid(64));
        var column = Look.On(probe).Units()[0].At.X / 1000;
        var map = Map(64, (x, _) => x >= column + 3 ? "dirt" : "grass");

        Assert.Equal(60, TicksTo(static p => p with { X = p.X + 5_000 }, 1, out _, out _, map));
        // And back, in as many: the same steps, each its own cost, whichever way it's walked.
        using var sim = New(map: map);
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 5_000 }));
        for (var tick = 0; tick < 60; tick++)
            sim.Step();
        sim.Send(0, new MoveUnit(unit, origin));
        var back = 0;
        while (look.Units()[0].At != origin && back < 1_000)
        {
            sim.Step();
            back++;
        }
        Assert.Equal(60, back);
    }

    [Fact]
    public void A_slow_unit_on_a_dear_tile_keeps_what_its_pace_leaves_over()
    {
        // Messy's terrains with mud at 255: an orc, 75 milli-tiles a tick, 300 effort, where a milli-tile of mud
        // costs 1,020, so its position moves on fewer than one tick in three, and it still crosses a tile in the
        // 3,400 ticks its pace says: 1,020,000 / 300.
        var terrains = new MessyTerrains([("grass", [("walk", 1L)]), ("mud", [("walk", 255L)])], ["walk"]);
        var map = Map(64, static (_, _) => "mud", terrains);
        using var sim = New(map: map);
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units().AsValueEnumerable().First(static u => u.Id.Value > 3); // an orc
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 1_000 }));

        var ticks = 0;
        Position at;
        do
        {
            sim.Step();
            ticks++;
            at = look.Units().AsValueEnumerable().First(u => u.Id == unit).At;
        } while (at.X != origin.X + 1_000 && ticks < 5_000);

        Assert.Equal(3_400, ticks);
    }

    [Fact]
    public void An_off_centre_first_step_is_paced_by_the_step_it_belongs_to_and_never_leaves_the_map()
    {
        // Mud down the last column, costing 255: from the map's last milli-tile across, back west to the middle
        // tile's row. The first step, from that point to the next tile's centre, 1,528.7 milli-tiles counted as
        // 1,529, belongs to the step from mud to grass: 512 effort a milli-tile (255 and 1 added, twice), so
        // 782,848; then a step of grass, 4,000. At 500 a tick, under a milli-tile each, rounding leaves it where it
        // stands on some ticks; the effort is counted all the same.
        var terrains = new MessyTerrains([("grass", [("walk", 1L)]), ("mud", [("walk", 255L)])], ["walk"]);
        var map = Map(3, static (x, _) => x == 2 ? "mud" : "grass", terrains);
        using var sim = New(map: map);
        var look = Look.On(sim);
        var unit = look.Units()[0].Id;
        var corner = new Position(2_999, 2_800);
        sim.Send(0, new MoveUnit(unit, corner));
        for (var tick = 0; tick < 50_000 && look.Units()[0].At != corner; tick++)
            sim.Step();
        Assert.Equal(corner, look.Units()[0].At);

        var goal = new Position(500, 2_500);
        sim.Send(0, new MoveUnit(unit, goal));
        var before = corner;
        var stood = 0;
        var ticks = 0;
        while (before != goal && ticks < 5_000)
        {
            sim.Step();
            ticks++;
            var at = look.Units()[0].At;
            Assert.True(map.Holds(at), $"{at} is off the map after {ticks} ticks.");
            Assert.True(at.X <= before.X && at.Y <= before.Y, $"{before} to {at}: away from its waypoint.");
            if (at == before)
                stood++;
            before = at;
        }

        Assert.Equal(1_574, ticks); // 786,848 / 500
        Assert.True(stood > 0, "No tick rounded to no move."); // some do, and none loses its effort
    }

    [Fact]
    public void A_unit_ordered_every_tick_on_a_tile_dearer_than_its_speed_still_walks()
    {
        // All mud at 200, a goblin at 500 effort a tick, where a milli-tile costs 800: an order that set off again
        // from where the unit was rounded to would lose or gain what rounding took, every tick.
        var terrains = new MessyTerrains([("grass", [("walk", 1L)]), ("mud", [("walk", 200L)])], ["walk"]);
        using var sim = New(map: Map(64, static (_, _) => "mud", terrains));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var goal = origin with { X = origin.X + 5_000 };

        for (var tick = 0; tick < 160; tick++)
        {
            sim.Send(0, new MoveUnit(unit, goal));
            sim.Step();
        }

        Assert.Equal(origin.X + 100, look.Units()[0].At.X); // 160 ticks of 500 at 800 a milli-tile, none lost
        Assert.Empty(look.Rejected);
    }

    // The ticks unit 1 of `sim` takes to stand on `goal` once sent there, standing; -1 past 5,000.
    private static int Trip(Sim sim, Look look, Position goal)
    {
        sim.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        for (var tick = 1; tick <= 5_000; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            if (at == goal && walk.Left == 0)
                return tick;
        }
        return -1;
    }

    // Unit 1 of `sim`, on `map`, sent from where it stands to `goal` and watched until it stands there: the tick it
    // does, and the tick worked out apart from the walk, from the steps it was seen on. Fails on any tick it moves
    // faster than the pace of the step it's on lets it, or than a goblin's speed on grass, 125 milli-tiles, when it
    // ends one step and starts another, give or take the milli-tile each position is rounded to.
    private static (long Ticks, long Expected) Watched(
        Sim sim,
        Look look,
        MessyMap map,
        PathReference reference,
        Position goal
    )
    {
        var from = look.Units()[0].At;
        sim.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        var steps = new List<(Position Start, Position End)>();
        var before = from;
        for (var tick = 1; tick <= 5_000; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            long dx = at.X - before.X,
                dy = at.Y - before.Y;
            var moved = Walking.SquareRoot((dx * dx) + (dy * dy));
            var step = (walk.StepStart, walk.StepEnd);
            var same = walk.Left > 0 && steps.Count > 0 && steps[^1] == step;
            var pace = same ? Pace(map, reference, step.StepStart, step.StepEnd) : 4;
            Assert.True(pace > 0, $"A step the reference can't take, {step}, on tick {tick}.");
            Assert.True(moved <= ((500 + pace - 1) / pace) + 1, $"{moved} milli-tiles on tick {tick}, at {pace}.");
            if (walk.Left > 0 && !same)
                steps.Add(step);
            before = at;
            if (at == goal && walk.Left == 0)
                return (tick, (Effort(map, reference, from, goal, steps) + 499) / 500);
        }
        return (-1, 0);
    }

    // The effort of a walk from `from` to `goal`, seen on `steps`, worked out from the reference's costs: the search's
    // cost of the route from tile to tile, twice, less the first and last steps whole, plus each of them from or to
    // its point, its length at its step's pace; within one tile, its length at four times the tile's cost. The route
    // is the one walked: the first step ends at the first tile seen, and the last starts at the last.
    private static long Effort(
        MessyMap map,
        PathReference reference,
        Position from,
        Position goal,
        List<(Position Start, Position End)> steps
    )
    {
        int a = TileOf(map, from),
            b = TileOf(map, goal);
        if (a == b)
            return Pace(map, reference, from, goal) * Walking.Rounded(Squared(from, goal));
        // A first step done inside the tick it began isn't seen: the first seen then starts where it ended.
        var n =
            steps.Count == 0 ? b
            : steps[0].Start == from ? TileOf(map, steps[0].End)
            : TileOf(map, steps[0].Start);
        if (n == b)
            return Pace(map, reference, from, goal) * Walking.Rounded(Squared(from, goal)); // one step
        var m = steps[^1].End == goal ? TileOf(map, steps[^1].Start) : TileOf(map, steps[^1].End);
        Position Centre(int tile) => MessyMap.Centre(tile % map.Size, tile / map.Size);
        return (2 * reference.Cost(a, b))
            - Whole(map, reference, a, n)
            - Whole(map, reference, m, b)
            + (Pace(map, reference, from, Centre(n)) * Walking.Rounded(Squared(from, Centre(n))))
            + (Pace(map, reference, Centre(m), goal) * Walking.Rounded(Squared(Centre(m), goal)));
    }

    // A step from tile `from` to the next, `to`, whole, centre to centre: twice what the reference counts it.
    private static long Whole(MessyMap map, PathReference reference, int from, int to)
    {
        int x = from % map.Size,
            y = from / map.Size;
        return 2 * reference.StepCost(x, y, (to % map.Size) - x, (to / map.Size) - y);
    }

    // The effort a milli-tile of a step takes, from the tile of `start` to the tile of `end`: the whole step over
    // its length, 1,000 straight and 1,414 diagonal; within one tile, four times its cost.
    private static long Pace(MessyMap map, PathReference reference, Position start, Position end)
    {
        int from = TileOf(map, start),
            to = TileOf(map, end);
        if (from == to)
            return 4L * map.Cost(ByFoot, start.X / 1000, start.Y / 1000);
        var diagonal = from % map.Size != to % map.Size && from / map.Size != to / map.Size;
        return Whole(map, reference, from, to) / (diagonal ? 1_414 : 1_000);
    }

    [Fact]
    public void From_a_point_off_its_tiles_centre_a_walk_takes_its_routes_cost_and_its_ends_lengths_at_their_pace()
    {
        // The review's case: on grass, a goblin a little up and right of its tile's centre, sent 2 tiles right and 1
        // down, then back. Two routes cost alike, a diagonal step and a straight one in either order, and the search
        // gives one each way. An off-centre end is its length at its step's pace, so the unit keeps its speed, and
        // the two routes differ there: there, the diagonal first, 1,523 milli-tiles at 4, 6,092, then 4,000: 21
        // ticks; back, the diagonal, 5,656, then 721 milli-tiles at 4, 2,884: 18.
        var map = Grid(64);
        var reference = new PathReference(64, 64, map.Costs(ByFoot));
        using var sim = New(map: map);
        var look = Look.On(sim);
        var origin = look.Units()[0].At;
        var near = new Position(origin.X + 400, origin.Y - 400);
        var far = new Position(origin.X + 2_000, origin.Y + 1_000);
        Assert.Equal((5L, 5L), Watched(sim, look, map, reference, near)); // 566 milli-tiles at 4, 2,264

        var there = Watched(sim, look, map, reference, far);
        var back = Watched(sim, look, map, reference, near);

        Assert.Equal(((21L, 21L), (18L, 18L)), (there, back));
    }

    // Grass, dirt and rock mixed tile by tile, about half, a third and a sixth: routes that cost alike are many.
    private static string Mixed(int x, int y) =>
        ((((uint)((x * 73_856_093) ^ (y * 19_349_663)) * 2_654_435_761u) >> 16) % 10) switch
        {
            < 5 => "grass",
            < 8 => "dirt",
            _ => "rock",
        };

    // Pairs of points drawn anywhere on their tiles, tiles a route joins on mixed terrain, with `walk` given unit 1
    // of a new sim on that map, the reference and the pair: 60 draws, those on two tiles.
    private static void Pairs(Action<Sim, Look, MessyMap, PathReference, Position, Position> walk)
    {
        var map = Map(64, Mixed);
        var reference = new PathReference(64, 64, map.Costs(ByFoot));
        using var sim = New(map: map);
        var look = Look.On(sim);
        var origin = look.Units()[0].At;
        var random = new Random(3); // a test's draw, outside the sim
        Position Point()
        {
            while (true)
            {
                var point = new Position(origin.X - 4_000 + random.Next(9_000), origin.Y - 4_000 + random.Next(9_000));
                if (reference.Cost(TileOf(map, origin), TileOf(map, point)) >= 0)
                    return point;
            }
        }
        var pairs = 0;
        for (var pair = 0; pair < 60; pair++)
        {
            var (from, to) = (Point(), Point());
            if (TileOf(map, from) == TileOf(map, to))
                continue;
            walk(sim, look, map, reference, from, to);
            pairs++;
        }
        Assert.True(pairs > 50, $"{pairs} pairs");
    }

    [Fact]
    public void Between_off_centre_points_a_walk_takes_what_its_route_and_its_ends_lengths_say_at_their_pace()
    {
        // Each walk, there and back, arrives on the tick its route's cost and its off-centre ends' lengths at their
        // pace say, at 500 a tick, and never moves faster than its step's pace.
        Pairs(
            static (sim, look, map, reference, from, to) =>
            {
                Watched(sim, look, map, reference, from);
                var there = Watched(sim, look, map, reference, to);
                var back = Watched(sim, look, map, reference, from);
                Assert.Equal((there.Expected, back.Expected), (there.Ticks, back.Ticks));
            }
        );
    }

    [Fact]
    public void Between_tile_centres_a_walk_takes_twice_the_routes_cost_and_the_way_back_as_long()
    {
        // The same pairs' tiles, centre to centre: cheapest is exactly fastest, whichever route the search gives.
        Pairs(
            static (sim, look, map, reference, from, to) =>
            {
                Position Centre(Position point) => MessyMap.Centre(point.X / 1000, point.Y / 1000);
                var ticks = ((2 * reference.Cost(TileOf(map, from), TileOf(map, to))) + 499) / 500;
                Watched(sim, look, map, reference, Centre(from));
                var there = Watched(sim, look, map, reference, Centre(to));
                var back = Watched(sim, look, map, reference, Centre(from));
                Assert.Equal((ticks, ticks), (there.Ticks, back.Ticks));
            }
        );
    }

    private static long Squared(Position a, Position b) =>
        ((long)(a.X - b.X) * (a.X - b.X)) + ((long)(a.Y - b.Y) * (a.Y - b.Y));

    // The tick unit 1, sent to `to` from its start before tick 1, stands on it, on `map`: the order given once, or
    // again before every tick.
    private static int Arrives(MessyMap map, Func<Position, Position> to, bool everyTick)
    {
        using var sim = New(map: map);
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var goal = to(origin);
        for (var tick = 1; tick <= 5_000; tick++)
        {
            if (tick == 1 || everyTick)
                sim.Send(0, new MoveUnit(unit, goal));
            sim.Step();
            if (look.Units()[0].At == goal)
                return tick;
        }
        return -1;
    }

    [Theory]
    [InlineData(true, 76)] // 4,000 twice, 6,000 onto the dirt and 8,000 three times: 38,000
    [InlineData(false, 68)] // 8,000 twice, 6,000 onto the grass and 4,000 three times: 34,000
    public void An_order_given_again_every_tick_across_a_change_of_terrain_arrives_when_one_order_does(
        bool grassFirst,
        int ticks
    )
    {
        // Grass up to the start's column and two more, dirt from there, or the other way round; sent 6 tiles along
        // the row. An order given again mid-step lets the unit walk the step out at its own effort, so a player
        // clicking each tick arrives neither sooner nor later than one who clicked once.
        using var probe = New(map: Grid(64));
        var column = Look.On(probe).Units()[0].At.X / 1000;
        var map = Map(64, (x, _) => (x < column + 3) == grassFirst ? "grass" : "dirt");

        Assert.Equal(ticks, Arrives(map, static p => p with { X = p.X + 6_000 }, everyTick: false));
        Assert.Equal(ticks, Arrives(map, static p => p with { X = p.X + 6_000 }, everyTick: true));
    }

    [Fact]
    public void An_order_given_again_every_tick_at_a_turn_arrives_when_one_order_does()
    {
        // The long walk: 8 diagonal steps then 16 straight ones, 218.5 ticks, asked again from each step's end.
        Assert.Equal(219, Arrives(Grid(64), static p => new Position(p.X - 24_000, p.Y + 8_000), everyTick: false));
        Assert.Equal(219, Arrives(Grid(64), static p => new Position(p.X - 24_000, p.Y + 8_000), everyTick: true));
    }

    [Fact]
    public void An_order_mid_step_walks_the_step_out_at_its_effort_then_takes_the_new_route_from_its_end()
    {
        // On grass, a tick into a step east, 3,500 of its 4,000 left: sent 2 tiles west, it walks on east to the
        // step's end, 7 ticks, then back 3 steps, 12,000, 24 ticks.
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 5_000 }));
        sim.Step();
        var west = origin with { X = origin.X - 2_000 };
        sim.Send(0, new MoveUnit(unit, west));

        var path = new List<Position>();
        for (var tick = 0; tick < 31; tick++)
        {
            sim.Step();
            path.Add(look.Units()[0].At);
        }

        Assert.Equal(origin with { X = origin.X + 1_000 }, path[6]); // on the step's end on its 7th tick, not before
        Assert.True(path[5].X < origin.X + 1_000);
        Assert.Equal(west, path[^1]);
        Assert.NotEqual(west, path[^2]);
        Assert.Equal(west, look.Units()[0].Walk.Goal);
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void An_order_on_a_tiles_centre_at_the_very_start_of_a_step_sets_off_from_there()
    {
        // On grass, 8 ticks into a walk east: exactly on the next tile's centre, its tick spent, the step after it
        // set and none of it walked. Sent back west, it has no step to walk out: 2 steps, 16 ticks.
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 5_000 }));
        for (var tick = 0; tick < 8; tick++)
            sim.Step();
        var (_, at, walking) = look.Units()[0];
        Assert.Equal((origin with { X = origin.X + 1_000 }, 4_000, 4_000), (at, walking.Left, walking.Effort));

        Assert.Equal(16, Trip(sim, look, origin with { X = origin.X - 1_000 }));
    }

    // The tick unit 1 of a new sim on `map`, sent from its start to `to` before tick 1, stands on it; -1 past 5,000.
    // Its start, and the route's cost as the reference counts it from its tile to the goal's.
    private static (int Ticks, Position From, long Cost) Arrival(MessyMap map, Func<Position, Position> to)
    {
        using var sim = New(map: map);
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var goal = to(origin);
        sim.Send(0, new MoveUnit(unit, goal));
        var reference = new PathReference(map.Size, map.Size, map.Costs(ByFoot));
        var cost = reference.Cost(TileOf(map, origin), TileOf(map, goal));
        for (var tick = 1; tick <= 5_000; tick++)
        {
            sim.Step();
            if (look.Units()[0].At == goal)
                return (tick, origin, cost);
        }
        return (-1, origin, cost);
    }

    // A 64-tile grass map with walls of rock south of where unit 1 starts, each with one gap, at the other end from the
    // last: a route 10 tiles south zigzags through them, turning at every gap.
    internal static MessyMap Zigzag()
    {
        using var probe = New(map: Grid(64));
        var start = Look.On(probe).Units()[0].At;
        int sx = start.X / 1000,
            sy = start.Y / 1000;
        return Grid(
            64,
            (x, y) =>
                y > sy
                && y < sy + 10
                && (y - sy) % 2 == 0
                && x >= sx - 6
                && x <= sx + 6
                && x != ((y - sy) % 4 == 0 ? sx - 6 : sx + 6)
        );
    }

    [Fact]
    public void A_route_with_several_waypoints_loses_no_time_at_the_turns()
    {
        // Walls of rock across the way, each with one gap, at the other end from the last: the route zigzags through
        // them, turning at every gap. Centre to centre, its effort is twice its cost, and what a leg leaves of a tick
        // goes on into the next: it arrives at the tick that says, whatever number of turns.
        var map = Zigzag();

        var (ticks, from, cost) = Arrival(map, static p => p with { Y = p.Y + 10_000 });

        Assert.Equal((cost * 2 + 499) / 500, ticks); // 500 effort a tick, the last one's rest let go
        // The unit's own waypoints: the route turned at least once for each wall.
        var (_, route, _, rejected) = Sent(map, static p => p with { Y = p.Y + 10_000 });
        Assert.Empty(rejected);
        Assert.True(route.Count >= 6, $"{route.Count} waypoints from {from}");
    }

    [Fact]
    public void A_diagonal_step_between_two_dear_side_tiles_is_paced_as_the_search_costs_it()
    {
        // One diagonal step north-east from the start, the two tiles beside it dirt: the search costs it its four
        // tiles, 1, 1, 2 and 2, times 707, 4,242, cheaper than by a side tile, 6,000, or round them. The walk spends
        // it as 1,414 milli-tiles at 6 effort each, 8,484: 17 ticks at 500, where its two tiles alone would say 12.
        using var probe = New(map: Grid(64));
        var start = Look.On(probe).Units()[0].At;
        int sx = start.X / 1000,
            sy = start.Y / 1000;
        var map = Map(64, (x, y) => (x, y) == (sx + 1, sy) || (x, y) == (sx, sy - 1) ? "dirt" : "grass");
        var reference = new PathReference(64, 64, map.Costs(ByFoot));

        var (ticks, _, cost) = Arrival(map, static p => new Position(p.X + 1_000, p.Y - 1_000));

        Assert.Equal(6L * 707, cost);
        Assert.Equal(reference.StepCost(sx, sy, 1, -1), cost); // one step: the diagonal itself
        Assert.Equal(17, ticks);
    }

    [Fact]
    public void A_unit_sent_mid_step_to_where_it_stands_walks_its_step_out_then_back_and_stands_with_nothing_left()
    {
        // On dirt a goblin's tick is 62.5 milli-tiles of a step of 8,000 effort, rounded to 62. Sent there to the very
        // point, it walks its step out first, 7,500, 15 ticks, then the step back onto its tile, 8,000, 16 more; and
        // there, sent to where it stands again, it holds what any standing unit does, at once.
        using var sim = New(map: Map(64, static (_, _) => "dirt"));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 5_000 }));
        sim.Step();
        var (_, at, walking) = look.Units()[0];
        Assert.Equal((origin.X + 62, 7_500), (at.X, walking.Left));

        sim.Send(0, new MoveUnit(unit, at));
        for (var tick = 0; tick < 15; tick++)
            sim.Step();
        Assert.Equal(origin with { X = origin.X + 1_000 }, look.Units()[0].At); // the step's end, on the tick it said
        for (var tick = 0; tick < 15; tick++)
            sim.Step();
        Assert.NotEqual(at, look.Units()[0].At);
        sim.Step();
        Assert.Equal((at, Walking.Standing(at)), (look.Units()[0].At, look.Units()[0].Walk));

        sim.Send(0, new MoveUnit(unit, at));
        sim.Step();
        Assert.Equal((at, Walking.Standing(at)), (look.Units()[0].At, look.Units()[0].Walk));
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void An_unreachable_goal_is_refused_and_the_unit_goes_on_as_it_was()
    {
        // An island of grass walled in by water, east of the centre: its tiles are walked on, and no route leads there.
        var map = Map(
            64,
            static (x, y) =>
                x is >= 44 and <= 50 && y is >= 28 and <= 34 && (x is 44 or 50 || y is 28 or 34) ? "water" : "grass"
        );
        using var sim = New(map: map);
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var island = new Position(47_300, 31_800);

        // Standing still: refused, and it stays.
        sim.Send(0, new MoveUnit(unit, island));
        sim.Step();
        Assert.Equal([new CommandRejected(0, 1, (int)MoveRefusal.Unreachable)], look.Rejected);
        Assert.Equal(
            (origin, origin, origin),
            (look.Units()[0].At, look.Units()[0].Walk.Goal, look.Units()[0].Walk.Next)
        );

        // Walking somewhere else: refused, and it walks on where it was going.
        var west = origin with
        {
            X = origin.X - 6_000,
        };
        sim.Send(0, new MoveUnit(unit, west));
        sim.Step();
        sim.Send(0, new MoveUnit(unit, island));
        for (var tick = 0; tick < 60; tick++)
            sim.Step();
        Assert.Equal(
            [
                new CommandRejected(0, 1, (int)MoveRefusal.Unreachable),
                new CommandRejected(0, 3, (int)MoveRefusal.Unreachable),
            ],
            look.Rejected
        );
        Assert.Equal((west, west), (look.Units()[0].At, look.Units()[0].Walk.Goal));
    }

    [Fact]
    public void An_order_refused_for_its_route_replaces_the_units_earlier_ones_of_the_tick_which_arent_rejected()
    {
        var map = Map(
            64,
            static (x, y) =>
                x is >= 44 and <= 50 && y is >= 28 and <= 34 && (x is 44 or 50 || y is 28 or 34) ? "water" : "grass"
        );
        using var sim = New(map: map);
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var (other, otherOrigin, _) = look.Units()[1];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X - 2_000 })); // replaced by the next, as ever
        sim.Send(0, new MoveUnit(unit, new Position(47_300, 31_800))); // the last: the one looked at, and refused
        sim.Send(0, new MoveUnit(other, otherOrigin with { Y = otherOrigin.Y - 2_000 }));
        sim.Send(1, new MoveUnit(default, origin)); // no such unit

        sim.Step();

        // In the order they ran, whatever refused each.
        Assert.Equal(
            [
                new CommandRejected(0, 2, (int)MoveRefusal.Unreachable),
                new CommandRejected(1, 1, (int)MoveRefusal.NoSuchUnit),
            ],
            look.Rejected
        );
        Assert.Equal(origin, look.Units()[0].Walk.Goal);
        Assert.Equal(otherOrigin with { Y = otherOrigin.Y - 2_000 }, look.Units()[1].Walk.Goal);
    }

    // Messy's data with a unit that isn't mobile, beside one that is.
    private const string Still = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 8 }
        terrains:
          types:
            grass: { cost: { walk: 1 } }
            dirt: { cost: { walk: 2 } }
            water: { cost: {} }
            rock: { cost: {} }
        families: { types: { folk: { traits: {} } } }
        factions: { types: { band: { is: folk, recruits: { walker: 1, sitter: 1 }, traits: {} } } }
        units:
          types:
            walker: { is: band, traits: { mobile: { speed: 2.5 } } }
            sitter: { is: band, traits: {} }
        """;

    // `text` loaded as a data folder of one file.
    internal static DataLoad LoadText(string text)
    {
        var folder = Directory.CreateTempSubdirectory("messy-movement-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "messy.yaml"), text);
            return GameData.LoadFolder(folder.FullName, LoumGame.Definition, folder.FullName);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static GameData Load(string text)
    {
        var load = LoadText(text);
        return load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
    }

    [Fact]
    public void An_order_for_a_unit_that_isnt_mobile_is_rejected()
    {
        var data = Load(Still);
        var factions = new HashSet<Id<FactionEntry>> { data.Find<FactionEntry>("band") };
        using var sim = new Sim(1, data, MessyStart.Of(data, factions), 1);
        MessySystems.Add(sim, data);
        var look = Look.On(sim);
        var walker = look.Units().AsValueEnumerable().Single().Id; // the sitter has no position
        var sitter = Ids(sim).AsValueEnumerable().Single(id => id != walker);

        sim.Send(0, new MoveUnit(walker, look.Units()[0].At)); // where it stands: given, and nothing to walk
        sim.Send(0, new MoveUnit(sitter, new Position(1_000, 1_000)));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 2, (int)MoveRefusal.NotMobile)], look.Rejected);
    }

    // Two kinds of movement: a walker and a swimmer, and a shore both cross. The generator's four terrains are
    // there for `check`; the tests give exact maps.
    private const string TwoKinds = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 8 }
        terrains:
          types:
            grass: { cost: { walk: 1 } }
            dirt: { cost: { walk: 2 } }
            water: { cost: { swim: 2 } }
            rock: { cost: {} }
            shore: { cost: { walk: 1, swim: 1 } }
        families: { types: { folk: { traits: {} } } }
        factions: { types: { band: { is: folk, recruits: { walker: 1, swimmer: 1 }, traits: {} } } }
        units:
          types:
            walker: { is: band, traits: { mobile: { speed: 2.5 } } }
            swimmer: { is: band, traits: { mobile: { speed: 2.5, moves: swim } } }
        """;

    // The data of the two kinds, its shore written as `shore` says, and its one faction to start with.
    internal static (GameData Data, HashSet<Id<FactionEntry>> Factions) TwoKindsData(
        string shore = "shore: { cost: { walk: 1, swim: 1 } }"
    )
    {
        var data = Load(TwoKinds.Replace("shore: { cost: { walk: 1, swim: 1 } }", shore, StringComparison.Ordinal));
        return (data, [data.Find<FactionEntry>("band")]);
    }

    // A sim of the two kinds on `terrain`'s map, 16 tiles a side: the walker and the swimmer, by their moves.
    private static Sim NewTwoKinds(Func<int, int, string> terrain, out Look look, out MessyMap map)
    {
        var (data, factions) = TwoKindsData();
        var sim = new Sim(1, data, MessyStart.Of(data, factions), 1);
        map = Map(16, terrain, MessyTerrains.Of(data));
        MessySystems.Add(sim, map);
        look = Look.On(sim);
        return sim;
    }

    [Fact]
    public void A_kind_of_movement_a_terrain_doesnt_list_cant_cross_it()
    {
        // A pond in grass with a row of shore under it, where the two units start: the only tiles both cross.
        using var sim = NewTwoKinds(
            static (x, y) =>
                y == 8 && x is >= 5 and <= 10 ? "shore"
                : y is >= 4 and <= 7 && x is >= 5 and <= 10 ? "water"
                : "grass",
            out var look,
            out var map
        );
        var terrains = map.Terrains;
        Assert.Equal(["swim", "walk"], terrains.Moves); // in ordinal order, whatever order the terrains list them in
        int swim = terrains.Kind("swim"),
            walk = terrains.Kind("walk");
        Assert.Equal((2, 0), (map.Cost(swim, 6, 5), map.Cost(walk, 6, 5))); // water
        Assert.Equal((0, 1), (map.Cost(swim, 1, 1), map.Cost(walk, 1, 1))); // grass
        Assert.Equal((1, 1), (map.Cost(swim, 6, 8), map.Cost(walk, 6, 8))); // shore
        var units = look.Units();
        Assert.All(units, u => Assert.Equal("shore", terrains.Keys[map.At(u.At.X / 1000, u.At.Y / 1000)]));

        // Both sent to the same point of grass north of the pond, (7, 2): the walker goes there round the pond, never
        // on water; the swimmer can't stand on grass, and swims to the nearest water, (7, 4), never on grass.
        var point = new Position(7_500, 2_500);
        sim.Send(0, new MoveUnit(units[0].Id, point));
        sim.Send(0, new MoveUnit(units[1].Id, point));
        var stood = new List<string>[] { [], [] };
        for (var tick = 0; tick < 400; tick++)
        {
            sim.Step();
            for (var u = 0; u < 2; u++)
                stood[u].Add(terrains.Keys[map.At(look.Units()[u].At.X / 1000, look.Units()[u].At.Y / 1000)]);
        }

        Assert.Empty(look.Rejected);
        // Which is which, by where it ended: the spawn order isn't this test's to know.
        var walker = look.Units()[0].At == point ? 0 : 1;
        var swimmer = 1 - walker;
        Assert.Equal(point, look.Units()[walker].At);
        Assert.Equal(new Position(7_500, 4_000), look.Units()[swimmer].At); // the nearest point of the nearest water
        Assert.DoesNotContain("water", stood[walker]);
        Assert.Contains("grass", stood[walker]);
        Assert.DoesNotContain("grass", stood[swimmer]);
        Assert.Contains("water", stood[swimmer]);
    }

    [Fact]
    public void Units_of_two_kinds_start_on_tiles_both_cross()
    {
        using var sim = NewTwoKinds(
            static (x, y) =>
                (x, y) is (2, 3) or (13, 12) ? "shore"
                : x < 8 ? "grass"
                : "water",
            out var look,
            out _
        );

        // Far from the centre, and the only two: the grass and the water all round are one kind's alone.
        Assert.Equal(
            [new Position(2_500, 3_500), new Position(13_500, 12_500)],
            look.Units().AsValueEnumerable().Select(static u => u.At).OrderBy(static at => at.X).ToArray()
        );
    }

    [Fact]
    public void A_map_with_too_few_tiles_every_kind_crosses_is_refused()
    {
        var data = Load(TwoKinds);
        var factions = new HashSet<Id<FactionEntry>> { data.Find<FactionEntry>("band") };
        using var sim = new Sim(1, data, MessyStart.Of(data, factions), 1);
        var terrains = MessyTerrains.Of(data);

        var error = Assert.Throws<InvalidOperationException>(() =>
            MessySystems.Add(
                sim,
                Map(
                    16,
                    static (x, y) =>
                        (x, y) == (2, 3) ? "shore"
                        : x < 8 ? "grass"
                        : "water",
                    terrains
                )
            )
        );

        Assert.StartsWith("The map has 1 walkable tiles for 2 units", error.Message);
    }

    // Every unit's id, mobile or not.
    internal static List<SimId> Ids(Sim sim)
    {
        Ids? ids = null;
        sim.Watch(setup => ids = new Ids(setup));
        return ids!.All; // !: Watch ran the factory
    }

    [Fact]
    public void A_speed_that_isnt_whole_milli_tiles_a_tick_is_an_error()
    {
        var load = LoadText(Still.Replace("speed: 2.5", "speed: 0.01", StringComparison.Ordinal));

        Assert.Null(load.Data);
        Assert.Contains(
            load.Diagnostics,
            static d =>
                d.Message.Contains(
                    "tiles per second that converts to whole milli-tiles per tick",
                    StringComparison.Ordinal
                )
        );
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1000")]
    [InlineData("-1")]
    public void A_speed_not_strictly_between_0_and_1000_tiles_a_second_is_an_error(string speed)
    {
        var load = LoadText(Still.Replace("speed: 2.5", $"speed: {speed}", StringComparison.Ordinal));

        Assert.Null(load.Data);
        Assert.Contains(load.Diagnostics, static d => d.Message.StartsWith("`speed` is ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(2_048, true)]
    [InlineData(2_049, false)]
    [InlineData(32_768, false)]
    public void A_map_size_past_what_its_grids_fit_in_is_an_error(int size, bool fits)
    {
        // About 90 bytes a tile for each kind of movement in use: 2,048 a side is about 360 MB a kind.
        var load = LoadText(Still.Replace("map: { size: 8 }", $"map: {{ size: {size} }}", StringComparison.Ordinal));

        Assert.Equal(fits, load.Data is not null);
        Assert.Equal(
            !fits,
            load.Diagnostics.AsValueEnumerable()
                .Any(static d => d.Message.StartsWith("`size` is ", StringComparison.Ordinal))
        );
    }

    [Fact]
    public void A_speed_bakes_to_milli_tiles_a_tick()
    {
        var data = Load(Still.Replace("speed: 2.5", "speed: 1.5", StringComparison.Ordinal));
        var factions = new HashSet<Id<FactionEntry>> { data.Find<FactionEntry>("band") };
        using var sim = new Sim(1, data, MessyStart.Of(data, factions), 1);
        MessySystems.Add(sim, Map(8, static (_, _) => "grass", MessyTerrains.Of(data))); // all grass: the point isn't moved
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X - 3_000 }));

        sim.Step();

        Assert.Equal(75, origin.X - look.Units()[0].At.X); // 1.5 × 1000 / 20
    }

    [Fact]
    public void A_distance_is_rounded_to_the_nearest_milli_tile()
    {
        Assert.Equal(0, Walking.Rounded(0));
        Assert.Equal(1, Walking.Rounded(2)); // 1.41
        Assert.Equal(2, Walking.Rounded(3)); // 1.73
        Assert.Equal(2, Walking.Rounded(6)); // 2.45
        Assert.Equal(3, Walking.Rounded(7)); // 2.65
        Assert.Equal(7_726, Walking.Rounded((7_321L * 7_321) + (2_468L * 2_468))); // 7,725.8
    }

    [Fact]
    public void The_integer_square_root_is_floored()
    {
        Assert.Equal(0, Walking.SquareRoot(0));
        Assert.Equal(1, Walking.SquareRoot(1));
        Assert.Equal(1, Walking.SquareRoot(3));
        Assert.Equal(2, Walking.SquareRoot(4));
        Assert.Equal(46_340, Walking.SquareRoot(2_147_483_647));
        Assert.Equal(3_037_000_499, Walking.SquareRoot(long.MaxValue));
        for (var n = 0L; n < 10_000; n++)
        {
            var root = Walking.SquareRoot(n);
            Assert.True(root * root <= n && (root + 1) * (root + 1) > n, $"{n}");
        }
    }

    [Fact]
    public void A_sim_ticks_alike_at_one_and_four_threads_with_units_walking()
    {
        using var one = Walked(threads: 1);
        using var four = Walked(threads: 4);

        for (var tick = 0; tick < 200; tick++)
        {
            one.Step();
            four.Step();
            Assert.Equal(one.Checksum(), four.Checksum());
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void The_route_of_a_seed_is_the_same_on_every_build_and_at_any_number_of_threads(int threads)
    {
        // Seed 1's map and starts, unit 1 sent toward a corner: the waypoints it's given one after the other, and
        // the tick it arrives on, written here once and the same on every machine, build and number of threads.
        using var sim = New(out var map, threads: threads);
        var look = Look.On(sim);
        var reference = new PathReference(64, 64, map.Costs(ByFoot));
        var (unit, origin, _) = look.Units()[0];
        var goal = Reachable(map, reference, origin, 4, 5);
        sim.Send(0, new MoveUnit(unit, goal));

        var waypoints = new List<(int X, int Y)>();
        var ticks = 0;
        while (look.Units()[0].At != goal && ticks < 5_000)
        {
            sim.Step();
            ticks++;
            var next = look.Units()[0].Walk.Next;
            if (waypoints.Count == 0 || waypoints[^1] != (next.X / 1000, next.Y / 1000))
                waypoints.Add((next.X / 1000, next.Y / 1000));
        }

        Assert.Equal(ExpectedGoal, goal);
        Assert.Equal(ExpectedTicks, ticks);
        // Centre to centre, every step at the pace the search costs it: twice the route's cost, at 500 a tick.
        Assert.Equal((reference.Cost(TileOf(map, origin), TileOf(map, goal)) * 2 + 499) / 500, ticks);
        Assert.Equal(ExpectedWaypoints, waypoints);
    }

    private static readonly Position ExpectedGoal = new(4_500, 5_500);
    private const int ExpectedTicks = 426;

    // Tile by tile nearly all the way, the terrain changing at each: two diagonal jumps of two tiles among them.
    private static readonly (int X, int Y)[] ExpectedWaypoints =
    [
        (31, 32),
        (31, 31),
        (31, 30),
        (30, 29),
        (29, 28),
        (28, 28),
        (27, 28),
        (26, 28),
        (24, 26),
        (24, 25),
        (24, 24),
        (23, 24),
        (22, 24),
        (21, 24),
        (20, 23),
        (20, 22),
        (19, 21),
        (18, 21),
        (17, 20),
        (16, 19),
        (15, 18),
        (15, 17),
        (15, 16),
        (14, 15),
        (14, 14),
        (13, 13),
        (12, 12),
        (11, 11),
        (10, 10),
        (9, 9),
        (9, 8),
        (8, 7),
        (7, 7),
        (6, 7),
        (5, 6),
        (4, 5),
    ];

    // Every unit sent across the map before tick 1: the walks a save and a checksum meet.
    internal static Sim Walked(int threads, ulong seed = 1)
    {
        var sim = New(seed: seed, threads: threads);
        Send(sim, Ids(sim), 0);
        return sim;
    }

    private static readonly Position[] Corners =
    [
        new(1_500, 1_500),
        new(62_500, 1_500),
        new(62_500, 62_500),
        new(1_500, 62_500),
    ];

    // Each unit sent to a corner of a 64-tile map, by its place among `ids`, `turn` turning which.
    internal static void Send(Sim sim, List<SimId> ids, int turn)
    {
        for (var i = 0; i < ids.Count; i++)
            sim.Send(0, new MoveUnit(ids[i], Corners[(i + turn) % Corners.Length]));
    }
}

/// <summary>Every unit's id, read when the watcher is made: what a test sends orders to.</summary>
internal sealed class Ids : IWatcher
{
    public Ids(WatchSetup setup)
    {
        using var units = UnitIdsQuery.Build(setup.View);
        foreach (var chunk in units)
            All.AddRange(chunk.SimId);
        All.Sort();
    }

    public List<SimId> All { get; } = [];

    public void Watch(in Tick tick) { }
}

// Every unit's SimId.
[Loum.Ecs.Read<SimId>]
internal readonly partial struct UnitIdsQuery;

/// <summary>A tick of Messy's systems allocates nothing (CSharpRules X5, decision 49): the native counts are process-wide, so alone.</summary>
[Collection(MovementAllocations.Name)]
public sealed class MovementAllocationTests
{
    [Fact]
    public void A_tick_with_walkers_asking_for_waypoints_and_a_tick_with_no_command_allocate_nothing()
    {
        // The generated map: terrain changes tile by tile, so a walker asks for a waypoint at nearly every tile.
        using var sim = MovementTests.New(out var map);
        var look = MovementTests.Look.On(sim);
        var units = look.Units();
        // Two far points a route leads to, for each unit: sent to one, then the other, and back.
        var reference = new PathReference(map.Size, map.Size, map.Costs(map.Terrains.Kind("walk")));
        var goals = units
            .AsValueEnumerable()
            .Select(unit =>
                (
                    MovementTests.Reachable(map, reference, unit.At, 5, 6),
                    MovementTests.Reachable(map, reference, unit.At, 58, 57)
                )
            )
            .ToArray();
        void Send(int turn)
        {
            for (var i = 0; i < units.Length; i++)
                sim.Send(0, new MoveUnit(units[i].Id, turn % 2 == 0 ? goals[i].Item1 : goals[i].Item2));
        }
        var turn = 0;
        Send(turn); // the queue and the walk's scratch grown once
        sim.Step();
        var first = look.Units().AsValueEnumerable().Select(static u => u.Walk.Next).ToArray();

        var walking = Allocated.By(sim.Step, times: 100); // the units walking and asking their way, no command
        var asked = look.Units().AsValueEnumerable().Select(static u => u.Walk.Next).ToArray();
        var ordered = Allocated.By(
            () =>
            {
                Send(++turn); // six orders, each a search, then a tick that runs them
                sim.Step();
            },
            times: 100
        );

        Assert.Equal((0L, 0L, 0L), walking);
        Assert.Equal((0L, 0L, 0L), ordered);
        Assert.Empty(look.Rejected); // every order had its route
        // The walk did ask its way on in those ticks: every unit is on to another waypoint.
        for (var i = 0; i < first.Length; i++)
            Assert.NotEqual(first[i], asked[i]);
    }
}

/// <summary>Tests that read the process-wide native counts: xunit runs them alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MovementAllocations
{
    /// <summary>The name to give <c>[Collection]</c>.</summary>
    public const string Name = "Movement allocations";
}
