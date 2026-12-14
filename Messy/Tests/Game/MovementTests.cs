using System.Text.RegularExpressions;
using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Game.Systems;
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
public sealed partial class MovementTests
{
    // The real data with its units as points (#213): these tests are of a point's walk, under either search; bodies
    // are BodyTests' and RealDataBodyTests'.
    private static GameData Data => GameDataFileTests.Points;

    /// <summary>The real data's terrains: grass, dirt, water and rock, and the one kind of movement, walk, as a point.</summary>
    internal static readonly MessyTerrains Terrains = MessyTerrains.Of(Data);

    private static readonly int ByFoot = Terrains.Kind("walk");

    /// <summary>
    /// Decision 415's k: an order's first waypoint comes that many ticks after the order runs, so a unit standing
    /// sets off that much later, and arrives that much later than its route's effort says.
    /// </summary>
    internal const int Delay = MovementSystem.SearchDelay;

    /// <summary>
    /// A seed whose start puts unit 1 on the start's easternmost tile, (34, 32), on an open 64-tile grid, every other
    /// unit west of it: a test map that changes tiles east of unit 1 changes none of the start's tiles, so unit 1
    /// starts there on that map too and no other unit stands in the way (#354, after the systems' rename reseeded the
    /// start: seed 1's unit 1 starts on the westernmost).
    /// </summary>
    internal const ulong EastSeed = 5;

    /// <summary><paramref name="ticks"/> ticks of <paramref name="sim"/>.</summary>
    internal static void Steps(Sim sim, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
            sim.Step();
    }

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
            foreach (var chunk in _units.Chunks)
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

    // The real data's start, Messy's systems added: on the generated map, or on `map`; a waypoint coming `delay`
    // ticks after it's asked, the game's own when none is said; `workers` path workers, one less than the threads
    // unless said, so a sim of one thread searches on its own thread (decision 415); on `map`, turns cut as `cuts`
    // says, the data's way unless said (decision 469), and wrapped round the corners they bend at unless `wraps` says
    // not, on arcs of `radius` (decision 470).
    internal static Sim New(
        ulong seed = 1,
        int threads = 1,
        MessyMap? map = null,
        int delay = Delay,
        int workers = -1,
        Search search = Search.Mosaic,
        TurnCuts? cuts = null,
        bool wraps = true,
        int radius = 0
    ) => New(out _, seed, threads, map, delay, workers, search, cuts, wraps, radius);

    internal static Sim New(
        out MessyMap made,
        ulong seed = 1,
        int threads = 1,
        MessyMap? map = null,
        int delay = Delay,
        int workers = -1,
        Search search = Search.Mosaic,
        TurnCuts? cuts = null,
        bool wraps = true,
        int radius = 0
    )
    {
        if (map is null && cuts is not null)
            throw new ArgumentException("Cuts need a map: the data's are its own `map:` settings.", nameof(cuts));
        if (map is null && (!wraps || radius != 0))
            throw new ArgumentException("A wrap's switch and radius are a test map's.", nameof(wraps));
        // Split from 4 rows a worker past one thread, so Loum's passes split even this small world.
        var sim = SimColumns.NewSplit(
            seed,
            Data,
            MessyStart.Of(Data, Picks),
            threads,
            rowsPerWorker: 4,
            pathWorkers: workers < 0 ? threads - 1 : workers
        );
        // Decision 433: the Mosaic unless a test says JPSW, as the game.
        made = map is null
            ? MessySystems.Add(sim, Data, delay, search)
            : MessySystems.Add(sim, map, delay, search, cuts: cuts, wraps: wraps, radius: radius);
        return sim;
    }

    [Fact]
    public void The_east_seed_starts_unit_1_east_of_every_other_unit_on_open_grass()
    {
        using var sim = New(seed: EastSeed, map: Grid(64));
        var units = Look.On(sim).Units();

        Assert.Equal(MessyMap.Centre(34, 32), units[0].At);
        Assert.All(units[1..], static unit => Assert.True(unit.At.X < 34_000, $"Unit {unit.Id} at {unit.At}."));
    }

    // The effort the walk prices the straight line from `from` to `to` at, for a walker on `map`: -1 when it isn't
    // open to one (a tile it can't cross, or such a tile's corner or edge).
    internal static long Line(MessyMap map, Position from, Position to) =>
        MovementSystem.Straight(map, map.Terrains.Kind(MessyTerrains.Walk), from, to, out var effort) ? effort : -1;

    // What a walker on `map` taking `next` at `from` on its way to `goal` pulled straight across (decision 420's
    // note): the route's legs from `from` to `next`, priced as the walk prices a line, the first straight from `from`
    // to the route's first turn, or, when that line isn't open, through the centre of `from`'s tile first. Fails when
    // `next` is no turn of the route, nor that centre, nor the goal on its tile. With `next` the goal, the whole
    // route unpulled.
    internal static long Legs(MessyMap map, Map ways, Position from, Position next, Position goal)
    {
        var candidates = Route(map, ways, from, goal);
        var count = candidates.Count;
        Assert.True(count > 0, $"No route from {from} to {goal}.");
        if (count > 1 && Line(map, from, candidates[0]) < 0)
            candidates.Insert(0, MessyMap.Centre(from.X / 1000, from.Y / 1000));
        var at = from;
        long legs = 0;
        foreach (var candidate in candidates)
        {
            var leg = Line(map, at, candidate);
            Assert.True(leg >= 0, $"The route's leg from {at} to {candidate} isn't open to a walker.");
            legs += leg;
            if (candidate == next)
                return legs;
            at = candidate;
        }
        throw new InvalidOperationException(
            $"{next} is no turn of the route from {from} to {goal}: {string.Join(", ", candidates)}."
        );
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
        // step is 4,000 and a diagonal one 5,656 (1,414 milli-tiles at 4). Its first waypoint comes `Delay` ticks
        // after the order runs (decision 415), and it sets off then.
        Assert.Equal(Delay + 40, TicksTo(static p => p with { X = p.X + 5_000 }, threads, out _, out _)); // 20,000 / 500
        // 3 tiles across and 4 down: the route's 3 diagonal steps and a straight one, 20,968, pulled to the straight
        // line (decision 420's note), 5,000 milli-tiles at 4, 20,000: 40 ticks.
        Assert.Equal(Delay + 40, TicksTo(static p => new Position(p.X - 3_000, p.Y + 4_000), threads, out _, out _));
        // 7,321 by -2,468, to a point off its tile's centre: the line, 7,726 milli-tiles at 4 stretch by stretch,
        // 30,904, where the route's steps were 32,916: 61.8 ticks, no rounding added up.
        Assert.Equal(
            Delay + 62,
            TicksTo(static p => new Position(p.X + 7_321, p.Y - 2_468), threads, out var arrived, out var start)
        );
        Assert.Equal(new Position(start.X + 7_321, start.Y - 2_468), arrived);
        // A long walk: 25,298 milli-tiles straight at 4, 101,193, where 8 diagonal steps and 16 straight ones were
        // 109,248: 202.4 ticks.
        Assert.Equal(Delay + 203, TicksTo(static p => new Position(p.X - 24_000, p.Y + 8_000), threads, out _, out _));
    }

