using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;
using Xunit.Abstractions;

namespace Messy.Tests.Game;

/// <summary>
/// Decision 474's way out (PR #198's review): a walker's points are rounded to the milli-tile off the lines it walks,
/// re-aimed at its waypoint from each, so a body can stand a few milli-tiles inside its radius; every line out of such a
/// point that moves no nearer to what it stands too near is open, so no order, edit or answer leaves it stuck. Measured:
/// how deep a body stands inside its radius, never past <see cref="MostDepth"/>.
/// </summary>
public sealed class BodyWayOutTests(ITestOutputHelper output)
{
    /// <summary>
    /// How deep inside its radius a body may stand, in milli-tiles: the rounding drift of a walk from the line it was
    /// tested on, simulated at 8.6 at most with Messy's sub-tiles of 200 (5 a side), 15.2 with 125 (8 a side), and
    /// 1.9 across whole tiles: 16 holds at every side.
    /// </summary>
    internal const double MostDepth = 16;

    /// <summary>The review's seeds, and 167, the one that sends a body back (`ReachedBack`).</summary>
    public static TheoryData<ulong> Seeds => [.. ReviewSeeds, ReachedBack];

    // The review's seeds: the probe's, and those a walk hugging trees is looked for on.
    private static readonly ulong[] ReviewSeeds = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

