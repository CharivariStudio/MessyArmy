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
/// Movement m1 (decisions 374, 411, 412 and 416): the map, positions in milli-tiles, where units start, <c>MoveUnit</c>
/// and the straight walk, on the real data and on exact grids.
/// </summary>
public sealed class MovementTests
{
    private static GameData Data => GameDataFileTests.Data;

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
    internal static MessyMap Grid(int size, Func<int, int, bool>? blocked = null)
    {
        var tiles = new Terrain[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
                tiles[(y * size) + x] = blocked?.Invoke(x, y) == true ? Terrain.Rock : Terrain.Grass;
        }
        return new MessyMap(size, tiles);
    }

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
    public void The_generator_draws_every_terrain()
    {
        using var sim = New(out var map);

        Assert.Contains(Terrain.Rock, map.Tiles.ToArray());
        Assert.Contains(Terrain.Water, map.Tiles.ToArray());
        Assert.Contains(Terrain.Dirt, map.Tiles.ToArray());
        Assert.Contains(Terrain.Grass, map.Tiles.ToArray());
    }

    [Fact]
    public void A_map_reads_each_tile_and_refuses_one_off_it()
    {
        var map = Grid(4, static (x, y) => x == 3 && y == 1);

        Assert.Equal(Terrain.Rock, map.At(3, 1));
        Assert.Equal(Terrain.Grass, map.At(1, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.At(4, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.At(0, -1));
    }

    [Fact]
    public void Water_and_rock_block_grass_and_dirt_are_walked_on()
    {
        Assert.False(MessyMap.IsWalkable(Terrain.Water));
        Assert.False(MessyMap.IsWalkable(Terrain.Rock));
        Assert.True(MessyMap.IsWalkable(Terrain.Dirt));
        Assert.True(MessyMap.IsWalkable(Terrain.Grass));
    }

    [Fact]
    public void A_map_whose_tiles_arent_its_square_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MessyMap(2, new Terrain[3]));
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
            Assert.True(MessyMap.IsWalkable(map.At(at.X / 1000, at.Y / 1000)));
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

    // The walk to `to`, from unit 1's start, sent before tick 1: the ticks until it stands on `to`, -1 past 2,000.
    private static long TicksTo(Func<Position, Position> to, int threads, out Position arrived, out Position start)
    {
        using var sim = New(threads: threads, map: Grid(64));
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
    public void A_unit_arrives_exactly_on_the_point_at_the_tick_its_speed_says(int threads)
    {
        // A goblin, 2.5 tiles a second at 20 ticks: 125 milli-tiles a tick.
        Assert.Equal(40, TicksTo(static p => p with { X = p.X + 5_000 }, threads, out _, out _)); // 5,000 / 125
        Assert.Equal(40, TicksTo(static p => new Position(p.X - 3_000, p.Y + 4_000), threads, out _, out _));
        // 7,321 by -2,468: 7,725.8 milli-tiles, 61.8 ticks, so on the 62nd.
        Assert.Equal(
            62,
            TicksTo(static p => new Position(p.X + 7_321, p.Y - 2_468), threads, out var arrived, out var start)
        );
        Assert.Equal(new Position(start.X + 7_321, start.Y - 2_468), arrived);
        // A long walk: 25,298.2 milli-tiles, 202.4 ticks, so on the 203rd, no rounding added up on the way.
        Assert.Equal(203, TicksTo(static p => new Position(p.X - 24_000, p.Y + 8_000), threads, out _, out _));
    }

    [Fact]
    public void A_unit_walks_its_speed_along_the_straight_line_each_tick()
    {
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var goal = new Position(origin.X - 24_000, origin.Y + 8_000); // on the map from any start near the centre
        sim.Send(0, new MoveUnit(unit, goal));

        for (var tick = 1; tick <= 100; tick++)
        {
            sim.Step();
            var at = look.Units()[0].At;
            long dx = at.X - origin.X,
                dy = at.Y - origin.Y;
            var walked = Walking.SquareRoot((dx * dx) + (dy * dy));
            Assert.InRange(walked, (tick * 125) - 2, (tick * 125) + 2);
            // Within 5 milli-tiles of the line from the start to the goal, 3 × dy + dx == 0, its distance that over √10.
            Assert.InRange((3 * dy) + dx, -16, 16);
        }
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
        Grid(16, (x, y) => !open.AsValueEnumerable().Contains((x, y))).Reachable(point);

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

    // Messy's data with a unit that isn't mobile, beside one that is.
    private const string Still = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 8 }
        families: { types: { folk: { traits: {} } } }
        factions: { types: { band: { is: folk, recruits: { walker: 1, sitter: 1 }, traits: {} } } }
        units:
          types:
            walker: { is: band, traits: { mobile: { speed: 2.5 } } }
            sitter: { is: band, traits: {} }
        """;

    // `text` loaded as a data folder of one file.
    private static DataLoad LoadText(string text)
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

    private static GameData Load(string text) => LoadText(text).Data!; // !: the test's data has no error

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

        sim.Send(0, new MoveUnit(walker, new Position(1_000, 1_000)));
        sim.Send(0, new MoveUnit(sitter, new Position(1_000, 1_000)));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 2, (int)MoveRefusal.NotMobile)], look.Rejected);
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

    [Fact]
    public void A_speed_bakes_to_milli_tiles_a_tick()
    {
        var data = Load(Still.Replace("speed: 2.5", "speed: 1.5", StringComparison.Ordinal));
        var factions = new HashSet<Id<FactionEntry>> { data.Find<FactionEntry>("band") };
        using var sim = new Sim(1, data, MessyStart.Of(data, factions), 1);
        MessySystems.Add(sim, Grid(8)); // all grass: the point isn't moved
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
    public void A_tick_with_walkers_and_a_tick_with_no_command_allocate_nothing()
    {
        using var sim = MovementTests.New(map: MovementTests.Grid(64));
        var ids = MovementTests.Ids(sim);
        var turn = 0;
        MovementTests.Send(sim, ids, turn); // the queue and the walk's scratch grown once

        var walking = Allocated.By(sim.Step, times: 100); // the units walking, no command
        var ordered = Allocated.By(
            () =>
            {
                MovementTests.Send(sim, ids, ++turn); // six orders, then a tick that runs them
                sim.Step();
            },
            times: 100
        );

        Assert.Equal((0L, 0L, 0L), walking);
        Assert.Equal((0L, 0L, 0L), ordered);
    }
}

/// <summary>Tests that read the process-wide native counts: xunit runs them alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MovementAllocations
{
    /// <summary>The name to give <c>[Collection]</c>.</summary>
    public const string Name = "Movement allocations";
}
