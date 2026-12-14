using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Game.Systems;
using Messy.Tests.Data;
using Xunit.Abstractions;

namespace Messy.Tests.Game;

// Every mobile unit's id, position, walk and route kind.
[Loum.Ecs.Read<SimId>, Loum.Ecs.Read<Position>, Loum.Ecs.Read<Walk>, Loum.Ecs.Read<Mobile>]
public readonly partial struct BodiesQuery;

/// <summary>
/// Units with a body (decision 474): the real data with goblins of a small body, a radius of 0.2 tile, and orcs and
/// trolls of a large one, 0.4, skeletons none. Each pair of a kind of movement and a body is a route kind whose cells
/// the radius closes in C# as the routes close them; a walker keeps its radius off every map object's shape, every
/// tile it can't cross and the map's edge, threads a gap its body fits and goes round one it doesn't; orders, edits
/// and loads never leave a unit within its radius; JPSW refuses a body.
/// </summary>
public sealed class BodyTests(ITestOutputHelper output)
{
    /// <summary>The bodies the test's data adds: what <see cref="Bodied"/>'s units take.</summary>
    internal const int SmallRadius = 200,
        LargeRadius = 400;

    /// <summary>
    /// The real data with bodies of the test's own, on its points copy (#213): goblins small, orcs and trolls large,
    /// skeletons a point, so a point walks beside bodies.
    /// </summary>
    internal static readonly GameData Bodied = GameDataFileTests.EditedPoints("units.yaml", WithBodies);

    /// <summary>Its terrains and route kinds.</summary>
    internal static readonly MessyTerrains Terrains = MessyTerrains.Of(Bodied);

    /// <summary>The route kinds of the goblins' small body and the orcs' and trolls' large one.</summary>
    internal static readonly int Small = Terrains.Kind(MessyTerrains.Walk, "small"),
        Large = Terrains.Kind(MessyTerrains.Walk, "large");

    private static readonly HashSet<Id<FactionEntry>> Picks = [Bodied.Id(Factions.Goblin), Bodied.Id(Factions.Orc)];

    /// <summary>
    /// The real units.yaml, its text <paramref name="units"/>, with a `bodies:` section and goblins small, orcs and
    /// trolls large.
    /// </summary>
    internal static string WithBodies(string units)
    {
        const string Goblin = "mobile: { speed: 2.5 }\n";
        const string Big = "mobile: { speed: 1.5 }";
        Assert.Contains(Goblin, units, StringComparison.Ordinal);
        Assert.Contains(Big, units, StringComparison.Ordinal);
        return units
                .Replace(Goblin, "mobile: { speed: 2.5, body: small }\n", StringComparison.Ordinal)
                .Replace(Big, "mobile: { speed: 1.5, body: large }", StringComparison.Ordinal)
            + "\nbodies:\n  types:\n    small: { radius: 0.2 }\n    large: { radius: 0.4 }\n";
    }

    // The test's data's start, goblins and orcs, Messy's systems added: on the generated map, or on `map`.
    internal static Sim New(MessyMap? map = null, ulong seed = 1, int threads = 1, Search search = Search.Mosaic) =>
        New(out _, map, seed, threads, search);

    // The same, with the map the walk walks on, `made`.
    internal static Sim New(
        out MessyMap made,
        MessyMap? map = null,
        ulong seed = 1,
        int threads = 1,
        Search search = Search.Mosaic
    )
    {
        var sim = SimColumns.NewSplit(
            seed,
            Bodied,
            MessyStart.Of(Bodied, Picks),
            threads,
            rowsPerWorker: 4,
            pathWorkers: threads - 1
        );
        made = map is null
            ? MessySystems.Add(sim, Bodied, MovementSystem.SearchDelay, search)
            : MessySystems.Add(sim, map, search: search);
        return sim;
    }

    /// <summary>Each unit's id, position, walk and route kind, by id.</summary>
    internal sealed class Units : IWatcher
    {
        private readonly BodiesQuery _units;

        private Units(WatchSetup setup) => _units = BodiesQuery.Build(setup.View);

        public void Watch(in Tick tick) { }

        /// <summary>Every mobile unit now, by id.</summary>
        public (SimId Id, Position At, Walk Walk, int Kind)[] All()
        {
            var units = new List<(SimId, Position, Walk, int)>();
            foreach (var chunk in _units.Chunks)
            {
                for (var i = 0; i < chunk.Count; i++)
                    units.Add((chunk.SimId[i], chunk.Position[i], chunk.Walk[i], chunk.Mobile[i].Kind));
            }
            return [.. units.AsValueEnumerable().OrderBy(static u => u.Item1)];
        }

