using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;
using Xunit.Abstractions;

namespace Messy.Tests.Game;

/// <summary>
/// Messy's own data, its units' bodies as written (#213, decision 474: skeletons and goblins small, orcs and trolls
/// large), under the Mosaic: orders for every unit through an edit of the map, a save and a load, and a tolerant
/// reload across a data edit. The tests of a point's walk take the data with its units as points (MovementTests), and
/// BodyTests a point beside bodies: this is the real data's own walk.
/// </summary>
public sealed class RealDataBodyTests(ITestOutputHelper output)
{
    // Decision 474: the most a walker's rounded steps take it within its radius, with Messy's 5 sub-tiles a side.
    private const double Drift = 8.6;

    private const int Edit = 40,
        Saved = 80,
        Reloaded = 120,
        Again = 160,
        Most = 8_000;

    // The sims run side by side, a checksum compared after every tick: at 1 thread, at 4, and at 1 never saved.
    private static readonly int[] Threads = [1, 4, 1];

    private static GameData Data => GameDataFileTests.Data;

    // The real data with a trait no one uses: a data edit a tolerant reload goes across, the routes as they were.
    private static readonly GameData TraitAdded = GameDataFileTests.Edited(
        "traits.yaml",
        static text =>
            text.Replace(
                "    cheerful:",
                "    reloaded: { look: { name: R, description: \"\" } }\n    cheerful:",
                StringComparison.Ordinal
            )
    );

    public static TheoryData<ulong> Seeds() => [1, 2, 3, 4, 5, 6];