    // The seed whose probe has a body's step end where it has no room, so the probe asks what it means to: seed 1's
    // until Messy's systems moved to Messy.Game.Systems, which reseeded their streams; of seeds 1 to 64, 52's alone
    // then; since they were renamed to <Responsibility>System (#354), reseeding them again, of seeds 1 to 700, 167's
    // and 635's alone: the first.
    private const ulong ReachedBack = 167;

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Random_orders_and_edits_leave_no_body_stuck(ulong seed)
    {
        // The review's probe: on the test data's generated map, six bodies each sent somewhere new every few ticks, the
        // map edited every 97 ticks, and each body whose step ends where it has no room sent back to its start on that
        // very tick and sent nowhere else after (an order asked from its step's end, which left seeds 1 and 2 with a
        // body stuck for good before the way out). Then every body is sent to the map's middle: each stands where an
        // order there goes, or where no route leads on, and no body ever stood deeper inside its radius than MostDepth.
        // Seed ReachedBack has a body sent back, so the probe asks what it means to.
        using var sim = BodyTests.New(out var map, seed: seed);
        var units = BodyTests.Units.On(sim);
        var routes = SimColumns.Maps(sim)[0];
        var random = new Random((int)seed * 7_919);
        var bodies = units
            .All()
            .AsValueEnumerable()
            .Where(u => map.Terrains.Radius(u.Kind) > 0)
            .Take(6)
            .Select(static u => (u.Id, u.At))
            .ToArray();
        var next = bodies.AsValueEnumerable().Select(_ => random.Next(1, 40)).ToArray();
        var orders = new int[bodies.Length];
        var targeted = new bool[bodies.Length];
        var (worst, sent) = (0.0, 0);
        for (var tick = 0; tick < 1_800; tick++)
        {
            for (var i = 0; i < bodies.Length; i++)
            {
                // Thirty orders each at most, and none to a body sent back: so it stands where that order left it.
                if (next[i] != tick || orders[i] == 30 || targeted[i])
                    continue;
                sim.Send(0, new MoveUnit(bodies[i].Id, Somewhere(map, random)));
                (next[i], orders[i]) = (tick + random.Next(5, 90), orders[i] + 1);
            }
            if (tick % 97 == 50)
                sim.Send(0, Edit(map, random));
            sim.Step();
            var all = units.All();
            for (var i = 0; i < bodies.Length; i++)
            {
                var (_, at, walk, kind) = all.AsValueEnumerable().First(u => u.Id == bodies[i].Id);
                worst = Math.Max(worst, Depth(map, kind, at));
                if (targeted[i] || walk.Left <= 0 || map.LineClear(kind, walk.StepEnd, walk.StepEnd))
                    continue;
                sim.Send(0, new MoveUnit(bodies[i].Id, bodies[i].At));
                (targeted[i], sent) = (true, sent + 1);
            }
        }
        var middle = new Position((map.Size * 500) + 300, (map.Size * 500) + 300);
        foreach (var (id, _) in bodies)
            sim.Send(0, new MoveUnit(id, middle));
        Settle(sim, units, [.. bodies.AsValueEnumerable().Select(static b => b.Id)], 4_000);

        output.WriteLine(
            $"Seed {seed}: {sent} orders from a step's end with no room; deepest {worst:F2} milli-tiles in."
        );
        foreach (var (id, _) in bodies)
        {
            var (_, at, _, kind) = units.All().AsValueEnumerable().First(u => u.Id == id);
            var goal = map.Reachable(kind, middle);
            Assert.True(
                goal == at
                    || goal is not { } g
                    || !routes.Reaches(kind, new MapPoint(at.X, at.Y), new MapPoint(g.X, g.Y)),
                $"Seed {seed}: body {id} of radius {map.Terrains.Radius(kind)} stuck at {at}, short of {goal}."
            );
        }
        Assert.InRange(worst, 0, MostDepth);
        if (seed == ReachedBack)
            Assert.True(sent > 0, "No body's step ended where it had no room: find the seed that does again.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_order_on_every_tick_of_a_walk_hugging_trees_is_taken(bool large)
    {
        // A body's walk on a seed's map that passes trees within a few milli-tiles of its radius; on each tick of it, in
        // a sim of its own, the body sent back where it came from: it gets there.
        var (seed, goal, ticks) = Hugging(large);
        foreach (var tick in ticks)
        {
            using var sim = BodyTests.New(out var map, seed: seed);
            var units = BodyTests.Units.On(sim);
            var (id, start, _, kind) = units.First(large ? BodyTests.Large : BodyTests.Small);
            sim.Send(0, new MoveUnit(id, goal));
            MovementTests.Steps(sim, tick);
            sim.Send(0, new MoveUnit(id, start));
            Settle(sim, units, [id], 3_000);
            var at = units.All().AsValueEnumerable().First(u => u.Id == id).At;
            Assert.True(
                at == map.Reachable(kind, start),
                $"Ordered on tick {tick}: it stands at {at}, short of {start}."
            );
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_edit_beside_a_walk_hugging_trees_on_every_tick_leaves_it_on_its_way(bool large)
    {
        // The same walk; on each tick of it, in a sim of its own, rock laid on the tile two tiles ahead of the body and
        // one aside, which its way may pass within its radius (KeepClear, standing it where it is to ask again), or
        // not. It gets where an order to its goal now goes, or stands where no route leads there.
        var (seed, goal, ticks) = Hugging(large);
        foreach (var tick in ticks)
        {
            using var sim = BodyTests.New(out var map, seed: seed);
            var units = BodyTests.Units.On(sim);
            var routes = SimColumns.Maps(sim)[0];
            var (id, _, _, kind) = units.First(large ? BodyTests.Large : BodyTests.Small);
            sim.Send(0, new MoveUnit(id, goal));
            MovementTests.Steps(sim, tick);
            var (_, at, walk, _) = units.All().AsValueEnumerable().First(u => u.Id == id);
            var (dx, dy) = (Math.Sign(walk.Next.X - at.X), Math.Sign(walk.Next.Y - at.Y));
            int x = Math.Clamp((at.X / 1_000) + (2 * dx) - dy, 0, map.Size - 1),
                y = Math.Clamp((at.Y / 1_000) + (2 * dy) + dx, 0, map.Size - 1);
            sim.Send(0, SetTerrain.Of(BodyTests.Bodied, Terrains.Rock, x, y, 1, 1));
            Settle(sim, units, [id], 3_000);
            var stands = units.All().AsValueEnumerable().First(u => u.Id == id).At;
            var to = map.Reachable(kind, goal);
            Assert.True(
                to == stands
                    || to is not { } point
                    || !routes.Reaches(kind, new MapPoint(stands.X, stands.Y), new MapPoint(point.X, point.Y)),
                $"Rock at ({x}, {y}) on tick {tick}: it stands at {stands}, short of {to}."
            );
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_slanted_gap_just_over_twice_the_radius_is_gone_round_and_an_order_on_every_tick_taken(bool large)
    {
        // Two boulders, squares half a tile a side, set apart along (3, 1) so their facing corners are just over twice
        // the body's radius apart: the line between them square to the gap, slanted, keeps the radius off both by under
        // a milli-tile, but the cells it passes have their centres within the radius, so no route nor line takes it and
        // the body goes round. On each tick of its walk from one side to the other, sent back: it gets there.
        var radius = large ? BodyTests.LargeRadius : BodyTests.SmallRadius;
        // The corners' offset: 801.3 and 401.0, twice the radius and a milli-tile at most.
        var (dx, dy) = large ? (760, 254) : (380, 128);
        Assert.InRange(Math.Sqrt((dx * dx) + (dy * dy)) - (2 * radius), 0.5, 1.5);
        Position first = new(10_500, 10_500),
            second = new(first.X + 500 + dx, first.Y + 500 + dy), // top left corner (dx, dy) past the first's
            middle = new(first.X + 250 + (dx / 2), first.Y + 250 + (dy / 2)),
            from = new(middle.X + (3 * dy), middle.Y - (3 * dx)),
            onto = new(middle.X - (3 * dy), middle.Y + (3 * dx));
        MessyMap Made() =>
            BodyTests.Map(24, static (_, _) => "grass", new PlacedObject(first, 1), new PlacedObject(second, 1));
        Assert.True(Gap(Made(), first, second) > 2 * radius, "The boulders' facing corners are over twice it apart.");
        var walked = Walk(Made(), large, from, onto);
        Assert.True(walked.Count > 10, "It walked from one side to the other.");
        Assert.DoesNotContain(
            walked,
            at => Math.Abs(AlongAxis(middle, dx, dy, at)) <= radius && OffAxis(middle, dx, dy, at) <= 100
        ); // never between the corners: round the boulders
        for (var tick = 1; tick < walked.Count; tick++)
        {
            var map = Made();
            using var sim = BodyTests.New(map);
            var units = BodyTests.Units.On(sim);
            var (id, _, _, kind) = units.First(large ? BodyTests.Large : BodyTests.Small);
            sim.Send(0, new MoveUnit(id, from));
            Settle(sim, units, [id], 3_000);
            sim.Send(0, new MoveUnit(id, onto));
            MovementTests.Steps(sim, tick);
            sim.Send(0, new MoveUnit(id, from));
            Settle(sim, units, [id], 3_000);
            var at = units.All().AsValueEnumerable().First(u => u.Id == id).At;
            Assert.True(at == map.Reachable(kind, from), $"Ordered on tick {tick}: it stands at {at}.");
        }
    }

    [Fact]
    public void A_kinds_radius_is_in_its_route_tables_hash_and_a_points_hash_is_as_before()
    {
        // Decision 474 (PR #198's review): on a map of grass alone, no object on it, a body's tables are a point's, no
        // leaf closed nor step dropped (a tile's centre is half a tile from the map's edge), yet its lines keep its
        // radius off the edge, so its tables' hash holds the radius; a point's is the one a sim with no body has.
        static string Grass(int x, int y) => "grass";
        using var sim = BodyTests.New(BodyTests.Map(48, Grass));
        var routes = SimColumns.Maps(sim)[0];
        using var plain = MovementTests.New(map: MovementTests.Map(48, Grass));
        var point = BodyTests.Terrains.Kind(MessyTerrains.Walk);
        ulong[] hashes =
        [
            routes.TablesHash(point),
            routes.TablesHash(BodyTests.Small),
            routes.TablesHash(BodyTests.Large),
        ];

        output.WriteLine($"Hashes: {hashes[0]:x16}, {hashes[1]:x16}, {hashes[2]:x16}.");
        Assert.Equal(3, hashes.AsValueEnumerable().Distinct().Count());
        Assert.Equal(SimColumns.Maps(plain)[0].TablesHash(0), hashes[0]);
    }

    [Fact]
    public void A_tolerant_reload_changing_only_a_bodys_radius_pulls_its_walkers_afresh()
    {
        // Decisions 474 and 475: a goblin walking round a block of water holds a cut's or a wrap's points; saved. Loaded
        // tolerantly across an edit of a terrain's look, the routes are the save's and it keeps the way it holds.
        // Across an edit of its body's radius alone, 0.2 to 0.25 tile, its kind's tables hash apart (the radius is in
        // them though no leaf or step need change), the routes aren't the save's, and its way is pulled afresh, the
        // held points let go.
        static string Ground(int x, int y) => x >= 10 && x <= 13 && y >= 6 && y <= 11 ? "water" : "grass";
        using var played = BodyTests.New(BodyTests.Map(24, Ground));
        var units = BodyTests.Units.On(played);
        var goblin = units.First(BodyTests.Small).Id;
        played.Send(0, new MoveUnit(goblin, new Position(5_500, 12_500)));
        BodyTests.Walked(played, units, [goblin], 2_000);
        played.Send(0, new MoveUnit(goblin, new Position(18_500, 4_500)));
        Walk held = default;
        for (var tick = 0; tick < 600 && held.CutsLeft == 0; tick++)
        {
            played.Step();
            held = units.All().AsValueEnumerable().First(u => u.Id == goblin).Walk;
        }
        Assert.True(held.CutsLeft > 0, "The goblin never held a cut's or a wrap's points.");
        var folder = Directory.CreateTempSubdirectory("messy-bodies-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            using (var capture = played.Capture())
                BodyTests.Write(capture, path);

            var look = Reloaded(
                path,
                folder.FullName,
                "look",
                ("{ look: { name: Dirt },", "{ look: { name: Mud },"),
                null
            );
            var radius = Reloaded(
                path,
                folder.FullName,
                "radius",
                null,
                ("small: { radius: 0.2 }", "small: { radius: 0.25 }")
            );

            Assert.True(look.Kept);
            Assert.Equal((held.Next, held.CutsLeft, held.Cut1), (look.Walk.Next, look.Walk.CutsLeft, look.Walk.Cut1));
            Assert.False(radius.Kept);
            Assert.Equal(0, radius.Walk.CutsLeft);
            Assert.Equal(held.Goal, radius.Walk.Goal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        // The save at `path` loaded tolerantly across the test's data with `map` replaced in map.yaml's text and `units`
        // in units.yaml's, in a folder `name` of its own: what its repairs were told of the routes, and the goblin's walk.
        (bool? Kept, Walk Walk) Reloaded(
            string path,
            string under,
            string name,
            (string From, string To)? map,
            (string From, string To)? body
        )
        {
            var data = Directory.CreateDirectory(Path.Combine(under, name));
            var mapText = GameDataFileTests.PointsText("map.yaml");
            var unitsText = BodyTests.WithBodies(GameDataFileTests.PointsText("units.yaml"));
            if (map is { } m)
            {
                Assert.Contains(m.From, mapText, StringComparison.Ordinal);
                mapText = mapText.Replace(m.From, m.To, StringComparison.Ordinal);
            }
            if (body is { } u)
            {
                Assert.Contains(u.From, unitsText, StringComparison.Ordinal);
                unitsText = unitsText.Replace(u.From, u.To, StringComparison.Ordinal);
            }
            GameDataFileTests.WritePoints(data.FullName, ("map.yaml", mapText), ("units.yaml", unitsText));
            var edited = GameData
                .LoadFolder(data.FullName, LoumGame.Definition, Path.Combine(GameDataFileTests.Root, "Messy", "Art"))
                .Data!; // !: it loads, as the data with bodies does
            var onto = MovementTests.Map(24, Ground, MessyTerrains.Of(edited));
            RoutesProbe? probe = null;
            var load = Sim.Load(
                path,
                edited,
                SaveCheck.Tolerant,
                loaded =>
                {
                    MessySystems.Add(loaded, onto);
                    loaded.Add(_ => probe = new RoutesProbe());
                },
                1
            );
            using var sim = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
            var walk = BodyTests.Units.On(sim).All().AsValueEnumerable().First(u => u.Id == goblin).Walk;
            return (probe!.Kept, walk); // !: Add ran the factory
        }
    }

    // A system that keeps what a load's repairs are told of the routes (decision 475).
    private sealed class RoutesProbe : ISystem, ILoadRepair
    {
        public bool? Kept { get; private set; }

        public void Run(in Tick tick) { }

        public void Repair(LoadRepairs repairs) => Kept = repairs.RoutesKept;
    }

    // How far inside the radius of a unit of `kind` the point `at` lies on `map`, in milli-tiles: what's nearer than it
    // of a tile it can't cross, the map's edge or a shape; 0 or less outside.
    private static double Depth(MessyMap map, int kind, Position at)
    {
        var (tiles, shapes) = BodyTests.Clearance(map, kind, at.X, at.Y);
        return map.Terrains.Radius(kind) - Math.Min(tiles, shapes);
    }

    // A point drawn on `map`, to the milli-tile.
    private static Position Somewhere(MessyMap map, Random random) =>
        new(random.Next(0, map.Size * 1_000), random.Next(0, map.Size * 1_000));

    // A rectangle of one to three tiles a side turned to rock, water or grass, drawn on `map`.
    private static SetTerrain Edit(MessyMap map, Random random)
    {
        int width = random.Next(1, 4),
            height = random.Next(1, 4),
            x = random.Next(0, map.Size - width),
            y = random.Next(0, map.Size - height);
        var terrain = random.Next(3) switch
        {
            0 => Terrains.Rock,
            1 => Terrains.Water,
            _ => Terrains.Grass,
        };
        return SetTerrain.Of(BodyTests.Bodied, terrain, x, y, width, height);
    }

    // Steps `sim` until each of `ids` stands on its goal, nothing asked, `most` ticks at most.
    private static void Settle(Sim sim, BodyTests.Units units, SimId[] ids, int most)
    {
        for (var tick = 0; tick < most; tick++)
        {
            sim.Step();
            var still = tick > MovementTests.Delay;
            foreach (var (id, at, walk, _) in units.All())
            {
                if (Array.IndexOf(ids, id) >= 0)
                    still &= at == walk.Goal && walk.Left == 0 && walk.Due == 0;
            }
            if (still)
                return;
        }
    }

    // A walk of the first small or large body to a goal drawn on a grid of the map, on the first of the review's seeds
    // whose map has one whose way, between its points tick by tick, passes within 5 milli-tiles of its radius off a tree's
    // shape: its seed, its goal, and the ticks round where it does. (Seed 1's had one until Messy's systems moved to
    // Messy.Game.Systems, which reseeded their streams.)
    private static (ulong Seed, Position Goal, int[] Ticks) Hugging(bool large)
    {
        foreach (var seed in ReviewSeeds)
        {
            if (HuggingOn(seed, large) is { } found)
                return (seed, found.Goal, found.Ticks);
        }
        throw new InvalidOperationException("No walk on the review's seeds' maps hugs a tree.");
    }

    // The same on `seed`'s map alone; none when no walk there hugs a tree.
    private static (Position Goal, int[] Ticks)? HuggingOn(ulong seed, bool large)
    {
        for (var gy = 1; gy < 8; gy++)
        {
            for (var gx = 1; gx < 8; gx++)
            {
                using var sim = BodyTests.New(out var map, seed: seed);
                var units = BodyTests.Units.On(sim);
                var (id, before, _, kind) = units.First(large ? BodyTests.Large : BodyTests.Small);
                var goal = map.Reachable(kind, new Position(gx * map.Size * 125, gy * map.Size * 125));
                if (goal is not { } to)
                    continue;
                sim.Send(0, new MoveUnit(id, to));
                var hugging = new List<int>();
                for (var tick = 1; tick < 600; tick++)
                {
                    sim.Step();
                    var (_, at, walk, _) = units.All().AsValueEnumerable().First(u => u.Id == id);
                    if (Nearest(map, kind, before, at) < map.Terrains.Radius(kind) + 5)
                        hugging.Add(tick);
                    before = at;
                    if (tick > MovementTests.Delay && at == walk.Goal && walk.Left == 0 && walk.Due == 0)
                        break;
                }
                if (hugging.Count == 0)
                    continue;
                var (first, last) = (Math.Max(1, hugging[0] - 6), Math.Min(hugging[^1] + 6, hugging[0] + 40));
                return (to, [.. ValueEnumerable.Range(first, last - first + 1)]);
            }
        }
        return null;
    }

    // The least distance from a shape on `map` of the straight way from `a` to `b`, sampled every milli-tile.
    private static double Nearest(MessyMap map, int kind, Position a, Position b)
    {
        var steps = Math.Max(1, Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y)));
        var least = double.MaxValue;
        for (var i = 0; i <= steps; i++)
        {
            double x = a.X + ((b.X - a.X) * (double)i / steps),
                y = a.Y + ((b.Y - a.Y) * (double)i / steps);
            least = Math.Min(least, BodyTests.Clearance(map, kind, x, y).Shapes);
        }
        return least;
    }

    // The positions of the first small or large body on `map` walking from `from` to `onto`, every tick.
    private static List<Position> Walk(MessyMap map, bool large, Position from, Position onto)
    {
        using var sim = BodyTests.New(map);
        var units = BodyTests.Units.On(sim);
        var id = units.First(large ? BodyTests.Large : BodyTests.Small).Id;
        sim.Send(0, new MoveUnit(id, from));
        Settle(sim, units, [id], 3_000);
        sim.Send(0, new MoveUnit(id, onto));
        return BodyTests.Walked(sim, units, [id], 3_000)[0];
    }

    // How far apart two boulders standing at `first` and `second` are, in doubles: the nearest of their corners, the
    // second down and right of the first along both axes.
    private static double Gap(MessyMap map, Position first, Position second)
    {
        var ring = map.Objects.Shapes(1)![0][0]; // !: a boulder has a shape
        var (right, bottom) = (int.MinValue, int.MinValue);
        var (left, top) = (int.MaxValue, int.MaxValue);
        for (var i = 0; i < ring.Count; i++)
        {
            (left, top) = (Math.Min(left, ring[i].X), Math.Min(top, ring[i].Y));
            (right, bottom) = (Math.Max(right, ring[i].X), Math.Max(bottom, ring[i].Y));
        }
        double across = second.X + left - (first.X + right),
            down = second.Y + top - (first.Y + bottom);
        return Math.Sqrt((across * across) + (down * down));
    }

    // Where `at` lies along the gap's axis, the line from corner to corner through `middle` along (dx, dy), from
    // `middle`: milli-tiles, signed.
    private static double AlongAxis(Position middle, int dx, int dy, Position at) =>
        (((double)at.X - middle.X) * dx + (((double)at.Y - middle.Y) * dy)) / Math.Sqrt((dx * dx) + (dy * dy));

    // How far `at` lies off the gap's axis: milli-tiles.
    private static double OffAxis(Position middle, int dx, int dy, Position at) =>
        Math.Abs((((double)at.X - middle.X) * -dy) + (((double)at.Y - middle.Y) * dx))
        / Math.Sqrt((dx * dx) + (dy * dy));
}