        /// <summary>The first unit of route kind <paramref name="kind"/>, by id.</summary>
        public (SimId Id, Position At, Walk Walk, int Kind) First(int kind) =>
            All().AsValueEnumerable().First(unit => unit.Kind == kind);

        /// <summary>The watcher of <paramref name="sim"/>'s units.</summary>
        public static Units On(Sim sim)
        {
            Units? units = null;
            sim.Watch(setup => units = new Units(setup));
            return units!; // !: Watch ran the factory
        }
    }

    /// <summary>The save <paramref name="capture"/> written to <paramref name="path"/>, waited for.</summary>
    internal static void Write(SaveData capture, string path) => capture.WriteAsync(path).GetAwaiter().GetResult();

    /// <summary>
    /// A map of <paramref name="size"/> tiles a side of the test's terrains, each the one <paramref name="terrain"/>
    /// gives, with <paramref name="placed"/> of FootprintTests' objects on it.
    /// </summary>
    internal static MessyMap Map(int size, Func<int, int, string> terrain, params PlacedObject[] placed) =>
        FootprintTests.With(MovementTests.Map(size, terrain, Terrains), placed);

    /// <summary>
    /// How far the point (<paramref name="x"/>, <paramref name="y"/>), milli-tiles in doubles, lies from what a unit of
    /// <paramref name="kind"/> can't cross by its terrain, a tile of it or past the map's edge, and from a map object's
    /// shape on <paramref name="map"/>, 0 inside one; each up to a tile and more.
    /// </summary>
    internal static (double Tiles, double Shapes) Clearance(MessyMap map, int kind, double x, double y)
    {
        var tiles = double.MaxValue;
        int column = (int)Math.Floor(x / 1000),
            row = (int)Math.Floor(y / 1000);
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                int tx = column + dx,
                    ty = row + dy;
                var off = tx < 0 || ty < 0 || tx >= map.Size || ty >= map.Size;
                if (!off && map.Terrains.Cost(kind, map.At(tx, ty)) != 0)
                    continue;
                double across = Math.Max(Math.Max(tx * 1000.0 - x, 0), x - ((tx + 1) * 1000.0)),
                    down = Math.Max(Math.Max(ty * 1000.0 - y, 0), y - ((ty + 1) * 1000.0));
                tiles = Math.Min(tiles, Math.Sqrt((across * across) + (down * down)));
            }
        }
        var shapes = double.MaxValue;
        foreach (var placed in map.Placed)
        {
            if (Math.Abs(placed.At.X - x) > 3_000 || Math.Abs(placed.At.Y - y) > 3_000)
                continue;
            if (map.Objects.Shapes(placed.Entry) is not { } drawn)
                continue;
            shapes = Math.Min(shapes, ToShapes(drawn, placed.At.X, placed.At.Y, x, y));
        }
        return (tiles, shapes);
    }

    // The distance from (x, y) to `shapes` standing at (atX, atY), in doubles: 0 inside one by the even-odd rule.
    private static double ToShapes(Shapes shapes, int atX, int atY, double x, double y)
    {
        var least = double.MaxValue;
        for (var shape = 0; shape < shapes.Count; shape++)
        {
            var inside = false;
            foreach (var ring in shapes[shape])
            {
                for (var i = 0; i < ring.Count; i++)
                {
                    double ax = atX + ring[i].X,
                        ay = atY + ring[i].Y,
                        bx = atX + ring[(i + 1) % ring.Count].X,
                        by = atY + ring[(i + 1) % ring.Count].Y;
                    least = Math.Min(least, ToSegment(x, y, ax, ay, bx, by));
                    if ((ay > y) != (by > y) && x < ax + ((y - ay) * (bx - ax) / (by - ay)))
                        inside = !inside;
                }
            }
            if (inside)
                return 0;
        }
        return least;
    }

    private static double ToSegment(double x, double y, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax,
            dy = by - ay,
            length = (dx * dx) + (dy * dy);
        var along = length == 0 ? 0 : Math.Clamp((((x - ax) * dx) + ((y - ay) * dy)) / length, 0, 1);
        return Math.Sqrt(Math.Pow(ax + (along * dx) - x, 2) + Math.Pow(ay + (along * dy) - y, 2));
    }

    // The first point of the line from `from` to `to`, sampled every milli-tile along its longer axis at its exact
    // points, nearer than the radius of `kind` less `slack` milli-tiles to a tile it can't cross or the map's edge, or
    // within it of a shape (touching a cut there); null when none is.
    private static (double X, double Y)? Nearer(MessyMap map, int kind, Position from, Position to, double slack)
    {
        var least = map.Terrains.Radius(kind) - slack - 1e-6;
        var steps = Math.Max(1, Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y)));
        for (var step = 0; step <= steps; step++)
        {
            double x = from.X + ((to.X - from.X) * (double)step / steps),
                y = from.Y + ((to.Y - from.Y) * (double)step / steps);
            var (tiles, shapes) = Clearance(map, kind, x, y);
            if (tiles < least || shapes < least)
                return (x, y);
        }
        return null;
    }

    [Fact]
    public void Each_unit_takes_the_route_kind_of_its_kind_of_movement_and_its_body()
    {
        using var sim = New(Map(64, static (_, _) => "grass"));

        var kinds = Units.On(sim).All().AsValueEnumerable().Select(static unit => unit.Kind).Distinct().ToArray();

        Assert.Equal(3, Terrains.Kinds); // skeletons a point, among the data's units
        Assert.Equal((SmallRadius, LargeRadius), (Terrains.Radius(Small), Terrains.Radius(Large)));
        Assert.Equal([Small, Large], kinds); // goblins first by id, then orcs
    }

    [Fact]
    public void Units_with_a_body_are_refused_under_jpsw()
    {
        using var sim = SimColumns.NewSplit(
            1,
            Bodied,
            MessyStart.Of(Bodied, Picks),
            1,
            rowsPerWorker: 4,
            pathWorkers: 0
        );

        var error = Assert.Throws<InvalidOperationException>(() => MessySystems.Add(sim, Bodied, Search.Jpsw));

        Assert.Equal(
            "Units move with bodies under `--search jpsw`: `walk with large` (0.4 tile), `walk with small` (0.2 tile). JPSW is frozen (decision 433) and keeps no body's radius (decision 474): run under the Mosaic, `--search mosaic`, or give these units no body.",
            error.Message
        );
    }

    // A table of map objects at `n` sub-tiles a side for the closing test: a diamond, a square and an octagon.
    private static MessyObjects Posts(int n) =>
        new(
            n,
            [
                (
                    "tree",
                    new Shapes([
                        [
                            [(-150, 0), (0, -150), (150, 0), (0, 150)],
                        ],
                    ])
                ),
                (
                    "boulder",
                    new Shapes([
                        [
                            [(-250, -250), (250, -250), (250, 250), (-250, 250)],
                        ],
                    ])
                ),
                (
                    "post",
                    new Shapes([
                        [
                            [
                                (-120, -50),
                                (-50, -120),
                                (50, -120),
                                (120, -50),
                                (120, 50),
                                (50, 120),
                                (-50, 120),
                                (-120, 50),
                            ],
                        ],
                    ])
                ),
            ]
        );

    [Fact]
    public void A_radius_closes_the_cells_in_csharp_that_it_closes_in_the_routes_at_every_size_and_radius()
    {
        // Decision 474's rule, as decision 466 has C# keep the routes' own: a cell, a whole tile or a cut tile's open
        // sub-tile, is closed where its centre, floored, is within the radius of a shape, or nearer than it to a tile
        // the kind can't cross or the map's edge. Checked against the routes' line test of one point at each cell's
        // centre, which is clear exactly where its leaf is open and nothing grown covers it, for route kinds of radius
        // 0 to half a tile, on a map of water and rock with posts placed to the milli-tile, at 2, 4, 5 and 8 a side.
        int[] radii = [0, 1, 100, 141, 150, 199, 250, 300, 400, 499, 500];
        var terrains = new MessyTerrains(
            [("grass", [("walk", 1L)]), ("dirt", [("walk", 2L)]), ("water", []), ("rock", [])],
            [.. radii.AsValueEnumerable().Select(static (radius, i) => ("walk", i == 0 ? null : $"b{i:00}", radius))]
        );
        var random = new Random(474);
        foreach (var n in TileMasks.Sides)
        {
            const int Size = 24;
            var tiles = new byte[Size * Size];
            for (var i = 0; i < tiles.Length; i++)
            {
                var shut = random.Next(100) < 6;
                tiles[i] = (byte)(
                    shut ? 2 + random.Next(2)
                    : random.Next(100) < 20 ? 1
                    : 0
                ); // water or rock, dirt, grass
            }
            var placed = new List<PlacedObject>();
            for (var i = 0; i < 60; i++)
            {
                var at = new Position(random.Next(Size * 1000), random.Next(Size * 1000));
                placed.Add(new PlacedObject(at, random.Next(3)));
            }
            var map = new MessyMap(terrains, Size, tiles, Posts(n), [.. placed]);
            using var sim = MovementTests.New(map: map);
            var routes = SimColumns.Maps(sim)[0];
            var (open, closed) = (0, 0);
            for (var kind = 0; kind < terrains.Kinds; kind++)
            {
                for (var y = 0; y < Size; y++)
                {
                    for (var x = 0; x < Size; x++)
                    {
                        var cells = map.Cut(x, y) ? n : 1;
                        var side = 1000 / cells;
                        for (var down = 0; down < cells; down++)
                        {
                            for (var across = 0; across < cells; across++)
                            {
                                var centre = new Position(
                                    (x * 1000) + (across * side) + (side / 2),
                                    (y * 1000) + (down * side) + (side / 2)
                                );
                                var crossed = map.CellCost(kind, map.CellOf(centre, 0, 0)) != 0;
                                var clear = routes.Clear(
                                    kind,
                                    new MapPoint(centre.X, centre.Y),
                                    new MapPoint(centre.X, centre.Y)
                                );
                                Assert.True(
                                    crossed == clear,
                                    $"At {n} a side, radius {terrains.Radius(kind)}: the cell centred at {centre} is {(crossed ? "open" : "closed")} in C# and {(clear ? "open" : "closed")} in the routes."
                                );
                                if (terrains.Radius(kind) > 0 && map.Terrains.Cost(kind, map.At(x, y)) != 0)
                                    (open, closed) = clear ? (open + 1, closed) : (open, closed + 1);
                            }
                        }
                    }
                }
            }
            Assert.True(closed > 100 && open > 1_000, $"At {n} a side: {closed} closed, {open} open.");
        }
    }

    public static TheoryData<ulong> Seeds() => [1, 2, 3, 4, 5, 6];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void On_six_seeds_maps_every_line_a_body_walks_keeps_its_radius_off_what_it_cant_cross(ulong seed)
    {
        // Each seed's generated map, trees and boulders on it, goblins small and orcs large, every unit sent near a
        // corner. After each tick each unit stands its radius off every tile it can't cross, the map's edge and every
        // shape, a milli-tile's rounding aside, and the lines its walk holds, the rest of its step and on to its next
        // point, rounded the same, and between the points it holds after it, its cuts' and wraps', exactly, sampled
        // every milli-tile. And every unit arrives on its goal.
        using var sim = New(out var map, seed: seed);
        var units = Units.On(sim);
        MovementTests.Send(sim, [.. units.All().AsValueEnumerable().Select(static u => u.Id)], 0);
        var seen = new HashSet<(Position, Position)>();
        var goals = new Dictionary<SimId, Position>();
        var (ticks, still, held) = (0, false, 0);
        for (; ticks < 4_000 && !(still && ticks > MovementTests.Delay); ticks++)
        {
            sim.Step();
            if (ticks == 0)
            {
                foreach (var (id, _, walk, _) in units.All())
                    goals[id] = walk.Goal;
            }
            still = true;
            foreach (var (_, at, walk, kind) in units.All())
            {
                var (tiles, shapes) = Clearance(map, kind, at.X, at.Y);
                var radius = map.Terrains.Radius(kind);
                Assert.True(
                    tiles >= radius - 1 && shapes > radius - 1,
                    $"Seed {seed}: a unit of radius {radius} at {at}, {tiles:F1} from a closed tile, {shapes:F1} from a shape."
                );
                Position[] rounded = [at, walk.Left > 0 ? walk.StepEnd : at, walk.Next];
                Position[] exact = [walk.Next, .. new[] { walk.Cut1, walk.Cut2, walk.Cut3 }[..walk.CutsLeft]];
                foreach (var (points, slack) in new[] { (rounded, 1.0), (exact, 0.0) })
                {
                    for (var i = 1; i < points.Length; i++)
                    {
                        var (from, onto) = (points[i - 1], points[i]);
                        if (from == onto || !seen.Add((from, onto)))
                            continue;
                        held += slack == 0 ? 1 : 0;
                        var near = Nearer(map, kind, from, onto, slack);
                        Assert.True(
                            near is null,
                            $"Seed {seed}: the line {from} to {onto}, of radius {radius}, at {near}."
                        );
                    }
                }
                still &= at == walk.Goal && walk.Left == 0 && walk.Due == 0;
            }
        }
        output.WriteLine($"Seed {seed}: every unit still after {ticks} ticks, {held} lines held between points.");
        Assert.True(still, $"Seed {seed}: units still walking after {ticks} ticks.");
        Assert.All(units.All(), unit => Assert.Equal(goals[unit.Id], unit.At));
    }

    [Fact]
    public void A_small_body_threads_a_gap_a_large_one_goes_round()
    {
        // A column of boulders, squares half a tile a side, 1.2 tiles apart along x = 12.5 from y = 2.5 to 20.5: gaps
        // of 0.7 tile between them. A goblin, radius 0.2, fits one, its centre more than 0.2 off both sides somewhere
        // a sub-tile's centre is (5 a side); an orc, 0.4, doesn't (2 × 0.4 > 0.7), and goes round the column's end.
        // Each sent from (8.5, 12.5) to (16.5, 12.5).
        var placed = ValueEnumerable
            .Range(0, 16)
            .Select(static k => new PlacedObject(new Position(12_500, 2_500 + (k * 1_200)), 1))
            .ToArray();
        var map = Map(24, static (_, _) => "grass", placed);
        using var sim = New(map);
        var units = Units.On(sim);
        var (goblin, orc) = (units.First(Small).Id, units.First(Large).Id);
        Position start = new(8_500, 12_500),
            to = new(16_500, 12_500);
        sim.Send(0, new MoveUnit(goblin, start));
        sim.Send(0, new MoveUnit(orc, start with { Y = 13_500 }));
        Walked(sim, units, [goblin, orc], 1_000);
        sim.Send(0, new MoveUnit(goblin, to));
        sim.Send(0, new MoveUnit(orc, to with { Y = 13_500 }));

        var paths = Walked(sim, units, [goblin, orc], 2_000);

        // Where each crossed the column's line, x = 12,500.
        var crossings = paths.AsValueEnumerable().Select(path => Crossing(path, 12_500)).ToArray();
        Assert.InRange(crossings[0], 2_750, 20_250); // through a gap
        Assert.True(
            crossings[1] < 2_250 - LargeRadius || crossings[1] > 20_750 + LargeRadius,
            $"The orc crossed at {crossings[1]}."
        );
        Assert.Equal((to, to with { Y = 13_500 }), (paths[0][^1], paths[1][^1]));
    }

    /// <summary>
    /// Each of <paramref name="ids"/>' positions every tick until each stands on its goal, <paramref name="most"/> ticks
    /// at most.
    /// </summary>
    /// <exception cref="InvalidOperationException">Some still walk after that.</exception>
    internal static List<Position>[] Walked(Sim sim, Units units, SimId[] ids, int most)
    {
        var paths = ids.AsValueEnumerable().Select(static _ => new List<Position>()).ToArray();
        for (var tick = 0; tick < most; tick++)
        {
            sim.Step();
            var all = units.All();
            var still = true;
            for (var i = 0; i < ids.Length; i++)
            {
                var unit = all.AsValueEnumerable().First(u => u.Id == ids[i]);
                paths[i].Add(unit.At);
                still &=
                    tick > MovementTests.Delay
                    && unit.At == unit.Walk.Goal
                    && unit.Walk.Left == 0
                    && unit.Walk.Due == 0;
            }
            if (still)
                return paths;
        }
        throw new InvalidOperationException("Units still walking.");
    }

    // The y where `path` first crosses x = `line`, between the two positions either side of it.
    private static double Crossing(List<Position> path, int line)
    {
        for (var i = 1; i < path.Count; i++)
        {
            var (a, b) = (path[i - 1], path[i]);
            if ((a.X - line) * (long)(b.X - line) > 0 || a.X == b.X)
                continue;
            return a.Y + ((b.Y - a.Y) * (double)(line - a.X) / (b.X - a.X));
        }
        throw new InvalidOperationException("The path never crossed the line.");
    }

    [Fact]
    public void An_order_onto_a_point_within_a_bodys_radius_goes_where_it_has_room()
    {
        // An orc sent to a point 100 milli-tiles off water, and to one inside a tree's grown diamond but outside its
        // shape: each goes to its cell's centre, where its body has room, and stands there, 400 or more off each.
        var map = Map(
            24,
            static (x, y) => (x, y) == (10, 10) ? "water" : "grass",
            new PlacedObject(new Position(14_500, 10_500), 0)
        );
        using var sim = New(map);
        var units = Units.On(sim);
        var orc = units.First(Large).Id;

        sim.Send(0, new MoveUnit(orc, new Position(11_100, 10_500)));
        Walked(sim, units, [orc], 1_000);
        var byWater = units.All().AsValueEnumerable().First(u => u.Id == orc).At;
        sim.Send(0, new MoveUnit(orc, new Position(14_500, 10_000))); // 350 off the diamond's top, inside its grown room
        Walked(sim, units, [orc], 1_000);
        var byTree = units.All().AsValueEnumerable().First(u => u.Id == orc).At;

        Assert.Equal(MessyMap.Centre(11, 10), byWater);
        Assert.True(Clearance(map, Large, byWater.X, byWater.Y).Tiles >= LargeRadius);
        Assert.True(Clearance(map, Large, byTree.X, byTree.Y).Shapes > LargeRadius, $"At {byTree}.");
        Assert.NotEqual(new Position(14_500, 10_000), byTree);
    }

    [Fact]
    public void An_edit_bringing_rock_within_a_bodys_radius_moves_it_off_and_has_a_walker_go_round()
    {
        // An orc standing 150 off tile (9, 10)'s edge, and a goblin walking along y = 12.85, 150 off row 13: tile
        // (9, 10) and the row of tiles (6..18, 13) turned to rock. The orc is moved to its tile's centre, 500 off, and
        // so is the goblin, from where it walked, asking its way on from there; it arrives on its goal, every tick its
        // radius off the rock.
        var map = Map(32, static (_, _) => "grass");
        using var sim = New(map);
        var units = Units.On(sim);
        var (goblin, orc) = (units.First(Small).Id, units.First(Large).Id);
        sim.Send(0, new MoveUnit(orc, new Position(10_150, 10_500)));
        sim.Send(0, new MoveUnit(goblin, new Position(4_500, 12_850)));
        Walked(sim, units, [goblin, orc], 1_000);
        var goal = new Position(20_500, 12_850);
        sim.Send(0, new MoveUnit(goblin, goal));
        MovementTests.Steps(sim, 30);
        sim.Send(0, SetTerrain.Of(Bodied, Messy.Content.Terrains.Rock, 9, 10, 1, 1));
        sim.Send(0, SetTerrain.Of(Bodied, Messy.Content.Terrains.Rock, 6, 13, 13, 1));
        sim.Step();

        var moved = units.All().AsValueEnumerable().First(u => u.Id == orc).At;
        Assert.Equal(MessyMap.Centre(10, 10), moved);
        var paths = Walked(sim, units, [goblin], 2_000);
        foreach (var at in paths[0])
            Assert.True(Clearance(map, Small, at.X, at.Y).Tiles >= SmallRadius - 1, $"The goblin at {at}.");
        Assert.Equal(goal, paths[0][^1]); // its goal far from the rock: as it was
    }

    [Fact]
    public void An_edit_bringing_rock_within_a_bodys_radius_of_its_way_has_it_stand_and_ask_again()
    {
        // A goblin walking east along y = 12.85 toward (24.5, 12.85), tile (15, 13) turned to rock while it's some
        // tiles short of it: its way passes 150 off the rock, clear for a point, cut by its radius of 200 alone, its
        // own room untouched (decision 474's `KeepClear`). It stands where it is that very tick, asking its way on,
        // where it would have walked on past the rock's edge; every tick its radius off the rock, and it arrives.
        var map = Map(32, static (_, _) => "grass");
        using var sim = New(map);
        var units = Units.On(sim);
        var goblin = units.First(Small).Id;
        sim.Send(0, new MoveUnit(goblin, new Position(4_500, 12_850)));
        Walked(sim, units, [goblin], 1_000);
        var goal = new Position(24_500, 12_850);
        sim.Send(0, new MoveUnit(goblin, goal));
        MovementTests.Steps(sim, 20);
        var before = units.All().AsValueEnumerable().First(u => u.Id == goblin);
        sim.Send(0, SetTerrain.Of(Bodied, Messy.Content.Terrains.Rock, 15, 13, 1, 1));
        sim.Step();

        var after = units.All().AsValueEnumerable().First(u => u.Id == goblin);
        Assert.True(before.Walk.Left > 0 && before.At.X < 12_000, $"Not walking short of the rock: {before}.");
        Assert.True(map.LineClear(Terrains.Kind(MessyTerrains.Walk), before.At, before.Walk.Next)); // a point's way
        Assert.False(map.LineClear(Small, before.At, before.Walk.Next));
        Assert.Equal(before.At, after.At);
        Assert.True(after.Walk.Left == 0 && after.Walk.Due != 0, $"It should stand and ask its way on: {after.Walk}.");
        var paths = Walked(sim, units, [goblin], 2_000);
        foreach (var at in paths[0])
            Assert.True(Clearance(map, Small, at.X, at.Y).Tiles >= SmallRadius - 1, $"The goblin at {at}.");
        Assert.Equal(goal, paths[0][^1]);
    }

    [Fact]
    public void A_sim_of_bodies_saves_and_loads_walking_on_as_it_never_saved()
    {
        // The test's data on its generated map, every unit sent to a corner, saved on its way: a load keeps up with the
        // sim never saved, every column and the checksum, at 1 and 4 threads.
        static Sim Played(int threads)
        {
            var sim = New(threads: threads);
            MovementTests.Send(sim, [.. Units.On(sim).All().AsValueEnumerable().Select(static u => u.Id)], 0);
            MovementTests.Steps(sim, 40);
            return sim;
        }

        Assert.Empty(SaveKit.Continuation(Bodied, Played, static loaded => MessySystems.Add(loaded, Bodied), 200));
    }

    [Fact]
    public void A_tolerant_load_across_a_larger_body_moves_a_unit_left_within_its_radius()
    {
        // An orc standing 450 off water, room for 0.4; the data edited to a large body of 0.5. Loaded across the edit,
        // tolerantly, onto the same ground: the orc is moved to its tile's centre, 500 off, among the moved, its route
        // kind's new radius the routes' own.
        string Ground(int x, int y) => (x, y) == (10, 10) ? "water" : "grass";
        using var played = New(Map(24, Ground));
        var units = Units.On(played);
        var orc = units.First(Large).Id;
        var near = new Position(11_450, 10_200);
        played.Send(0, new MoveUnit(orc, near));
        Walked(played, units, [orc], 1_000);
        Assert.Equal(near, units.All().AsValueEnumerable().First(u => u.Id == orc).At);
        var folder = Directory.CreateTempSubdirectory("messy-bodies-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            using (var capture = played.Capture())
                Write(capture, path);
            var data = Directory.CreateDirectory(Path.Combine(folder.FullName, "data"));
            var text = WithBodies(GameDataFileTests.PointsText("units.yaml"))
                .Replace("large: { radius: 0.4 }", "large: { radius: 0.5 }", StringComparison.Ordinal);
            GameDataFileTests.WritePoints(data.FullName, ("units.yaml", text));
            var edited = GameData
                .LoadFolder(data.FullName, LoumGame.Definition, Path.Combine(GameDataFileTests.Root, "Messy", "Art"))
                .Data!; // !: it loads, as the data with bodies does
            var map = MovementTests.Map(24, Ground, MessyTerrains.Of(edited));
            var load = Sim.Load(path, edited, SaveCheck.Tolerant, loaded => MessySystems.Add(loaded, map), 1);
            using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");

            var after = Units.On(loaded).All().AsValueEnumerable().First(u => u.Id == orc);

            Assert.Equal(MessyMap.Centre(11, 10), after.At);
            Assert.Equal(500, map.Terrains.Radius(after.Kind));
            Assert.Contains(
                new LoadNote(LoadChange.Repaired, LoadItem.Component, "Messy::Game::Position", "walk with large", 1),
                load.Report
            );
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

/// <summary>
/// A tick of bodies walking allocates nothing (CSharpRules X5, decision 49): the native counts are process-wide, so
/// alone.
/// </summary>
[Collection(MovementAllocations.Name)]
public sealed class BodyAllocationTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_tick_with_bodies_walking_and_a_tick_with_orders_allocate_nothing(int threads)
    {
        // Decision 49 for bodies: the lines a walk asks of the routes, the closed cells read, the wraps held off every
        // corner given, as a walk of points does nothing more on the managed heap nor natively.
        using var sim = BodyTests.New(threads: threads);
        Loum.TestSupport.CommandLogKit.Reserve(sim, 100_000); // decision 414: the log grows by doubling, all logging allocates
        var look = MovementTests.Look.On(sim);
        var ids = MovementTests.Ids(sim);
        var turn = 0;
        MovementTests.Send(sim, ids, turn); // the queue and the walk's scratch grown once, the path workers started
        MovementTests.Steps(sim, MovementTests.Delay + 1);
        var first = look.Units().AsValueEnumerable().Select(static u => u.Walk.Next).ToArray();

        var walking = Allocated.By(sim.Step, times: 100);
        var asked = look.Units().AsValueEnumerable().Select(static u => u.Walk.Next).ToArray();
        var ordered = Allocated.By(
            () =>
            {
                MovementTests.Send(sim, ids, ++turn);
                MovementTests.Steps(sim, MovementTests.Delay + 1);
            },
            times: 100
        );

        Assert.Equal((0L, 0L, 0L), walking);
        Assert.Equal((0L, 0L, 0L), ordered);
        Assert.Empty(look.Rejected); // every order had its route
        for (var i = 0; i < first.Length; i++)
            Assert.NotEqual(first[i], asked[i]); // every body walked on to another waypoint meanwhile
        if (threads > 1)
            Assert.True(SimColumns.PathSearches(sim).ByWorkers > 0, "No path worker searched.");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Keeping_bodies_clear_of_an_edit_allocates_nothing_more_than_the_edit(int threads)
    {
        // Rock laid on tiles (30, 21) to (40, 21) while half the units walk east along y = 20.85, 150 off it, still
        // short of it, and the others stand there beside it, then pulled down and each unit sent back to its start: a
        // cycle whose edit stands every walker (`KeepClear`'s line test) and moves every stander (`MoveOff`'s room
        // test), every radius 200 or 400. The same cycle with the units on y = 40.85, the same edits of the same map,
        // touches none. An edit rebuilds the routes and allocates as it does (decision 432), never a tick's work;
        // keeping the bodies clear adds nothing to it, managed or native: both cycles allocate alike.
        (long, long, long) Cycled(bool near)
        {
            using var sim = BodyTests.New(BodyTests.Map(64, static (_, _) => "grass"), threads: threads);
            Loum.TestSupport.CommandLogKit.Reserve(sim, 100_000); // decision 414: the log grows by doubling, all logging allocates
            var look = MovementTests.Look.On(sim);
            var ids = MovementTests.Ids(sim);
            Assert.InRange(ids.Count, 2, 10); // the standers, at 31.5 + i, all beside the rock's 11 tiles
            var row = near ? 20_850 : 40_850;
            Position Start(int i) => new(i % 2 == 0 ? 4_500 + (i * 1_000) : 31_500 + (i * 1_000), row);
            var rock = SetTerrain.Of(BodyTests.Bodied, Messy.Content.Terrains.Rock, 30, 21, 11, 1);
            var grass = rock with { Terrain = BodyTests.Bodied.Id(Messy.Content.Terrains.Grass).AsRef };
            void Home()
            {
                for (var i = 0; i < ids.Count; i++)
                    sim.Send(0, new MoveUnit(ids[i], Start(i)));
                MovementTests.Steps(sim, 600);
            }
            void Walk()
            {
                for (var i = 0; i < ids.Count; i += 2)
                    sim.Send(0, new MoveUnit(ids[i], new Position(60_500, row)));
                MovementTests.Steps(sim, MovementTests.Delay + 1);
            }
            Home();

            var cycled = Allocated.By(
                () =>
                {
                    Walk();
                    sim.Send(0, rock);
                    sim.Step();
                    sim.Send(0, grass);
                    sim.Step();
                    Home();
                },
                times: 5
            );

            Walk();
            sim.Send(0, rock);
            sim.Step();
            var units = look.Units();
            for (var i = 0; i < ids.Count; i++)
            {
                var unit = units.AsValueEnumerable().First(u => u.Id == ids[i]);
                var touched = i % 2 == 0 ? unit.Walk.Left == 0 && unit.Walk.Due != 0 : unit.At != Start(i);
                Assert.True(near == touched, $"Unit {i}, {(near ? "near" : "far")}: {unit}.");
            }
            Assert.Empty(look.Rejected);
            return cycled;
        }

        Assert.Equal(Cycled(near: false), Cycled(near: true));
    }
}