    // The seed's game on the real data at `threads`, Messy's systems added under the Mosaic: goblins and trolls on odd
    // seeds, skeletons and orcs on even ones, so every unit type walks, a small body beside a large one each time.
    private static Sim New(ulong seed, int threads, out MessyMap map)
    {
        HashSet<Id<FactionEntry>> picks =
            seed % 2 == 1
                ? [Data.Id(Factions.Goblin), Data.Id(Factions.Troll)]
                : [Data.Id(Factions.Skeleton), Data.Id(Factions.Orc)];
        var sim = SimColumns.NewSplit(
            seed,
            Data,
            MessyStart.Of(Data, picks),
            threads,
            rowsPerWorker: 2,
            pathWorkers: threads - 1
        );
        map = MessySystems.Add(sim, Data);
        return sim;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void On_the_real_data_bodies_walk_their_orders_through_an_edit_a_save_and_a_tolerant_reload(ulong seed)
    {
        // Every unit sent to a tile's centre it has room at and a route to; a block of rock put down across a walker's
        // way, which must turn it; the game saved and loaded, every tick then as the sim never saved; then reloaded
        // tolerantly across a data edit that leaves the routes, every walker keeping the way it held; and every unit
        // sent again. At 1 and 4 threads alike every tick, the 4 threads' passes split; after each tick no unit stands
        // nearer than its radius, less the walk's drift, to what it can't cross or a shape; and every unit ends on the
        // goal its last order set, no order refused.
        var folder = Directory.CreateTempSubdirectory("messy-real-bodies-");
        var sims = new Sim[Threads.Length];
        var maps = new MessyMap[Threads.Length];
        for (var i = 0; i < sims.Length; i++)
            sims[i] = New(seed, Threads[i], out maps[i]);
        var never = sims.Length - 1;
        try
        {
            Assert.Equal(2, maps[0].Terrains.Kinds); // walk with large, walk with small: no point among Messy's units
            var units = BodyTests.Units.On(sims[0]);
            var look = MovementTests.Look.On(sims[0]);
            var kinds = units.All().AsValueEnumerable().Select(static u => u.Kind).Distinct().Count();
            Assert.Equal(2, kinds); // a small body and a large one walk
            var goals = new Dictionary<SimId, Position>(); // each unit's last order's goal: looked up only (D2)
            var (ticks, still, deepest, rocked) = (0, false, 0.0, false);
            for (; ticks < Most && !(still && ticks > Again + MovementTests.Delay); ticks++)
            {
                if (ticks is 0 or Again)
                    goals = Order(sims, units, maps[0], seed, ticks);
                // The rock on the first tick from `Edit` a walker is on its way, before the save.
                var edited = ticks >= Edit && ticks < Saved && !rocked ? RockAcrossAWay(sims, units) : null;
                rocked |= edited is not null;
                if (ticks == Saved)
                {
                    Assert.True(rocked, $"Seed {seed}: no walker on its way to put the rock across before the save.");
                    Reload(sims, maps, folder.FullName, Data, SaveCheck.Strict, count: never);
                }
                if (ticks == Reloaded)
                {
                    sims[never].Dispose(); // compared up to the tolerant reload, whose data the never saved lacks
                    sims = sims[..never];
                    var held = units.All();
                    Reload(sims, maps, folder.FullName, TraitAdded, SaveCheck.Tolerant, count: sims.Length);
                    units = BodyTests.Units.On(sims[0]);
                    look = MovementTests.Look.On(sims[0]);
                    // #192's B2 on bodies: the routes unchanged, each walker keeps the whole way it held.
                    (SimId, Position, Walk)[] kept =
                    [
                        .. units.All().AsValueEnumerable().Select(static u => (u.Id, u.At, u.Walk)),
                    ];
                    Assert.Equal(held.AsValueEnumerable().Select(static u => (u.Id, u.At, u.Walk)).ToArray(), kept);
                }
                else if (ticks == Saved)
                {
                    units = BodyTests.Units.On(sims[0]);
                    look = MovementTests.Look.On(sims[0]);
                }

                foreach (var sim in sims)
                    sim.Step();

                if (edited is { } walker)
                {
                    // The rock lies across its way to its next point: it turns, stands and asks its way again, or stops.
                    var after = units.All().AsValueEnumerable().First(u => u.Id == walker.Id).Walk;
                    Assert.True(
                        after.Next != walker.Walk.Next || after.Due != 0 || after.Goal != walker.Walk.Goal,
                        $"Seed {seed}: the rock didn't touch {walker.Id}'s way to {walker.Walk.Next}."
                    );
                }
                for (var i = 1; i < sims.Length; i++)
                {
                    Assert.True(
                        sims[0].Checksum() == sims[i].Checksum(),
                        $"Seed {seed}: sim {i} ({Threads[i]} thread(s)) parts from the first at tick {ticks}."
                    );
                }
                still = true;
                foreach (var (_, at, walk, kind) in units.All())
                {
                    var (tiles, shapes) = BodyTests.Clearance(maps[0], kind, at.X, at.Y);
                    var radius = maps[0].Terrains.Radius(kind);
                    deepest = Math.Max(deepest, radius - Math.Min(tiles, shapes));
                    Assert.True(
                        tiles >= radius - Drift && shapes > radius - Drift,
                        $"Seed {seed}, tick {ticks}: a unit of radius {radius} at {at}, {tiles:F1} from a closed tile, {shapes:F1} from a shape."
                    );
                    still &= at == walk.Goal && walk.Left == 0 && walk.Due == 0;
                }
                Assert.Empty(look.Rejected); // every order has a route: none refused
            }

            output.WriteLine(
                $"Seed {seed}: every unit still after {ticks} ticks, the deepest within a radius {deepest:F2} milli-tiles, {SimColumns.SplitPasses(sims[1])} passes split at 4 threads."
            );
            Assert.True(still, $"Seed {seed}: units still walking after {ticks} ticks.");
            Assert.All(units.All(), unit => Assert.Equal(goals[unit.Id], unit.At)); // none stopped short of it
            Assert.True(SimColumns.SplitPasses(sims[1]) > 0, "The 4 threads' passes never split.");
        }
        finally
        {
            foreach (var sim in sims)
                sim.Dispose();
            folder.Delete(recursive: true);
        }
    }

    // Each unit sent to a tile's centre drawn from the seed, the turn and its place, one its body has room at and a
    // route leads to from where it stands: the order's goal, each unit's, which it must end on.
    private static Dictionary<SimId, Position> Order(
        Sim[] sims,
        BodyTests.Units units,
        MessyMap map,
        ulong seed,
        int turn
    )
    {
        var goals = new Dictionary<SimId, Position>();
        var all = units.All();
        for (var i = 0; i < all.Length; i++)
        {
            var (id, at, _, kind) = all[i];
            var reference = new PathReference(map.Size, map.Size, map.Costs(kind));
            var radius = map.Terrains.Radius(kind);
            for (var draw = 0; ; draw++)
            {
                Assert.True(draw < 1_000, $"Seed {seed}: no room found for {id}.");
                var (x, y) = (Drawn(seed, turn, i, 2 * draw, map.Size), Drawn(seed, turn, i, (2 * draw) + 1, map.Size));
                var to = MessyMap.Centre(x, y);
                var (tiles, shapes) = BodyTests.Clearance(map, kind, to.X, to.Y);
                if (tiles < radius + 100 || shapes <= radius + 100) // room, and some: no goal moved (decision 440)
                    continue;
                if (reference.Cost(MovementTests.TileOf(map, at), (y * map.Size) + x) <= 0)
                    continue;
                goals[id] = to;
                break;
            }
            foreach (var sim in sims)
                sim.Send(0, new MoveUnit(id, goals[id]));
        }
        return goals;
    }

    // A block of rock, 3 tiles a side, sent to every sim, centred on the tile halfway along the first walker's way to
    // its next point that's at least 2 tiles long and asking nothing, so a way asked, a point changed or a goal let go
    // after is the rock's doing: that walker, as it was before the edit; none, and no rock, when no walker is so.
    private static (SimId Id, Position At, Walk Walk, int Kind)? RockAcrossAWay(Sim[] sims, BodyTests.Units units)
    {
        foreach (var unit in units.All())
        {
            var (at, next) = (unit.At, unit.Walk.Next);
            if (unit.Walk.Left == 0 || unit.Walk.Due != 0)
                continue;
            if (Math.Max(Math.Abs(next.X - at.X), Math.Abs(next.Y - at.Y)) < 2_000)
                continue;
            int x = ((at.X + next.X) / 2 / 1000) - 1,
                y = ((at.Y + next.Y) / 2 / 1000) - 1;
            foreach (var sim in sims)
                sim.Send(0, SetTerrain.Of(Data, Terrains.Rock, x, y, 3, 3));
            return unit;
        }
        return null;
    }

    // A tile within the map, a tile off its edge, from a hash of the seed, the turn, the unit and `at` (SplitMix64's).
    private static int Drawn(ulong seed, int turn, int unit, int at, int size)
    {
        var z = (seed * 0x9E37_79B9_7F4A_7C15UL) + ((ulong)turn << 40) + ((ulong)unit << 24) + (ulong)at;
        z = (z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D0_49BB_1331_11EBUL;
        z ^= z >> 31;
        return 1 + (int)(z % (ulong)(size - 2));
    }

    // The first `count` sims saved and loaded back on `data`, under `check`, each at its threads, Messy's systems
    // added: each replaced by its load, and its map by the load's.
    private static void Reload(Sim[] sims, MessyMap[] maps, string folder, GameData data, SaveCheck check, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var path = Path.Combine(folder, $"{i}.sav");
            using (var capture = sims[i].Capture())
                BodyTests.Write(capture, path);
            sims[i].Dispose();
            MessyMap? made = null;
            var load = Sim.Load(
                path,
                data,
                check,
                loaded => made = MessySystems.Add(loaded, data),
                Threads[i],
                rowsPerWorker: 2,
                pathWorkers: Threads[i] - 1
            );
            sims[i] = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
            maps[i] = made!; // !: the load added the systems
        }
    }
}