    [Fact]
    public void A_unit_walks_its_speed_each_tick_along_the_straight_line_to_its_goal()
    {
        // 24 tiles west and 8 south on open grass: the route's 8 diagonal steps and 16 straight ones, pulled to the
        // one line (decision 420's note), walked at 125 milli-tiles a tick, give or take the milli-tile each stretch's
        // end is rounded to, never off the line by more, and ending exactly on the goal, the last tick's rest let go.
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var goal = new Position(origin.X - 24_000, origin.Y + 8_000); // on the map from any start near the centre
        sim.Send(0, new MoveUnit(unit, goal));
        // Decision 415: it stands where it is until its first waypoint comes, `Delay` ticks after the order ran.
        for (var tick = 1; tick <= Delay; tick++)
        {
            sim.Step();
            Assert.Equal(
                (origin, origin, goal),
                (look.Units()[0].At, look.Units()[0].Walk.Next, look.Units()[0].Walk.Goal)
            );
        }

        var before = origin;
        for (var tick = 1; tick <= 203; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            long dx = at.X - before.X,
                dy = at.Y - before.Y;
            var walked = MovementSystem.SquareRoot((dx * dx) + (dy * dy));
            Assert.Equal(goal, walk.Next); // the goal itself, the one leg
            // On the line, x = -3 y, give or take the rounding of each stretch's end and of the position.
            Assert.InRange(Math.Abs((at.X - origin.X) + (3 * (at.Y - origin.Y))), 0, 12);
            if (tick < 203)
                Assert.InRange(walked, 123, 127);
            else
                Assert.InRange(walked, 1, 125); // the last tick ends on the goal
            before = at;
        }
        Assert.Equal(goal, before);
        Assert.Equal(MovementSystem.Standing(goal), look.Units()[0].Walk);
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
        Assert.Equal((corner, origin), (look.Units()[0].Walk.Goal, look.Units()[0].Walk.Next)); // asked, and waiting
        Steps(sim, Delay);
        Assert.Equal((corner, corner), (look.Units()[0].Walk.Goal, look.Units()[0].Walk.Next)); // the last leg, as it comes
        Steps(sim, 5);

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

    // At 4 threads with 4 path workers too (#108): the walk's pass is one loop since m3b, never split over the
    // workers, so its rejections come in the orders' order at any number of threads.
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_points_rejections_come_as_the_orders_run_then_a_units_after_the_walks_pass(int threads)
    {
        using var sim = New(threads: threads, map: Grid(64), workers: 4);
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
    public void A_point_on_a_blocked_tile_goes_to_the_walkable_tile_nearest_the_point_ties_to_the_lower_row()
    {
        // Decision 416's note (#108): measured from the point, in milli-tiles, to the nearest point of each tile.
        var click = new Position(10_500, 10_250);

        // Its own tile walkable: the point itself.
        Assert.Equal(click, Reached(click, (10, 10)));
        // Nearest first: (10, 11)'s nearest point, (10,500, 11,000), is 750 off, (10, 8)'s, (10,500, 8,999), 1,251.
        Assert.Equal(new Position(10_500, 11_000), Reached(click, (10, 11), (10, 8)));
        // From the point, not the tile: (10, 9) is 251 off where (11, 10) is 500 and (9, 10) 501, a tile away all three.
        Assert.Equal(new Position(10_500, 9_999), Reached(click, (11, 10), (9, 10), (10, 9)));
        // A click at x = 10.999 on blocked tile 10 goes to tile 11, a milli-tile away, not to tile 9, 1,000 away.
        var edge = new Position(10_999, 10_250);
        Assert.Equal(new Position(11_000, 10_250), Reached(edge, (9, 10), (11, 10)));
        Assert.Equal(new Position(9_999, 10_250), Reached(edge, (9, 10)));
        // Tied exactly, from a tile's centre, (11, 10) and (10, 11) both 500 off: the lower row, then the lower column.
        var centre = new Position(10_500, 10_500);
        Assert.Equal(new Position(11_000, 10_500), Reached(centre, (10, 11), (11, 10)));
        // A diagonal, (9, 9) at (501, 251) off, loses to a straight one, (11, 10) at 500.
        Assert.Equal(new Position(11_000, 10_250), Reached(click, (9, 9), (11, 10)));
        // Rings past the first: (13, 10) is 2,500 off, (12, 13) 3,132: the nearest though found in a later ring.
        Assert.Equal(new Position(13_000, 10_250), Reached(click, (12, 13), (13, 10)));
        // No tile it can cross: nowhere to go, and a kind that isn't one crosses none.
        Assert.Null(Reached(click));
        Assert.Null(Grid(16).Reachable(ByFoot + 1, click));
    }

    [Fact]
    public void A_point_off_the_map_goes_to_the_tile_of_the_map_nearest_it()
    {
        // Where a load onto a smaller map leaves a unit (MovementSystem.Repair): past the map's right edge and above
        // its top.
        Assert.Equal(new Position(15_999, 3_250), Reached(new Position(20_500, 3_250), (15, 3), (15, 7)));
        Assert.Equal(new Position(2_500, 0), Reached(new Position(2_500, -4_000), (2, 0), (3, 0)));
        Assert.Equal(new Position(3_000, 0), Reached(new Position(2_999, -4_000), (2, 1), (3, 0)));
    }

    [Fact]
    public void A_unit_sent_onto_rock_walks_to_the_nearest_walkable_point()
    {
        using var sim = New(map: Grid(64, static (x, y) => x == 40 && y == 32));
        var look = Look.On(sim);
        sim.Send(0, new MoveUnit(look.Units()[0].Id, new Position(40_700, 32_500)));
        sim.Step();

        // (41, 32)'s nearest point is 300 off, (40, 33)'s 500, (40, 31)'s 501 and (39, 32)'s 701: the first.
        Assert.Equal(new Position(41_000, 32_500), look.Units()[0].Walk.Goal);
    }

    [Fact]
    public void An_order_for_a_unit_that_has_died_is_rejected_as_no_such_unit()
    {
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var other = look.Units()[1].Id;
        sim.Step();
        SimUnits.Delete(sim, unit);
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 1_000 }));
        sim.Send(0, new MoveUnit(other, origin));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 1, (int)MoveRefusal.NoSuchUnit)], look.Rejected);
        Assert.Equal(5, look.Units().Length);
        Assert.Equal(origin, look.Units()[0].Walk.Goal); // the living unit's order, given
    }

    [Fact]
    public void A_unit_sent_to_where_it_stands_stays_standing_and_nothing_is_rejected()
    {
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin));
        Steps(sim, Delay + 2);

        Assert.Equal((origin, MovementSystem.Standing(origin)), (look.Units()[0].At, look.Units()[0].Walk));
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void A_move_of_one_milli_tile_arrives_on_the_tick_its_first_waypoint_comes()
    {
        // The goal's tile is the unit's own: the answer is the goal itself, and the step to it, 4 effort, is walked
        // within the tick it comes.
        var ticks = TicksTo(static p => p with { X = p.X + 1 }, threads: 1, out var arrived, out var start);

        Assert.Equal(Delay + 1, ticks);
        Assert.Equal(start with { X = start.X + 1 }, arrived);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_mobile_unit_spawned_in_play_is_placed_on_its_first_tick_as_a_starting_unit_is(int threads)
    {
        // #108: nowhere until the walk's pass places it, on one of the two tiles any unit can stand on nearest the
        // centre, drawn by its id and the tick, so the same at any number of threads. Three ticks in, so a tick
        // before the spawn is no first tick.
        using var sim = New(out var map, threads: threads);
        var look = Look.On(sim);
        Steps(sim, 3);
        var spawned = SimUnits.Spawn(sim, Data.Id(Units.Goblin));
        var before = look.Units().AsValueEnumerable().First(u => u.Id == spawned);
        Assert.Equal((Position.Nowhere, new Walk()), (before.At, before.Walk));
        sim.Step();

        var (_, at, walk) = look.Units().AsValueEnumerable().First(u => u.Id == spawned);
        var places = map.SpawnPlaces();
        Assert.Equal(2, places.Length);
        Assert.Contains(at, places);
        Assert.Equal(MovementSystem.Standing(at), walk);
        Assert.Equal(7, look.Units().Length);
        using var other = New(threads: threads == 1 ? 4 : 1);
        var otherLook = Look.On(other);
        Steps(other, 3);
        Assert.Equal(spawned, SimUnits.Spawn(other, Data.Id(Units.Goblin)));
        other.Step();
        Assert.Equal(at, otherLook.Units().AsValueEnumerable().First(u => u.Id == spawned).At);
    }

    [Fact]
    public void A_unit_spawned_in_play_and_ordered_before_its_first_tick_walks_from_where_it_was_placed()
    {
        using var sim = New(out var map);
        var look = Look.On(sim);
        Steps(sim, 3);
        var spawned = SimUnits.Spawn(sim, Data.Id(Units.Goblin));
        var goal = Reachable(map, new PathReference(map.Size, map.Size, map.Costs(ByFoot)), map.SpawnPlaces()[0], 5, 6);
        sim.Send(0, new MoveUnit(spawned, goal));
        sim.Step();

        var placed = look.Units().AsValueEnumerable().First(u => u.Id == spawned);
        Assert.Contains(placed.At, map.SpawnPlaces());
        Assert.Equal((goal, placed.At, 4 + Delay), (placed.Walk.Goal, placed.Walk.Next, (int)placed.Walk.Due));
        Assert.Empty(look.Rejected);
        Steps(sim, 2_000);
        Assert.Equal(goal, look.Units().AsValueEnumerable().First(u => u.Id == spawned).At);
    }

    [Fact]
    public void The_two_tiles_a_unit_spawned_in_play_is_placed_among_are_the_nearest_the_centre_any_unit_stands_on()
    {
        // On an 8-tile map the centre tile is (4, 4): with it rock, (3, 4) and (4, 3) are a tile off, the lower row
        // and the lower column first; with the whole map rock there's nowhere, and with one tile, one place.
        Assert.Equal(
            [MessyMap.Centre(4, 3), MessyMap.Centre(3, 4)],
            Grid(8, static (x, y) => (x, y) == (4, 4)).SpawnPlaces()
        );
        Assert.Equal([MessyMap.Centre(4, 4), MessyMap.Centre(4, 3)], Grid(8).SpawnPlaces());
        Assert.Empty(Grid(8, static (_, _) => true).SpawnPlaces());
        Assert.Equal([MessyMap.Centre(1, 7)], Grid(8, static (x, y) => (x, y) != (1, 7)).SpawnPlaces());
    }

    // A tile's place row by row, as the path grid and the reference name it.
    internal static int TileOf(MessyMap map, Position point) => ((point.Y / 1000) * map.Size) + (point.X / 1000);

    // What `Sent` sees of a walk: each tick's position until the unit stands still again; the points it was told to
    // walk straight to one after the other (decision 420's note); where it started; its orders' rejections; the
    // effort of the lines it walked, and of the route's legs each pull replaced, which it never exceeds; and the
    // effort of the route unpulled, from its start's tile to the goal's.
    internal sealed record Seen(
        List<Position> Path,
        List<Position> Waypoints,
        Position From,
        List<CommandRejected> Rejected,
        long Pulled,
        long Legs,
        long Unpulled
    );

    // Unit 1 of a new sim on `map` sent to `to`, watched tick by tick. Fails when the unit ever stands on a tile a
    // walker can't cross, or on a stretch of one, or past such a tile's corner; when a line it walks isn't open; or
    // when a pull costs more than the route's legs it replaces. Its turns sharp (decision 468) and unwrapped (decision
    // 470): each waypoint it's given is then a turn of the route, which the pull is checked against; a cut's points and
    // a wrap's bends are none, and the cuts and the wraps have tests of their own (MovementCutTests, MovementWrapTests).
    internal static Seen Sent(MessyMap map, Func<Position, Position> to, int threads = 1)
    {
        using var sim = New(threads: threads, map: map, cuts: TurnCuts.None, wraps: false);
        var walk = map.Terrains.Kind(MessyTerrains.Walk);
        var grid = SimColumns.Maps(sim)[0]; // the walk's routes, the walker's kind among them
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, to(origin)));
        var path = new List<Position>();
        var waypoints = new List<Position>();
        var asked = origin;
        long pulled = 0,
            legs = 0,
            unpulled = -1;
        for (var tick = 0; tick < 5_000; tick++)
        {
            sim.Step();
            var (_, at, walking) = look.Units()[0];
            Assert.True(
                map.Cost(walk, at.X / 1000, at.Y / 1000) != 0,
                $"At {at} after {tick + 1} ticks, on a tile a walker can't cross."
            );
            if (walking.Left > 0)
                Assert.True(Line(map, walking.StepStart, walking.StepEnd) >= 0, $"The step {walking} isn't open.");
            path.Add(at);
            if (unpulled < 0 && walking.Goal != at)
                unpulled = Legs(map, grid, origin, walking.Goal, walking.Goal);
            if (walking.Next != asked)
            {
                var line = Line(map, asked, walking.Next);
                Assert.True(line >= 0, $"The line from {asked} to {walking.Next} isn't open to a walker.");
                var replaced = Legs(map, grid, asked, walking.Next, walking.Goal);
                Assert.True(
                    line <= replaced,
                    $"Pulled from {asked} to {walking.Next} for {line}, where the route's legs are {replaced}."
                );
                pulled += line;
                legs += replaced;
                waypoints.Add(walking.Next);
                asked = walking.Next;
            }
            if (at == walking.Goal)
                break;
        }
        return new Seen(path, waypoints, origin, look.Rejected, pulled, legs, unpulled);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_unit_sent_across_water_walks_round_it_and_arrives_on_the_exact_point(int threads)
    {
        // A lake down the map east of the centre, 24 tiles long: the straight line to the point crosses it.
        var map = Lake();
        Position goal = default;

        var walked = Sent(map, origin => goal = new Position(44_700, origin.Y + 250), threads);

        var (path, waypoints, from) = (walked.Path, walked.Waypoints, walked.From);
        Assert.Empty(walked.Rejected);
        Assert.Equal(goal, path[^1]); // the exact point, not its tile's centre
        Assert.InRange(from.X / 1000, 29, 35); // it started west of the lake, level with it
        Assert.InRange(from.Y / 1000, 29, 35);
        // Round an end of the lake: north of row 20 or south of row 43 on the way.
        Assert.Contains(path, static at => at.Y / 1000 is < 20 or >= 44);
        // The cheapest way round, pulled straight where a line is open (decision 420's note): on one terrain, where
        // the walk prices a route as the search does, the lines it walks cost no more than the cheapest route
        // unpulled, and arrive on the tick their effort says.
        Assert.True(walked.Pulled <= walked.Unpulled, $"{walked.Pulled} pulled, {walked.Unpulled} unpulled");
        Assert.True(walked.Pulled < walked.Legs, $"{walked.Pulled} pulled, {walked.Legs} in the legs it replaced");
        Assert.Equal(Delay + ((walked.Pulled + 499) / 500), path.Count);
        Assert.True(waypoints.Count > 2, $"{waypoints.Count} waypoints");
        // On one terrain the route unpulled is twice the search's cost, but for its last leg, to the point rather
        // than its tile's centre: within 707 milli-tiles at 4.
        var reference = new PathReference(64, 64, map.Costs(ByFoot));
        var cost = 2 * reference.Cost(TileOf(map, from), TileOf(map, goal));
        Assert.InRange(walked.Unpulled, cost - 2_828, cost + 2_828);
    }

    // A grass map with a lake down it east of the centre, 24 tiles long: what the straight line east from the
    // centre crosses.
    internal static MessyMap Lake() =>
        Map(64, static (x, y) => x is 37 or 38 && y is >= 20 and < 44 ? "water" : "grass");

    [Fact]
    public void A_unit_takes_the_cheapest_route_on_the_generated_map_waypoint_by_waypoint()
    {
        // Terrain changing tile by tile: a pull across a change of terrain seldom costs no more, so the walk turns
        // nearly every tile, each pull checked against the route's legs it replaced (`Sent`), and arrives on the tick
        // its lines' effort says.
        using var probe = New(out var map);
        var reference = new PathReference(64, 64, map.Costs(ByFoot));
        var waypoints = 0;
        // To the tile nearest each of these a route leads to: far from the centre, every way.
        foreach (var (x, y) in new[] { (4, 5), (58, 6), (57, 59), (6, 57), (20, 40), (45, 20) })
        {
            Position goal = default;
            var walked = Sent(map, origin => goal = Reachable(map, reference, origin, x, y));

            Assert.Empty(walked.Rejected);
            Assert.Equal(goal, walked.Path[^1]);
            Assert.Equal(Delay + ((walked.Pulled + 499) / 500), walked.Path.Count);
            Assert.True(walked.Pulled <= walked.Legs, $"{walked.Pulled} pulled, {walked.Legs} in the legs");
            waypoints += walked.Waypoints.Count;
        }
        Assert.True(waypoints > 40, $"{waypoints} waypoints");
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

        Assert.Equal(Delay + 40, onGrass);
        Assert.Equal(Delay + 80, onDirt);
        Assert.Equal(start, dirtStart); // the same walk: both maps walkable everywhere, the same draw
        // Diagonally too: 4 steps of 1,414 milli-tiles, at 4 effort each on grass, 22,624 and 46 ticks, and at 8 on
        // dirt, 45,248 and 91.
        Assert.Equal(
            Delay + 46,
            TicksTo(
                static p => new Position(p.X + 4_000, p.Y + 4_000),
                1,
                out _,
                out _,
                Map(64, static (_, _) => "grass")
            )
        );
        Assert.Equal(
            Delay + 91,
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

        Assert.Equal(Delay + 60, TicksTo(static p => p with { X = p.X + 5_000 }, 1, out _, out _, map));
        // And back, in as many: the same steps, each its own cost, whichever way it's walked.
        using var sim = New(map: map);
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 5_000 }));
        Steps(sim, Delay + 60);
        sim.Send(0, new MoveUnit(unit, origin));
        var back = 0;
        while (look.Units()[0].At != origin && back < 1_000)
        {
            sim.Step();
            back++;
        }
        Assert.Equal(Delay + 60, back);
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

        Assert.Equal(Delay + 3_400, ticks);
    }

    [Fact]
    public void An_off_centre_first_stretch_is_paced_by_its_tile_and_never_leaves_the_map()
    {
        // Mud down the last column, costing 255: from the map's last milli-tile across, back west to the middle
        // tile's row, one straight line. Its stretch in the mud, 1,006 milli-tiles to the tile's edge, is 1,020
        // effort each, 1,026,120; then 1,007 of grass at 4, and 504 to the goal: 1,032,164. At 500 a tick, under a
        // milli-tile each on the mud, rounding leaves it where it stands on some ticks; the effort is counted all the
        // same.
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

        Assert.Equal(Delay + 2_065, ticks); // 1,032,164 / 500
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

        for (var tick = 0; tick < Delay + 160; tick++)
        {
            sim.Send(0, new MoveUnit(unit, goal));
            sim.Step();
        }

        // 160 ticks of 500 at 800 a milli-tile, none lost, once its first waypoint came: an order to where it's
        // going already asks nothing again.
        Assert.Equal(origin.X + 100, look.Units()[0].At.X);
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
    // does, counted from the tick its first waypoint came, `Delay` after the order ran (decision 415), and the tick
    // worked out apart from the walk: the lines it was told to walk, one to the next, priced stretch by stretch
    // (`Line`). Fails on any tick it moves faster than the pace of the stretch it's on lets it, or than a goblin's
    // speed on grass, 125 milli-tiles, when it ends one stretch and starts another, give or take the milli-tile each
    // position is rounded to. The points it was told within a tick, which no tick's end shows, a short leg's waypoint
    // and the point held after it (#311), are asked of `probe`, the walk on the same map (`Through`).
    private static (long Ticks, long Expected) Watched(Sim sim, Look look, Probe probe, Position goal)
    {
        var map = probe.Map;
        var from = look.Units()[0].At;
        sim.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        var asked = from;
        List<Position> held = [from];
        long effort = 0;
        (Position, Position)? step = null;
        var before = from;
        for (var tick = 1; tick <= 5_000; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            long dx = at.X - before.X,
                dy = at.Y - before.Y;
            var moved = MovementSystem.SquareRoot((dx * dx) + (dy * dy));
            var same = walk.Left > 0 && step == (walk.StepStart, walk.StepEnd);
            var pace = same ? StretchPace(map, walk.StepStart, walk.StepEnd) : 4;
            Assert.True(moved <= ((500 + pace - 1) / pace) + 1, $"{moved} milli-tiles on tick {tick}, at {pace}.");
            step = walk.Left > 0 ? (walk.StepStart, walk.StepEnd) : null;
            if (walk.Next != asked)
            {
                foreach (var point in Through(probe, held, walk.Next, walk.Goal))
                {
                    var line = Line(map, asked, point);
                    Assert.True(line >= 0, $"The line from {asked} to {point} isn't open.");
                    effort += line;
                    asked = point;
                }
            }
            held = Holds(walk);
            before = at;
            if (at == goal && walk.Left == 0)
                return (tick - Delay, (effort + 499) / 500);
        }
        return (-1, 0);
    }

    // The points a walker given `next` at a tick's end went through to it since the last tick's end, when it held
    // `held`, its next then and the points after it (decision 469): those of `held` after the first, up to `next`;
    // where it walked them all, on to the last, it took the answer there, and went on through the points that answer
    // gives (`MovementSystem.Given`, asked of `probe`), up to `next`: a short leg walked within the tick, and the point
    // held after it (#311). Just `next` when neither comes to it, as when an order's answer replaced the way.
    internal static List<Position> Through(Probe probe, List<Position> held, Position next, Position goal)
    {
        List<Position> points = [];
        foreach (var point in held.AsValueEnumerable().Skip(1))
        {
            points.Add(point);
            if (point == next)
                return points;
        }
        Span<Position> given = stackalloc Position[TurnCuts.MostPoints];
        var count = probe.Walk.Given(held[^1], goal, Goblin(probe.Map), given);
        foreach (var point in given[..count])
        {
            points.Add(point);
            if (point == next)
                return points;
        }
        return [next];
    }

    // The points `walk` holds: its next, then those after it, a cut's, a wrap's or a short leg's (decision 469, #311).
    internal static List<Position> Holds(in Walk walk) =>
        walk.CutsLeft switch
        {
            1 => [walk.Next, walk.Cut1],
            2 => [walk.Next, walk.Cut1, walk.Cut2],
            3 => [walk.Next, walk.Cut1, walk.Cut2, walk.Cut3],
            _ => [walk.Next],
        };

    // A goblin of the data as the walk takes it: by foot on `map`, 125 milli-tiles a tick on terrain costing 1.
    internal static Mobile Goblin(MessyMap map) => new() { Kind = map.Terrains.Kind(MessyTerrains.Walk), Speed = 125 };

    /// <summary>
    /// The walk on a map under a search, its waypoints coming a delay after they're asked, its turns cut and wrapped as
    /// the game's unless said, on a sim of its own with no unit: what a test asks what the walk is given at a point
    /// (<c>MovementSystem.Given</c>), as a sim made alike walks it. Made before that sim: the walk last set up on a map
    /// routes its line tests (<c>MessyMap.Route</c>), which must be the sim's.
    /// </summary>
    internal sealed class Probe : IDisposable
    {
        private readonly Sim _sim;

        public Probe(
            MessyMap map,
            Search search = Search.Mosaic,
            int delay = Delay,
            TurnCuts? cuts = null,
            bool wraps = true
        )
        {
            Map = map;
            _sim = new Sim(1, Data, SimStart.Empty, 1);
            MapSystem? mapping = null;
            _sim.Add(setup => mapping = new MapSystem(setup, map, saved: false, search));
            MovementSystem? walking = null;
            // !: Add ran the factory
            _sim.Add(setup => walking = new MovementSystem(setup, mapping!, delay, cuts, wraps));
            Walk = walking!; // !: as above
        }

        public MessyMap Map { get; }

        public MovementSystem Walk { get; }

        public void Dispose() => _sim.Dispose();
    }

    // The effort a milli-tile of the stretch from `start` to `end` takes: four times what its tile costs a walker.
    private static long StretchPace(MessyMap map, Position start, Position end)
    {
        MovementSystem.Stretch(start, end, out _, out var x, out var y);
        return 4L * map.Cost(ByFoot, x, y);
    }

    [Fact]
    public void From_a_point_off_its_tiles_centre_a_walk_takes_its_line_stretch_by_stretch_there_and_back_alike()
    {
        // The review's case: on grass, a goblin a little up and right of its tile's centre, sent 2 tiles right and 1
        // down, then back. Two routes cost alike, a diagonal step and a straight one in either order; the walk pulls
        // either to the one line between the points (decision 420's note), 2,126 milli-tiles at 4, 8,504, 18 ticks,
        // and walks it back the same, give or take a tick where its stretches round otherwise from the other end.
        var map = Grid(64);
        using var probe = new Probe(map);
        using var sim = New(map: map);
        var look = Look.On(sim);
        var origin = look.Units()[0].At;
        var near = new Position(origin.X + 400, origin.Y - 400);
        var far = new Position(origin.X + 2_000, origin.Y + 1_000);
        Assert.Equal((5L, 5L), Watched(sim, look, probe, near)); // 566 milli-tiles at 4, 2,264

        var there = Watched(sim, look, probe, far);
        var back = Watched(sim, look, probe, near);

        Assert.Equal((there.Expected, back.Expected), (there.Ticks, back.Ticks));
        Assert.Equal(18L, there.Ticks);
        Assert.InRange(back.Ticks, 17L, 19L);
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
    private static void Pairs(
        Action<Sim, Look, Probe, PathReference, Position, Position> walk,
        Search search = Search.Mosaic
    )
    {
        var map = Map(64, Mixed);
        var reference = new PathReference(64, 64, map.Costs(ByFoot));
        using var probe = new Probe(map, search);
        using var sim = New(map: map, search: search);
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
            walk(sim, look, probe, reference, from, to);
            pairs++;
        }
        Assert.True(pairs > 50, $"{pairs} pairs");
    }

    [Fact]
    public void Between_off_centre_points_a_walk_arrives_on_the_tick_its_lines_effort_says_stretch_by_stretch()
    {
        // Each walk, there and back, arrives on the tick the lines it walks say, each priced stretch by stretch at
        // its tile's cost (the user's B, #114), at 500 a tick, and never moves faster than its stretch's pace.
        Pairs(
            (sim, look, probe, _, from, to) =>
            {
                Watched(sim, look, probe, from);
                var there = Watched(sim, look, probe, to);
                var back = Watched(sim, look, probe, from);
                Assert.Equal((there.Expected, back.Expected), (there.Ticks, back.Ticks));
            }
        );
        // #311's pair, walked on its own since the systems' rename (#354) moved the start the pairs are drawn round:
        // its walk back, 0.6 tiles round a rock tile's corner, has a first leg of 188 effort, under a tick, and once
        // waited the delay on its waypoint. It walks on with the point its answer pulls on to held (decision 416 as
        // amended).
        var mixed = Map(64, Mixed);
        using var cornerProbe = new Probe(mixed);
        using var corner = New(map: mixed);
        var cornerLook = Look.On(corner);
        Watched(corner, cornerLook, cornerProbe, Corner311.From);
        var there = Watched(corner, cornerLook, cornerProbe, Corner311.To);
        var back = Watched(corner, cornerLook, cornerProbe, Corner311.From);
        Assert.Equal((10L, 10L, 10L, 10L), (there.Expected, there.Ticks, back.Expected, back.Ticks));
    }

    // #311's pair: from one off-centre point to another round a rock tile's corner, the walk back's first leg short.
    private static readonly (Position From, Position To) Corner311 = (new(35_773, 32_444), new(36_018, 33_016));

    [Theory]
    [InlineData(Search.Jpsw)]
    [InlineData(Search.Mosaic)]
    public void Between_tile_centres_a_walk_on_mixed_terrain_is_the_cheapest_route_within_a_few_ticks_a_diagonal(
        Search search
    )
    {
        // The same pairs' tiles, centre to centre, on grass, dirt and rock mixed tile by tile. Along rows and columns
        // the walk prices a route as the search does, twice; across a corner it prices the two tiles the diagonal
        // joins where the search counts the two beside it too (#114's rule), 1,414 effort a step apart for each 1 of
        // cost the pairs differ by: on Messy's costs of 1 and 2, the route unpulled is within 2,828 a diagonal step
        // of twice its cost, and the walk, pulled, costs no more than the legs it pulls (`Sent`) and arrives on the
        // tick its lines say, there and back. That's JPSW's route, the cheapest there is (decision 433); the Mosaic's
        // is the cheapest through its portals (decision 427), so never under that bound, and walked the same way.
        long over = 0,
            cheapest = 0;
        Pairs(
            (sim, look, probe, reference, from, to) =>
            {
                var map = probe.Map;
                Position Centre(Position point) => MessyMap.Centre(point.X / 1000, point.Y / 1000);
                var (a, b) = (Centre(from), Centre(to));
                var grid = SimColumns.Maps(sim)[0];
                var cost = 2 * reference.Cost(TileOf(map, from), TileOf(map, to));
                var give = 2_828 * DiagonalSteps(map, grid, a, b);
                var legs = Legs(map, grid, a, b, b);
                // A few tiles apart on terrain drawn tile by tile, a route through the portals goes by the one
                // portal of a stretch of border, some tiles off: up to 3.5 times the cheapest here, unpulled. The
                // walk pulls it straight, and arrives when its lines say (below).
                Assert.InRange(legs, cost - give, search == Search.Jpsw ? cost + give : (4 * cost) + give);
                (over, cheapest) = (over + Math.Max(0, legs - cost), cheapest + cost);
                Watched(sim, look, probe, a);
                var there = Watched(sim, look, probe, b);
                var back = Watched(sim, look, probe, a);
                Assert.Equal((there.Expected, back.Expected), (there.Ticks, back.Ticks));
            },
            search
        );
        // Over all the pairs, the Mosaic's routes, unpulled, cost a quarter more than the cheapest: within a third.
        Assert.True(over * 3 <= cheapest, $"{over} over {cheapest}");
    }

    // How many diagonal steps the cheapest route from `from` to `to` takes, by its legs between the tiles the grid
    // gives: a leg of n tiles across a corner is n of them.
    private static long DiagonalSteps(MessyMap map, Map ways, Position from, Position to)
    {
        var route = Route(map, ways, from, to);
        long steps = 0;
        var at = from;
        foreach (var turn in route)
        {
            var dx = Math.Abs((turn.X / 1000) - (at.X / 1000));
            var dy = Math.Abs((turn.Y / 1000) - (at.Y / 1000));
            steps += Math.Min(dx, dy);
            at = turn;
        }
        return steps;
    }

    // The whole route a walker's search gives from `from` to `goal` on `map` (Map.Route): its turns, each a tile's
    // centre, the goal last; none when no route leads there.
    internal static List<Position> Route(MessyMap map, Map ways, Position from, Position goal)
    {
        var points = new MapPoint[map.Size * map.Size];
        var walk = map.Terrains.Kind(MessyTerrains.Walk);
        var count = ways.Route(walk, new MapPoint(from.X, from.Y), new MapPoint(goal.X, goal.Y), points, out _);
        return [.. points.AsSpan(0, count).ToArray().AsValueEnumerable().Select(static p => new Position(p.X, p.Y))];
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
        // the row. An order to where the unit is going already asks nothing again, so a player clicking each tick
        // arrives neither sooner nor later than one who clicked once: `Delay` ticks, then the walk.
        using var probe = New(map: Grid(64));
        var column = Look.On(probe).Units()[0].At.X / 1000;
        var map = Map(64, (x, _) => (x < column + 3) == grassFirst ? "grass" : "dirt");

        Assert.Equal(Delay + ticks, Arrives(map, static p => p with { X = p.X + 6_000 }, everyTick: false));
        Assert.Equal(Delay + ticks, Arrives(map, static p => p with { X = p.X + 6_000 }, everyTick: true));
    }

    [Fact]
    public void An_order_given_again_every_tick_on_a_long_line_arrives_when_one_order_does()
    {
        // The long walk: 25,298 milli-tiles of grass, 202.4 ticks, the order given again at every tick.
        Assert.Equal(
            Delay + 203,
            Arrives(Grid(64), static p => new Position(p.X - 24_000, p.Y + 8_000), everyTick: false)
        );
        Assert.Equal(
            Delay + 203,
            Arrives(Grid(64), static p => new Position(p.X - 24_000, p.Y + 8_000), everyTick: true)
        );
    }

    [Fact]
    public void An_order_mid_step_walks_the_step_out_at_its_effort_then_takes_the_new_route_from_its_end()
    {
        // On grass, a tick into its first stretch east, from its tile's centre to its edge, 1,500 of its 2,000 left:
        // sent 2 tiles west, it walks on east to the stretch's end, 3 ticks, the way back from there come meanwhile
        // (decision 415), then back 2,500 milli-tiles straight, 10,000, 20 ticks.
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 5_000 }));
        Steps(sim, Delay + 1);
        Assert.Equal(1_500, look.Units()[0].Walk.Left);
        var west = origin with { X = origin.X - 2_000 };
        sim.Send(0, new MoveUnit(unit, west));

        var path = new List<Position>();
        for (var tick = 0; tick < 23; tick++)
        {
            sim.Step();
            path.Add(look.Units()[0].At);
        }

        Assert.Equal(origin with { X = origin.X + 500 }, path[2]); // on the stretch's end on its 3rd tick, not before
        Assert.True(path[1].X < origin.X + 500);
        Assert.Equal(west, path[^1]);
        Assert.NotEqual(west, path[^2]);
        Assert.Equal(west, look.Units()[0].Walk.Goal);
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void An_order_at_the_very_start_of_a_stretch_has_the_unit_walk_it_out_and_ask_from_its_end()
    {
        // On grass, 11 ticks into a walk east, 500 of its second stretch left: the 12th tick lands it exactly on that
        // stretch's end, a tile's edge, its tick spent, the stretch after it set and none of it walked. An order run
        // on that tick, looked at once the tick is walked, has it walk that stretch out as one mid-way (#114): sent
        // back west, it asks from the stretch's end, 8 ticks on, where its way comes meanwhile, then back 3,500
        // milli-tiles, 28 ticks.
        using var sim = New(map: Grid(64));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 5_000 }));
        Steps(sim, Delay + 11);
        Assert.Equal((origin.X + 1_375, 500), (look.Units()[0].At.X, look.Units()[0].Walk.Left));
        var west = origin with { X = origin.X - 1_000 };
        sim.Send(0, new MoveUnit(unit, west));
        sim.Step();
        var (_, at, walking) = look.Units()[0];
        // On the stretch's start, the whole of it to walk, its way west asked from its end.
        Assert.Equal(origin with { X = origin.X + 1_500 }, at);
        var end = origin with { X = origin.X + 2_500 };
        Assert.Equal((end, end, west, sim.Tick + Delay), (walking.StepEnd, walking.Next, walking.Goal, walking.Due));
        Assert.Equal((4_000, 4_000), (walking.Left, walking.Effort));

        var ticks = 1;
        while (look.Units()[0].At != west && ticks < 100)
        {
            sim.Step();
            ticks++;
        }
        Assert.Equal(1 + 8 + 28, ticks);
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
        return Grid(64, (x, y) => ZigzagWall(start, x, y));
    }

    // As `Zigzag`, with `walls` walls, every other row south of where unit 1 starts, in a box of rock 13 tiles wide
    // that no route goes round: each wall's gap is at the other end from the last, so the route crosses the box's
    // width for each wall, turning at every gap, 2 × walls + 2 rows to the box's far side.
    internal static MessyMap Serpentine(int walls)
    {
        using var probe = New(map: Grid(64));
        var start = Look.On(probe).Units()[0].At;
        int sx = start.X / 1000,
            sy = start.Y / 1000;
        return Grid(
            64,
            (x, y) =>
                y > sy
                && y < sy + (2 * walls) + 2
                && (x < sx - 6 || x > sx + 6 || ((y - sy) % 2 == 0 && x != ((y - sy) % 4 == 0 ? sx - 6 : sx + 6)))
        );
    }

    /// <summary>True where the zigzag's walls stand, south of <paramref name="start"/>, for tile <c>(x, y)</c>.</summary>
    internal static bool ZigzagWall(Position start, int x, int y)
    {
        int sx = start.X / 1000,
            sy = start.Y / 1000;
        return y > sy
            && y < sy + 10
            && (y - sy) % 2 == 0
            && x >= sx - 6
            && x <= sx + 6
            && x != ((y - sy) % 4 == 0 ? sx - 6 : sx + 6);
    }

    [Fact]
    public void A_route_with_several_waypoints_loses_no_time_at_the_turns()
    {
        // Walls of rock across the way, each with one gap, at the other end from the last: the route zigzags through
        // them, turning at every gap, each leg pulled straight as far as the walls let it (decision 420's note). What
        // a leg leaves of a tick goes on into the next, and each way on is asked `Delay` ticks before the turn: it
        // arrives at the tick its lines' effort says, whatever number of turns, and sooner than the route unpulled.
        var map = Zigzag();

        var walked = Sent(map, static p => p with { Y = p.Y + 10_000 });

        Assert.Empty(walked.Rejected);
        // 500 effort a tick, the last one's rest let go, after the `Delay` ticks its first waypoint takes.
        Assert.Equal(Delay + ((walked.Pulled + 499) / 500), walked.Path.Count);
        Assert.True(walked.Pulled < walked.Unpulled, $"{walked.Pulled} pulled, {walked.Unpulled} unpulled");
        // The unit's own waypoints: the route turned at least once for each of the four walls.
        Assert.True(walked.Waypoints.Count >= 4, $"{walked.Waypoints.Count} waypoints from {walked.From}");
    }

    [Fact]
    public void A_route_with_more_turns_than_an_answer_carries_is_walked_to_its_end()
    {
        // Twelve walls in a box no route goes round: the route turns more than the `MostTurns` an answer carries
        // (#119). The walk pulls across what each answer holds, asks again from the turn it reached, and so on to the
        // goal, on the tick its lines' effort says.
        const int Walls = 12;
        var map = Serpentine(Walls);
        Position goal = default;

        var walked = Sent(map, origin => goal = origin with { Y = origin.Y + ((2 * Walls) + 2) * 1_000 });

        Assert.Empty(walked.Rejected);
        Assert.Equal(goal, walked.Path[^1]);
        Assert.Equal(Delay + ((walked.Pulled + 499) / 500), walked.Path.Count);
        Assert.True(walked.Waypoints.Count > MovementSystem.MostTurns, $"{walked.Waypoints.Count} waypoints");
        // The route itself, from the search: more turns than one answer holds.
        using var probe = New(map: map);
        var route = Route(map, SimColumns.Maps(probe)[0], walked.From, goal);
        var turns = 0;
        var before = (X: 0, Y: 0);
        var at = MessyMap.Centre(walked.From.X / 1000, walked.From.Y / 1000);
        foreach (var turn in route)
        {
            var after = (Math.Sign(turn.X / 1000 - at.X / 1000), Math.Sign(turn.Y / 1000 - at.Y / 1000));
            if (before != (0, 0) && before != after)
                turns++;
            (before, at) = (after, turn);
        }
        Assert.True(turns > MovementSystem.MostTurns, $"{turns} turns on the route, {route.Count} points");
    }

    [Fact]
    public void A_diagonal_between_two_dear_side_tiles_is_paced_by_the_two_tiles_it_joins_not_as_the_search_counts_it()
    {
        // One diagonal step north-east from the start, the two tiles beside it dirt: the search costs it its four
        // tiles, 1, 1, 2 and 2, times 707, 4,242, cheaper than by a side tile, 6,000, or round them. The walk goes
        // through the corner, 707 milli-tiles in each of the two grass tiles at 4 (#114's rule): 5,656, 12 ticks at
        // 500, where the search's count, twice, would say 17.
        using var probe = New(map: Grid(64));
        var start = Look.On(probe).Units()[0].At;
        int sx = start.X / 1000,
            sy = start.Y / 1000;
        var map = Map(64, (x, y) => (x, y) == (sx + 1, sy) || (x, y) == (sx, sy - 1) ? "dirt" : "grass");
        var reference = new PathReference(64, 64, map.Costs(ByFoot));

        var (ticks, _, cost) = Arrival(map, static p => new Position(p.X + 1_000, p.Y - 1_000));

        Assert.Equal(6L * 707, cost);
        Assert.Equal(reference.StepCost(sx, sy, 1, -1), cost); // one step: the diagonal itself
        Assert.Equal(Delay + 12, ticks);
        Assert.Equal(5_656, Line(map, start, new Position(start.X + 1_000, start.Y - 1_000)));
    }

    [Fact]
    public void A_unit_sent_mid_step_to_where_it_stands_walks_its_step_out_then_back_and_stands_with_nothing_left()
    {
        // On dirt a goblin's tick is 62.5 milli-tiles of a stretch of 4,000 effort, its tile's centre to its edge,
        // rounded to 62. Sent there to the very point, it walks its stretch out first, 3,500, 7 ticks, then back from
        // the edge, 438 milli-tiles at 8, 3,504, 8 more; and there, sent to where it stands again, it holds what any
        // standing unit does, at once.
        using var sim = New(map: Map(64, static (_, _) => "dirt"));
        var look = Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        sim.Send(0, new MoveUnit(unit, origin with { X = origin.X + 5_000 }));
        Steps(sim, Delay + 1); // its first waypoint, then a tick of walking
        var (_, at, walking) = look.Units()[0];
        Assert.Equal((origin.X + 62, 3_500), (at.X, walking.Left));

        sim.Send(0, new MoveUnit(unit, at));
        for (var tick = 0; tick < 7; tick++)
            sim.Step();
        Assert.Equal(origin with { X = origin.X + 500 }, look.Units()[0].At); // the stretch's end, on the tick it said
        for (var tick = 0; tick < 7; tick++)
            sim.Step();
        Assert.NotEqual(at, look.Units()[0].At);
        sim.Step();
        Assert.Equal((at, MovementSystem.Standing(at)), (look.Units()[0].At, look.Units()[0].Walk));

        sim.Send(0, new MoveUnit(unit, at));
        sim.Step();
        Assert.Equal((at, MovementSystem.Standing(at)), (look.Units()[0].At, look.Units()[0].Walk));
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

    // Messy's data with a unit that isn't mobile, beside one that is, and what its map's generator places.
    private const string Still = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 8, sub_tiles: 5 }
        terrains:
          types:
            grass: { cost: { walk: 1 } }
            dirt: { cost: { walk: 2 } }
            water: { cost: {} }
            rock: { cost: {} }
        map_objects:
          types:
            tree: { traits: {} }
            boulder: { traits: {} }
        footprints:
          types:
            tree: { shapes: [ [ [ [-150, 0], [0, -150], [150, 0], [0, 150] ] ] ], rows: [ ".....", ".....", "..x..", ".....", "....." ] }
            boulder: { shapes: [ [ [ [-250, -250], [250, -250], [250, 250], [-250, 250] ] ] ], rows: [ ".....", ".xxx.", ".xxx.", ".xxx.", "....." ] }
        families: { types: { folk: { traits: {} } } }
        factions: { types: { band: { is: folk, recruits: { walker: 1, sitter: 1 }, traits: {} } } }
        units:
          traits: { placed: {} }   # it stands on the map (decision 508), as the data's units do
          types:
            walker: { is: band, traits: { mobile: { speed: 2.5 } } }
            sitter: { is: band, traits: {} }
        """;

    // `text` loaded as a data folder of one file.
    // A line declaring the key `builder`, as a trait's entry is: not a comment, nor a key ending in it.
    [GeneratedRegex(@"^\s*builder:", RegexOptions.Multiline)]
    private static partial Regex DeclaresBuilder();

    internal static DataLoad LoadText(string text)
    {
        var folder = Directory.CreateTempSubdirectory("messy-movement-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "messy.yaml"), text);
            // Decision 513: Messy's code ties its jobs to their entries, so a sim of its data has them; Messy's own,
            // unless the text writes its own, less what they require and grant (#282), traits of the real data the
            // text needn't declare: the code ties a job by its key alone.
            if (
                !text.StartsWith("jobs:", StringComparison.Ordinal)
                && !text.Contains("\njobs:", StringComparison.Ordinal)
            )
            {
                var jobs = GameDataFileTests
                    .Text("jobs.yaml")
                    .Split('\n')
                    .AsValueEnumerable()
                    .Where(static line =>
                        !line.TrimStart().StartsWith("requires:", StringComparison.Ordinal)
                        && !line.TrimStart().StartsWith("grants:", StringComparison.Ordinal)
                    )
                    .JoinToString("\n");
                File.WriteAllText(Path.Combine(folder.FullName, "jobs.yaml"), jobs);
            }
            // Decision 511: Messy's code reads `builder` (ConstructionSystem's builders, #282), so a sim of its data
            // declares it; unless the text does, a file of its own declares it, held by none of the text's units.
            if (!DeclaresBuilder().IsMatch(text))
            {
                File.WriteAllText(
                    Path.Combine(folder.FullName, "builder.yaml"),
                    "traits:\n  types:\n    builder: { stats: { rate: { start: 20 } } }\n"
                );
            }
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
        var walker = look.Units().AsValueEnumerable().Single().Id; // the sitter isn't mobile: never placed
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
        map: { size: 8, sub_tiles: 5 }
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
          traits: { placed: {} }   # it stands on the map (decision 508), as the data's units do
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
        // About 35 bytes a tile for each kind of movement in use, and 60 more a thread: 2,048 a side is about
        // 380 MB a kind at one thread.
        var load = LoadText(
            Still.Replace(
                "map: { size: 8, sub_tiles: 5 }",
                $"map: {{ size: {size}, sub_tiles: 5 }}",
                StringComparison.Ordinal
            )
        );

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

        Steps(sim, Delay + 1); // its first waypoint, then a tick of walking

        Assert.Equal(75, origin.X - look.Units()[0].At.X); // 1.5 × 1000 / 20
    }

    [Fact]
    public void A_distance_is_rounded_to_the_nearest_milli_tile()
    {
        Assert.Equal(0, MovementSystem.Rounded(0));
        Assert.Equal(1, MovementSystem.Rounded(2)); // 1.41
        Assert.Equal(2, MovementSystem.Rounded(3)); // 1.73
        Assert.Equal(2, MovementSystem.Rounded(6)); // 2.45
        Assert.Equal(3, MovementSystem.Rounded(7)); // 2.65
        Assert.Equal(7_726, MovementSystem.Rounded((7_321L * 7_321) + (2_468L * 2_468))); // 7,725.8
    }

    [Fact]
    public void The_integer_square_root_is_floored()
    {
        Assert.Equal(0, MovementSystem.SquareRoot(0));
        Assert.Equal(1, MovementSystem.SquareRoot(1));
        Assert.Equal(1, MovementSystem.SquareRoot(3));
        Assert.Equal(2, MovementSystem.SquareRoot(4));
        Assert.Equal(46_340, MovementSystem.SquareRoot(2_147_483_647));
        Assert.Equal(3_037_000_499, MovementSystem.SquareRoot(long.MaxValue));
        for (var n = 0L; n < 10_000; n++)
        {
            var root = MovementSystem.SquareRoot(n);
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
    [InlineData(1, Search.Jpsw)]
    [InlineData(4, Search.Jpsw)]
    [InlineData(1, Search.Mosaic)]
    [InlineData(4, Search.Mosaic)]
    public void The_route_of_a_seed_is_the_same_on_every_build_and_at_any_number_of_threads(int threads, Search search)
    {
        // Seed 1's map and starts, unit 1 sent toward a corner: the waypoints it's given one after the other, and
        // the tick it arrives on, written here once and the same on every machine, build and number of threads,
        // under each search (decision 433), round the trees and boulders the seed places since m4.
        using var sim = New(out var map, threads: threads, search: search);
        var (expectedTicks, expectedWaypoints) =
            search == Search.Jpsw ? (ExpectedTicks, ExpectedWaypoints) : (MosaicTicks, MosaicWaypoints);
        var look = Look.On(sim);
        var reference = new PathReference(64, 64, map.Costs(ByFoot));
        var (unit, origin, _) = look.Units()[0];
        var goal = Reachable(map, reference, origin, 4, 5);
        sim.Send(0, new MoveUnit(unit, goal));

        var waypoints = new List<(int X, int Y)>();
        // Each point it walks to: a tile's centre, or a sub-tile's under the Mosaic, or a turn's cut's (decision 468),
        // which a walk holds after its next (decision 469), so one passed within a tick is still seen.
        var exact = new List<Position>();
        var ticks = 0;
        while (look.Units()[0].At != goal && ticks < 5_000)
        {
            sim.Step();
            ticks++;
            var walk = look.Units()[0].Walk;
            var next = walk.Next;
            foreach (var point in new[] { next, walk.Cut1, walk.Cut2, walk.Cut3 }[..(1 + walk.CutsLeft)])
            {
                if (!exact.AsValueEnumerable().TakeLast(4).Contains(point))
                    exact.Add(point);
            }
            if (waypoints.Count == 0 || waypoints[^1] != (next.X / 1000, next.Y / 1000))
                waypoints.Add((next.X / 1000, next.Y / 1000));
        }

        Assert.Equal(ExpectedGoal, goal);
        Assert.Equal(Delay + expectedTicks, ticks);
        // Its lines' effort, stretch by stretch, at 500 a tick, after the ticks its first waypoint takes; no later one
        // costs it a tick, each asked before the unit is there.
        var effort = 0L;
        var at = origin;
        foreach (var next in exact[1..])
        {
            effort += Line(map, at, next);
            at = next;
        }
        Assert.Equal(Delay + ((effort + 499) / 500), ticks);
        // Pulled, JPSW's route costs less than the cheapest by tiles' centres; the Mosaic's, through its portals,
        // stays within a tenth of it.
        var cheapest = 2 * reference.Cost(TileOf(map, origin), TileOf(map, goal));
        Assert.True(effort < (search == Search.Jpsw ? cheapest : cheapest * 11 / 10), $"{effort} pulled, {cheapest}");
        // Its own tile first: where it waits for its first waypoint.
        Assert.Equal([(origin.X / 1000, origin.Y / 1000), .. expectedWaypoints], waypoints);
    }

    private static readonly Position ExpectedGoal = new(4_500, 5_500);

    // 419 before decision 468: its turns cut, and each pulled on from its cut's last point, it arrived 27 ticks sooner,
    // 392; each turn wrapped round the corners it bends at where it can be, a few corners a search (decisions 470 and
    // 471), 3 sooner again, 389. On seed 1's map drawn anew when Messy's systems moved to Messy.Game.Systems, their
    // streams reseeded, its own route, 353; and again when they were renamed to <Responsibility>System (#354), 349.
    private const int ExpectedTicks = 349;

    // The tiles of the points the walk took as its next one after the other, across terrain changing tile by tile: a
    // route's turn pulled straight to where a line replaces a turn or two at no more effort, its bend a milli-tile off
    // the corner it's wrapped round (decision 470), or the first point of its cut (decision 468), whose others the walk
    // holds after it, as it does a wrap's next bends (decision 471): those seen as its next at a tick's end.
    private static readonly (int X, int Y)[] ExpectedWaypoints =
    [
        (28, 30),
        (26, 28),
        (24, 25),
        (19, 23),
        (16, 22),
        (16, 20),
        (14, 17),
        (14, 12),
        (13, 10),
        (11, 10),
        (10, 11),
        (8, 11),
        (6, 10),
        (5, 9),
        (4, 7),
        (4, 5),
    ];

    // The same unit's under the Mosaic (decisions 434 and 447): the whole map lies in the box round the goal, so its
    // route is the box's, pulled as it goes. Since m5b the trees and boulders close only the sub-tiles they block
    // (decision 460), so it threads between them where JPSW goes round their tiles: 25 ticks sooner, and 9 sooner
    // than the 376 it took before its turns were cut (decision 468), 367; its turns wrapped round the corners they bend
    // at, a few corners a search (decisions 470 and 471), 5 sooner again, 362; and its wraps whose bends stood a
    // milli-tile into dirt cut instead (#263), 14 sooner again, 348. On seed 1's map drawn anew when Messy's systems
    // moved to Messy.Game.Systems, their streams reseeded, its own route, 339; and again when they were renamed to
    // <Responsibility>System (#354), 344.
    private const int MosaicTicks = 344;

    private static readonly (int X, int Y)[] MosaicWaypoints =
    [
        (28, 30),
        (26, 28),
        (24, 25),
        (19, 22),
        (16, 22),
        (14, 17),
        (14, 12),
        (12, 11),
        (7, 10),
        (4, 7),
        (4, 5),
    ];

    // Every unit sent across the map before tick 1: the walks a save and a checksum meet.
    internal static Sim Walked(int threads, ulong seed = 1, int workers = -1)
    {
        var sim = New(seed: seed, threads: threads, workers: workers);
        Send(sim, Ids(sim), 0);
        return sim;
    }

    // Near each corner of seed 1's map, each reached from the start: the bottom right corner's own tiles are walled in
    // by the trees and boulders the seed places, each standing anywhere on its tile since decision 444.
    private static readonly Position[] Corners =
    [
        new(1_500, 1_500),
        new(62_500, 1_500),
        new(58_500, 62_500),
        new(1_500, 62_500),
    ];

    // Each unit sent near a corner of a 64-tile map, by its place among `ids`, `turn` turning which.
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
    [Theory]
    [InlineData(1)] // every search the sim's thread's, as its answer is due
    [InlineData(4)] // on the path workers, between the tick asked and the tick due (decision 415)
    public void A_tick_with_walkers_asking_for_waypoints_and_taking_them_and_a_tick_with_orders_allocate_nothing(
        int threads
    )
    {
        // The generated map: terrain changes tile by tile, so a walker asks for a waypoint at nearly every tile.
        using var sim = MovementTests.New(out var map, threads: threads);
        Loum.TestSupport.CommandLogKit.Reserve(sim, 100_000); // decision 414: the log grows by doubling, all logging allocates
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
        Send(turn); // the queue and the walk's scratch grown once, and the path workers started
        MovementTests.Steps(sim, MovementTests.Delay + 1);
        var first = look.Units().AsValueEnumerable().Select(static u => u.Walk.Next).ToArray();

        // The units walking, asking their way on of the path workers and taking it, no command.
        var walking = Allocated.By(sim.Step, times: 100);
        var asked = look.Units().AsValueEnumerable().Select(static u => u.Walk.Next).ToArray();
        var ordered = Allocated.By(
            () =>
            {
                Send(++turn); // six orders, each a search asked, then the ticks that run them and take the answers
                MovementTests.Steps(sim, MovementTests.Delay + 1);
            },
            times: 100
        );
        var back = look.Units().AsValueEnumerable().Select(static u => u.Walk.Goal).ToArray();

        Assert.Equal((0L, 0L, 0L), walking);
        Assert.Equal((0L, 0L, 0L), ordered);
        Assert.Empty(look.Rejected); // every order had its route
        // The walk did ask its way on in those ticks: every unit is on to another waypoint, and took its last order.
        for (var i = 0; i < first.Length; i++)
        {
            Assert.NotEqual(first[i], asked[i]);
            Assert.Equal(turn % 2 == 0 ? goals[i].Item1 : goals[i].Item2, back[i]);
            Assert.NotEqual(look.Units()[i].At, look.Units()[i].Walk.Next); // walking: its order's answer taken
        }
        if (threads > 1)
            Assert.True(SimColumns.PathSearches(sim).ByWorkers > 0, "No path worker searched.");
        Assert.Equal(0L, SimColumns.UnaskedAnswers(sim)); // every answer taken was asked for (#119): a new sim's are
    }

    [Fact]
    public void Ticks_unassigning_moves_under_way_and_ordering_them_again_allocate_nothing()
    {
        // Decision 513: each unassigned move stops its unit, its mark taken off, then a new order marks it again; once
        // the walk's scratch and the units' tables exist, nothing more.
        using var sim = MovementTests.New(map: MovementTests.Grid(64), threads: 1, workers: 0);
        Loum.TestSupport.CommandLogKit.Reserve(sim, 100_000); // decision 414: the log grows by doubling, all logging allocates
        var look = MovementTests.Look.On(sim);
        var units = look.Units();
        var turn = 0;
        void Cycle()
        {
            turn++;
            for (var i = 0; i < units.Length; i++)
            {
                var y = turn % 2 == 0 ? 4_500 : 60_500;
                sim.Send(0, new MoveUnit(units[i].Id, new Position(4_500 + (i * 2_000), y)));
            }
            MovementTests.Steps(sim, 10);
            foreach (var unit in units)
                sim.Send(0, new Unassign(unit.Id));
            MovementTests.Steps(sim, 2);
        }
        for (var warm = 0; warm < 3; warm++)
            Cycle();

        var cycled = Allocated.By(Cycle, times: 20);

        Assert.Equal((0L, 0L, 0L), cycled);
        Assert.Empty(look.Rejected);
        Assert.All(look.Units(), unit => Assert.Equal(unit.At, unit.Walk.Goal)); // each stopped where it was
    }
}

/// <summary>Tests that read the process-wide native counts: xunit runs them alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MovementAllocations
{
    /// <summary>The name to give <c>[Collection]</c>.</summary>
    public const string Name = "Movement allocations";
}
