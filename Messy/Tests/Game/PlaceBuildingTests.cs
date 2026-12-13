using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Game.Tables;
using Messy.Tests.Data;
#if LOUM_NAMES
using System.Text.RegularExpressions;
#endif

namespace Messy.Tests.Game;

// Every entity that stands but doesn't walk: a building's, every unit of the test data being mobile.
[Loum.Ecs.Read<SimId>, Loum.Ecs.Read<Position>, Loum.Ecs.Without<Mobile>]
public readonly partial struct StandingQuery;

/// <summary>
/// A building placed in play (#280, decisions 497 and 498): an object kind after the map objects', its footprint's
/// outline its shapes, put on the map by <see cref="PlaceBuilding"/> on its tick when <c>Placement.Check</c> lets it,
/// the map's masks and routes edited as a <see cref="SetTerrain"/> edits them, so walkers go round it and units on it
/// are moved off.
/// </summary>
public sealed class PlaceBuildingTests
{
    // The real data with its units as points (#213), as the walk's tests'.
    private static GameData Points => GameDataFileTests.Points;

    // `size` tiles of grass, `water` its tiles of water, the data's map objects and buildings its kinds.
    private static MessyMap Map(GameData data, int size, (int X, int Y)[]? water = null, PlacedObject[]? placed = null)
    {
        var terrains = MessyTerrains.Of(data);
        var tiles = new byte[size * size];
        Array.Fill(tiles, (byte)terrains.Place(Terrains.Grass));
        foreach (var (x, y) in water ?? [])
            tiles[(y * size) + x] = (byte)terrains.Place(Terrains.Water);
        return new MessyMap(terrains, size, tiles, MessyObjects.Of(data), placed ?? []);
    }

    private static PlaceBuilding Warehouse(int x, int y) => PlaceBuilding.Of(Points, Buildings.Warehouse, x, y);

    // The warehouse's kind on `map`: its number in the map's buildings, after the map objects.
    private static int WarehouseKind(MessyMap map) =>
        map.Objects.BuildingKind(map.Objects.Buildings.Index.NumberOf(Buildings.Warehouse));

    // Unit 1: its id, where it stands and its tile.
    private static (SimId Unit, Position At, int X, int Y) First(MovementTests.Look look)
    {
        var (unit, at, _) = look.Units()[0];
        return (unit, at, at.X / 1000, at.Y / 1000);
    }

    [Fact]
    public void The_datas_buildings_are_kinds_after_its_map_objects_named_by_their_section()
    {
        var objects = MessyObjects.Of(Points);
        var buildings = objects.Buildings;
        var warehouse = buildings.Index.NumberOf(Buildings.Warehouse);

        Assert.Equal(objects.MapObjects + buildings.Index.Count, objects.Count);
        Assert.Equal("buildings.warehouse", objects.Keys[objects.BuildingKind(warehouse)]);
        Assert.Equal(buildings.Shapes(warehouse), objects.Shapes(objects.BuildingKind(warehouse)));
        Assert.True(objects.IsBuilding(objects.BuildingKind(warehouse)));
        Assert.False(objects.IsBuilding(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => objects.RefOf(objects.BuildingKind(warehouse)));
        Assert.Equal(warehouse, objects.BuildingNumber(objects.BuildingKind(warehouse)));
        Assert.Throws<ArgumentOutOfRangeException>(() => objects.BuildingNumber(0)); // a map object's kind
    }

    // Decision 506, amended: a presenter's rules, read from the data, are the sim's, which its handler makes from its
    // map's tables: every building on every tile of the seed's map, its trees and a warehouse placed on it, answered the
    // same, each tile's status among it.
    [Fact]
    public void The_presenters_rules_answer_as_the_sims_on_every_tile()
    {
        using var sim = Placed(out var map);
        var data = GameDataFileTests.Data;
        var theirs = PlacementRules.Of(data);
        var ours = new PlacementRules(map.Objects.Buildings, map.Terrains);
        var (answer, expected) = (new PlaceAnswer(theirs), new PlaceAnswer(ours));
        var (refused, free) = (0, 0);

        for (var number = 0; number < map.Objects.Buildings.Index.Count; number++)
        {
            var building = map.Objects.Buildings.Index.RefOf(number);
            for (var tile = 0; tile < map.Size * map.Size; tile++)
            {
                var (x, y) = (tile % map.Size, tile / map.Size);
                Placement.Check(map, theirs, building, x, y, answer);
                Placement.Check(map, ours, building, x, y, expected);
                Assert.True(expected.Refusal == answer.Refusal, $"{building} at ({x}, {y})");
                Assert.Equal(expected.Tiles.ToArray(), answer.Tiles.ToArray());
                (refused, free) = expected.Refusal is null ? (refused, free + 1) : (refused + 1, free);
            }
        }
        Assert.True(refused > 0 && free > 0, $"{refused} refused, {free} free: both must be asked.");
    }

    // Each refusal, said by its reason, the tick it runs: a building placed already blocks the next on the same
    // tick, commands running in the order sent.
    [Fact]
    public void A_placement_the_check_refuses_is_rejected_with_its_reason_and_changes_nothing()
    {
        using var sim = MovementTests.New(out var map, map: Map(Points, 64, water: [(40, 40)]));
        var look = MovementTests.Look.On(sim);

        sim.Send(0, Warehouse(20, 20));
        sim.Send(0, Warehouse(21, 21)); // over the first
        sim.Send(0, Warehouse(0, 30)); // its west column off the map
        sim.Send(0, Warehouse(40, 39)); // its top row on water
        sim.Send(0, new PlaceBuilding(default, 50, 50));
        sim.Step();

        Assert.Equal(
            [
                (int)PlaceRefusal.Blocked,
                (int)PlaceRefusal.OffMap,
                (int)PlaceRefusal.NotBuildable,
                (int)PlaceRefusal.NoSuchBuilding,
            ],
            look.Rejected.AsValueEnumerable().Select(static r => r.Reason).ToArray()
        );
        Assert.Equal(1, map.Placed.Length);
        Assert.Equal(1L, map.Edits);
    }

    // Decision 490: a map read from a file takes no edit, whatever the place.
    [Fact]
    public void On_a_read_only_map_a_placement_is_rejected_read_only()
    {
        var readOnly = Map(Points, 64);
        readOnly = new MessyMap(readOnly.Terrains, 64, [.. readOnly.Tiles], readOnly.Objects, []) { ReadOnly = true };
        using var sim = MovementTests.New(out var map, map: readOnly);
        var look = MovementTests.Look.On(sim);

        sim.Send(0, Warehouse(20, 20));
        sim.Step();

        Assert.Equal(
            [(int)PlaceRefusal.ReadOnlyMap],
            look.Rejected.AsValueEnumerable().Select(static r => r.Reason).ToArray()
        );
        Assert.Equal((0, 0L), (map.Placed.Length, map.Edits));
    }

    // Decision 498: a walker whose way the warehouse cuts goes round it and gets there, never on a point it blocks.
    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_walker_goes_round_a_building_placed_across_its_way(Search search)
    {
        using var sim = MovementTests.New(out var map, map: Map(Points, 64), search: search);
        var look = MovementTests.Look.On(sim);
        var (unit, _, x, y) = First(look);
        var goal = MessyMap.Centre(x + 12, y);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);

        sim.Send(0, new MoveUnit(unit, goal));
        sim.Send(0, Warehouse(x + 6, y));
        var there = false;
        for (var tick = 0; tick < 2_000 && !there; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            Assert.True(map.Cost(byFoot, at) != 0, $"On a blocked point at {at}, tick {sim.Tick}.");
            there = at == goal && walk.Left == 0;
        }

        Assert.True(there);
        Assert.Empty(look.Rejected);
    }

    // Decision 442: each unit standing where the building goes is moved off it, as off a tile an edit closed: under
    // the Mosaic onto a free sub-tile, under JPSW, which closes the footprint's tiles whole, off its tiles.
    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void Each_unit_standing_where_a_building_is_placed_is_moved_off_it(Search search)
    {
        using var sim = MovementTests.New(out var map, map: Map(Points, 64), search: search);
        var look = MovementTests.Look.On(sim);
        var (_, _, x, y) = First(look);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);
        var standing = look.Units().AsValueEnumerable().Count(unit => OnWarehouse(unit.At, x, y));

        sim.Send(0, Warehouse(x, y));
        sim.Step();

        Assert.Empty(look.Rejected);
        Assert.True(
            standing > 1,
            $"{standing} unit(s) on the warehouse's tiles, fewer than two: the test wouldn't show each moved off."
        );
        foreach (var (unit, at, _) in look.Units())
        {
            Assert.True(map.Cost(byFoot, at) != 0, $"Unit {unit.Value} left on a blocked point at {at}.");
            Assert.False(OnWarehouse(at, x, y), $"Unit {unit.Value} left on the warehouse at {at}.");
        }
    }

    // True when `at` is on a tile of a warehouse standing on tile (x, y): the three columns round x, rows y and y + 1.
    private static bool OnWarehouse(Position at, int x, int y)
    {
        var (tx, ty) = (at.X / 1000, at.Y / 1000);
        return tx >= x - 1 && tx <= x + 1 && ty >= y && ty <= y + 1;
    }

    // Decision 474: an orc beside the warehouse's site, its tile left free but its radius over the footprint, is moved
    // to where its body has room, as an edit's rock moves it; and a goblin standing on the site, the same.
    [Fact]
    public void A_body_the_building_leaves_no_room_is_moved_where_its_radius_clears_it()
    {
        var data = BodyTests.Bodied;
        var tiles = new byte[32 * 32];
        Array.Fill(tiles, (byte)BodyTests.Terrains.Place(Terrains.Grass));
        var map = new MessyMap(BodyTests.Terrains, 32, tiles, MessyObjects.Of(data), []);
        using var sim = BodyTests.New(map);
        var units = BodyTests.Units.On(sim);
        var (goblin, orc) = (units.First(BodyTests.Small).Id, units.First(BodyTests.Large).Id);
        // The warehouse on tile (12, 10) covers columns 11 to 13: the orc 200 west of its edge, x = 11,000.
        var besideIt = new Position(10_800, 10_500);
        sim.Send(0, new MoveUnit(orc, besideIt));
        sim.Send(0, new MoveUnit(goblin, MessyMap.Centre(12, 10)));
        BodyTests.Walked(sim, units, [goblin, orc], 1_000);
        Assert.Equal(besideIt, units.All().AsValueEnumerable().First(u => u.Id == orc).At);
        Assert.Equal(MessyMap.Centre(12, 10), units.All().AsValueEnumerable().First(u => u.Id == goblin).At);

        sim.Send(0, PlaceBuilding.Of(data, Buildings.Warehouse, 12, 10));
        sim.Step();

        Assert.Single(map.Placed.ToArray(), static placed => placed.At == MessyMap.Centre(12, 10));
        foreach (var (id, radius) in new[] { (orc, BodyTests.LargeRadius), (goblin, BodyTests.SmallRadius) })
        {
            var (_, at, _, kind) = units.All().AsValueEnumerable().First(u => u.Id == id);
            var (clearOfTiles, clearOfShapes) = BodyTests.Clearance(map, kind, at.X, at.Y);
            Assert.True(clearOfShapes >= radius - 1, $"Unit {id.Value} at {at}, {clearOfShapes} off the warehouse.");
            Assert.True(clearOfTiles >= radius - 1, $"Unit {id.Value} at {at}, {clearOfTiles} off a closed tile.");
        }
        Assert.NotEqual(besideIt, units.All().AsValueEnumerable().First(u => u.Id == orc).At);
    }

    // The same sim whatever its threads: a placement is a command, run in its turn on the sim's thread.
    [Fact]
    public void A_placement_gives_the_same_checksum_on_one_thread_and_four()
    {
        ulong Run(int threads)
        {
            using var sim = MovementTests.New(threads: threads, map: Map(Points, 64));
            var (unit, _, x, y) = First(MovementTests.Look.On(sim));
            sim.Send(0, new MoveUnit(unit, MessyMap.Centre(x + 12, y)));
            sim.Send(0, Warehouse(x + 6, y));
            for (var tick = 0; tick < 200; tick++)
                sim.Step();
            return sim.Checksum();
        }

        Assert.Equal(Run(1), Run(4));
    }

    // Decision 470: a turn wraps round a building's outer corners alone, never the corners of a hole inside it, a free
    // tile its covered ones ring.
    [Fact]
    public void A_turn_wraps_round_a_buildings_outer_corners_and_none_of_its_holes()
    {
        var ring = BuildingIndices.Own(("ring", true, TileGrid.Of("###", "#.#", "###")));
        var grid = MovementTests.Grid(64);
        var objects = new MessyObjects(MessyObjects.MessySubTiles, [], ring);
        var map = new MessyMap(
            grid.Terrains,
            64,
            [.. grid.Tiles],
            objects,
            [new PlacedObject(MessyMap.Centre(30, 30), objects.BuildingKind(0))]
        );
        using var sim = MovementTests.New(map: map, search: Search.Mosaic); // the walk routes the map, as Corners asks
        MapPoint walker = new(25_000, 25_000),
            turn = new(40_000, 30_500),
            after = new(25_000, 36_000);

        var corners = map.Corners(map.Terrains.Kind(MessyTerrains.Walk), 0, walker, turn, after).ToArray();

        // The outline's outer corners, the ring from 29,000 to 32,000 each way; its hole the square 30,000 to 31,000.
        MapPoint[] outer = [new(29_000, 29_000), new(32_000, 29_000), new(29_000, 32_000), new(32_000, 32_000)];
        Assert.Contains(corners, corner => outer.AsSpan().Contains(corner));
        Assert.DoesNotContain(corners, static c => c.X is >= 30_000 and <= 31_000 && c.Y is >= 30_000 and <= 31_000);
    }

    // The data's own start, its map the seed's, saved with its tables (decision 449), a warehouse placed on the first tile
    // that takes one.
    private static Sim Placed(out MessyMap map)
    {
        var data = GameDataFileTests.Data;
        HashSet<Id<FactionEntry>> picks = [data.Id(Factions.Goblin), data.Id(Factions.Orc)];
        var sim = new Sim(1, data, MessyStart.Of(data, picks));
        map = MessySystems.Add(sim, data);
        var buildings = map.Objects.Buildings;
        var warehouse = data.Id(Buildings.Warehouse).AsRef;
        var answer = new PlaceAnswer(buildings.MostTiles);
        var rules = new PlacementRules(buildings, map.Terrains);
        var (x, y) = (-1, -1);
        for (var tile = 0; tile < map.Size * map.Size && x < 0; tile++)
        {
            Placement.Check(map, rules, warehouse, tile % map.Size, tile / map.Size, answer);
            if (answer.Refusal is null)
                (x, y) = (tile % map.Size, tile / map.Size);
        }
        Assert.True(x >= 0, "The seed's map has no place for a warehouse.");
        sim.Send(0, PlaceBuilding.Of(data, Buildings.Warehouse, x, y));
        sim.Step();
        var placed = map;
        Assert.Contains(map.Placed.ToArray(), p => placed.Objects.IsBuilding(p.Entry));
        return sim;
    }

    // A sim of `data`'s start on `map`, under the Mosaic, its bodies' radii the data's.
    private static Sim OnMap(GameData data, MessyMap map)
    {
        HashSet<Id<FactionEntry>> picks = [data.Id(Factions.Goblin), data.Id(Factions.Orc)];
        var sim = new Sim(1, data, MessyStart.Of(data, picks));
        MessySystems.Add(sim, map);
        return sim;
    }

    // MessyMap.Add is the map's making for one object, with no handler: a map given a warehouse in play holds what a map
    // made with it holds, its objects and masks, which kinds cross it and every cell a body's radius closes (decision
    // 474), with a tree beside it and without. PlaceBuilding's handler (the Buildings system) calls it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_map_given_a_building_by_add_is_the_map_made_with_it(bool tree)
    {
        var data = GameDataFileTests.Data; // with bodies, so a radius closes cells round it
        var trees = tree ? new[] { new PlacedObject(MessyMap.Centre(9, 10), MessyObjects.Of(data).Place("tree")) } : [];
        var played = Map(data, 24, placed: trees);
        var warehouse = new PlacedObject(MessyMap.Centre(11, 10), WarehouseKind(played));

        played.Add(warehouse);
        var made = Map(data, 24, placed: [.. trees, warehouse]);

        Assert.Equal(made.Placed.ToArray(), played.Placed.ToArray());
        Assert.Equal(made.Masks(), played.Masks());
        Assert.Equal(made.MapObjects(), played.MapObjects());
        Assert.Equal(1L, played.Edits);
        Assert.Contains(played.Terrains.Radii(), static radius => radius > 0);
        for (var kind = 0; kind < played.Terrains.Kinds; kind++)
        {
            Assert.Equal(made.Crossable(kind), played.Crossable(kind));
            for (var y = 0; y < 24; y++)
            {
                for (var x = 0; x < 24; x++)
                    Assert.True(made.Closed(kind, x, y) == played.Closed(kind, x, y), $"kind {kind}, tile ({x}, {y})");
            }
        }
    }

    // MessyMap.Remove undoes Add (#280): a map given a warehouse and then rid of it is the map made with what's left, its
    // objects and masks, which kinds cross it, every cell a radius closes and whether it's judged by sub-tile; alone, it's
    // the bare map again. Masks are joined, so what's left keeps its own: a tree on a tile it cut, or a second warehouse
    // overlapping it (Add checks no placement), the sub-tiles they block there staying blocked.
    [Theory]
    [InlineData("none")]
    [InlineData("tree")]
    [InlineData("warehouse")]
    public void A_map_rid_of_a_building_by_remove_is_the_map_made_without_it(string beside)
    {
        var data = GameDataFileTests.Data; // with bodies, so a radius closes cells round it
        var bare = Map(data, 24);
        var warehouse = new PlacedObject(MessyMap.Centre(11, 10), WarehouseKind(bare));
        var cut = bare.Objects.Footprint(warehouse.Entry, warehouse.At)!; // !: a warehouse has a footprint
        PlacedObject[] left = beside switch
        {
            "tree" => [new PlacedObject(MessyMap.Centre(cut.From.X, cut.From.Y), bare.Objects.Place("tree"))],
            "warehouse" => [new PlacedObject(MessyMap.Centre(12, 10), warehouse.Entry)],
            _ => [],
        };
        foreach (var each in left) // so a removal clearing every tile the warehouse cut fails
        {
            var other = bare.Objects.Footprint(each.Entry, each.At)!;
            Assert.True(other.Cuts(cut.From.X, cut.From.Y) || other.Cuts(cut.From.X + 1, cut.From.Y), beside);
        }
        var played = Map(data, 24, placed: left);
        played.Add(warehouse);

        played.Remove(warehouse);
        var made = Map(data, 24, placed: left);

        Assert.Equal(2L, played.Edits);
        Assert.Equal(made.Placed.ToArray(), played.Placed.ToArray());
        Assert.Equal(made.Masks(), played.Masks());
        Assert.Equal(made.MapObjects(), played.MapObjects());
        Assert.Equal(made.BySubTile, played.BySubTile);
        for (var kind = 0; kind < played.Terrains.Kinds; kind++)
        {
            Assert.Equal(made.Crossable(kind), played.Crossable(kind));
            for (var y = 0; y < 24; y++)
            {
                for (var x = 0; x < 24; x++)
                {
                    Assert.True(made.Closed(kind, x, y) == played.Closed(kind, x, y), $"kind {kind}, tile ({x}, {y})");
                    Assert.True(made.Cut(x, y) == played.Cut(x, y), $"tile ({x}, {y})"); // a mask of 0 or none
                }
            }
        }
    }

    // What a kind crosses comes back with the tiles a removed building freed (#280): on an island of grass where it
    // stood, water round it, crossed by nothing while it stands and again once it's gone, from the terrain's tiles
    // crossed whole. With a tree on the one tile of grass, sharing it, that tile is left crossed at its open sub-tiles
    // alone: crossable under the Mosaic, the map routed, as the map made with the tree is.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_kind_crosses_again_the_tiles_a_removed_building_freed(bool tree)
    {
        var data = GameDataFileTests.Data;
        const int Size = 32;
        var bare = Map(data, Size);
        var warehouse = new PlacedObject(MessyMap.Centre(11, 10), WarehouseKind(bare));
        var cut = bare.Objects.Footprint(warehouse.Entry, warehouse.At)!; // !: a warehouse has a footprint
        PlacedObject[] left = tree
            ? [new PlacedObject(MessyMap.Centre(cut.From.X, cut.From.Y), bare.Objects.Place("tree"))]
            : [];
        bool Grass(int x, int y) =>
            tree
                ? (x, y) == (cut.From.X, cut.From.Y)
                : cut.Cuts(x, y) && cut.Masks[x - cut.From.X, y - cut.From.Y] != 0;
        var played = Map(data, Size, placed: left);
        var made = Map(data, Size, placed: left);
        using var playing = OnMap(data, played); // routed, its units started on grass, then flooded: no tick runs
        using var fresh = OnMap(data, made);
        var water = (byte)played.Terrains.Place(Terrains.Water);
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (!Grass(x, y))
                {
                    played.Set(x, y, 1, 1, water);
                    made.Set(x, y, 1, 1, water);
                }
            }
        }
        played.Add(warehouse);
        var crossedWithIt = Crossed(played);

        played.Remove(warehouse);

        Assert.Empty(crossedWithIt); // every tile of grass blocked whole by it
        Assert.NotEmpty(Crossed(made));
        Assert.Equal(Crossed(made), Crossed(played));
        Assert.Equal(tree, played.BySubTile); // the tree's tile crossed at its open sub-tiles, under the Mosaic
    }

    // The kinds of movement `map` has a tile for.
    private static List<int> Crossed(MessyMap map)
    {
        var kinds = new List<int>();
        for (var kind = 0; kind < map.Terrains.Kinds; kind++)
        {
            if (map.Crossable(kind))
                kinds.Add(kind);
        }
        return kinds;
    }

    // A building that isn't on the map can't be taken off it, nor one taken off already: the map is left as it was.
    [Fact]
    public void Removing_an_object_the_map_doesnt_hold_throws_and_changes_nothing()
    {
        var map = Map(GameDataFileTests.Data, 24);
        var warehouse = new PlacedObject(MessyMap.Centre(11, 10), WarehouseKind(map));
        Assert.Throws<ArgumentException>(() => map.Remove(warehouse));
        map.Add(warehouse);
        map.Remove(warehouse);

        Assert.Throws<ArgumentException>(() => map.Remove(warehouse));
        Assert.Equal(2L, map.Edits);
        Assert.Empty(map.Placed.ToArray());
    }

    // A PlaceBuilding gives the map a building made with it would have (decision 498): its objects and masks, every cell a
    // body's radius closes (decision 474), which kinds cross it, and, its routes built, every sub-tile's centre round it
    // costing the same; on a map with no object before, the first has it judged by sub-tile (BySubTile). With a tree
    // beside it, the same.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_map_placed_on_in_play_costs_what_the_map_made_with_it_costs(bool tree)
    {
        var data = GameDataFileTests.Data;
        var trees = tree ? new[] { new PlacedObject(MessyMap.Centre(9, 10), MessyObjects.Of(data).Place("tree")) } : [];
        var played = Map(data, 32, placed: trees);
        using var playing = OnMap(data, played);
        playing.Send(0, PlaceBuilding.Of(data, Buildings.Warehouse, 11, 10));
        playing.Step();
        var warehouse = new PlacedObject(MessyMap.Centre(11, 10), WarehouseKind(played));
        var made = Map(data, 32, placed: [.. trees, warehouse]);
        using var fresh = OnMap(data, made);

        Assert.Equal(made.Placed.ToArray(), played.Placed.ToArray());
        Assert.Equal(made.Masks(), played.Masks());
        Assert.Equal(1L, played.Edits);
        Assert.Contains(played.Terrains.Radii(), static radius => radius > 0); // so a radius closes cells round it
        Assert.Equal(made.BySubTile, played.BySubTile);
        const int Side = MessyMap.TileSize;
        var n = played.SubTiles;
        for (var kind = 0; kind < played.Terrains.Kinds; kind++)
        {
            Assert.Equal(made.Crossable(kind), played.Crossable(kind));
            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++)
                    Assert.True(made.Closed(kind, x, y) == played.Closed(kind, x, y), $"kind {kind}, tile ({x}, {y})");
            }
            for (var y = 6 * n; y < 15 * n; y++)
            {
                for (var x = 6 * n; x < 16 * n; x++)
                {
                    var at = new Position((x * Side / n) + (Side / n / 2), (y * Side / n) + (Side / n / 2));
                    Assert.True(made.Cost(kind, at) == played.Cost(kind, at), $"kind {kind}, at {at}");
                }
            }
        }
    }

    // The data's own map is saved with its tables (decision 449): its map objects in theirs, its buildings in their own
    // (#280), each where it stands and which by key.
    [Fact]
    public void A_save_after_a_placement_holds_its_map_objects_and_its_buildings_each_in_its_table()
    {
        using var sim = Placed(out var map);
        MapSaveTests.InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            MapSaveTests.Write(sim, path);

            var buildings = map.Placed.ToArray().AsValueEnumerable().Count(p => map.Objects.IsBuilding(p.Entry));
            var info = SaveInfo.Read(path);
            Assert.Equal(1, buildings);
            Assert.Equal(
                (map.Placed.Length - buildings, buildings),
                (
                    Assert.Single(info.Tables, static t => t.Name == MessyMapSave.PlacedRow).Rows,
                    Assert.Single(info.Tables, static t => t.Name == MessyMapSave.BuildingRow).Rows
                )
            );
        });
    }

    // A strict load of a save taken after a placement makes the map the saved one was, the building among what stands
    // on it, so its routes' tables match (decision 428); and the building's entity, saved by its template's table,
    // stands on it.
    [Fact]
    public void A_save_after_a_placement_loads_strictly_its_building_on_the_map_and_its_entity_standing_there()
    {
        using var sim = Placed(out var map);
        MapSaveTests.InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            MapSaveTests.Write(sim, path);
            var data = GameDataFileTests.Data;
            MessyMap? reloaded = null;

            var load = Sim.Load(
                path,
                data,
                SaveCheck.Strict,
                loaded => reloaded = MessySystems.Add(loaded, data),
                threads: 1
            );
            using var loadedSim =
                load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");

            Assert.Equal(map.Placed.ToArray(), reloaded!.Placed.ToArray()); // !: the load ran the factory
            Assert.Equal(map.Masks(), reloaded.Masks());
            var building = map.Placed.ToArray().AsValueEnumerable().Single(p => map.Objects.IsBuilding(p.Entry));
            var (id, at) = Assert.Single(Standing.On(loadedSim).All());
            Assert.Equal(building.At, at);
            Assert.Equal("buildings.warehouse", SimUnits.TemplateOf(loadedSim, id));
        });
    }

    // A game saved after a placement, walkers under way round it, and loaded goes on as the one that never saved.
    [Fact]
    public void A_game_saved_after_a_placement_goes_on_as_the_one_never_saved()
    {
        static Sim Played(int threads)
        {
            var sim = MovementTests.New(out var map, threads: threads);
            var (x, y) = FreeForWarehouse(map);
            MovementTests.Send(sim, MovementTests.Ids(sim), 0);
            sim.Send(0, Warehouse(x, y));
            sim.Step(); // the placement, and the orders, their first waypoints due the delay later
            sim.Step();
            Assert.Contains(map.Placed.ToArray(), p => map.Objects.IsBuilding(p.Entry)); // placed, so the save holds one
            return sim;
        }

        Assert.Empty(
            SaveKit.Continuation(Points, Played, static loaded => MessySystems.Add(loaded, Points), ticks: 100)
        );
    }

    // The first tile, row by row, a warehouse may stand on, on `map`.
    private static (int X, int Y) FreeForWarehouse(MessyMap map)
    {
        var buildings = map.Objects.Buildings;
        var warehouse = buildings.Index.NumberOf(Buildings.Warehouse);
        var answer = new PlaceAnswer(buildings.MostTiles);
        var rules = new PlacementRules(buildings, map.Terrains);
        for (var tile = 0; tile < map.Size * map.Size; tile++)
        {
            Placement.Check(map, rules, warehouse, tile % map.Size, tile / map.Size, answer);
            if (answer.Refusal is null)
                return (tile % map.Size, tile / map.Size);
        }
        throw new InvalidOperationException("The seed's map has no place for a warehouse.");
    }

    // What a watcher reads of the entities that stand but don't walk: each by its id, and where it stands.
    private sealed class Standing(WatchSetup setup) : IWatcher
    {
        private readonly StandingQuery _standing = StandingQuery.Build(setup.View);

        public void Watch(in Tick tick) { }

        public (SimId Id, Position At)[] All()
        {
            var all = new List<(SimId, Position)>();
            foreach (var chunk in _standing.Chunks)
            {
                for (var i = 0; i < chunk.Count; i++)
                    all.Add((chunk.SimId[i], chunk.Position[i]));
            }
            return [.. all.AsValueEnumerable().OrderBy(static s => s.Item1)];
        }

        public static Standing On(Sim sim)
        {
            Standing? standing = null;
            sim.Watch(setup => standing = new Standing(setup));
            return standing!; // !: Watch ran the factory
        }
    }

    // Decisions 507 and 508: a placement spawns its building's entity, from the building's own prefab, standing at the
    // centre of the tile it's placed on, on the placement's tick; the units, all mobile, none of it.
    [Fact]
    public void A_placement_spawns_its_buildings_entity_standing_at_its_point()
    {
        using var sim = MovementTests.New(out _, map: Map(Points, 64));
        var standing = Standing.On(sim);
        var (_, _, x, y) = First(MovementTests.Look.On(sim));
        Assert.Empty(standing.All());

        sim.Send(0, Warehouse(x + 6, y));
        sim.Step();

        var (id, at) = Assert.Single(standing.All());
        Assert.Equal(MessyMap.Centre(x + 6, y), at);
        Assert.Equal("buildings.warehouse", SimUnits.TemplateOf(sim, id));
    }

    // A placement rejected spawns nothing: its entity is asked only once the check passed.
    [Fact]
    public void A_rejected_placement_spawns_no_entity()
    {
        using var sim = MovementTests.New(out _, map: Map(Points, 64, water: [(40, 40)]));
        var standing = Standing.On(sim);
        var look = MovementTests.Look.On(sim);

        sim.Send(0, Warehouse(0, 30)); // off the map
        sim.Send(0, Warehouse(40, 39)); // on water
        sim.Step();

        Assert.Equal(2, look.Rejected.Count);
        Assert.Empty(standing.All());
    }

    // A building isn't mobile: an order to walk it is rejected for that, as a unit that can't move is.
    [Fact]
    public void An_order_to_walk_a_building_is_rejected_as_not_mobile()
    {
        using var sim = MovementTests.New(out _, map: Map(Points, 64));
        var standing = Standing.On(sim);
        var look = MovementTests.Look.On(sim);
        var (_, _, x, y) = First(look);
        sim.Send(0, Warehouse(x + 6, y));
        sim.Step();
        var (building, at) = Assert.Single(standing.All());

        sim.Send(0, new MoveUnit(building, MessyMap.Centre(x, y + 10)));
        sim.Step();

        Assert.Equal(
            [(int)MoveRefusal.NotMobile],
            look.Rejected.AsValueEnumerable().Select(static r => r.Reason).ToArray()
        );
        Assert.Equal(at, Assert.Single(standing.All()).At);
    }

    // RemoveBuilding (#280) undoes a placement on its tick: the building's entity gone, and the map as it was before,
    // its objects and masks, edited once more.
    [Fact]
    public void A_removal_takes_the_building_off_the_map_and_its_entity_with_it()
    {
        using var sim = MovementTests.New(out var map, map: Map(Points, 64));
        var standing = Standing.On(sim);
        var look = MovementTests.Look.On(sim);
        var (_, _, x, y) = First(look);
        var masks = map.Masks();
        sim.Send(0, Warehouse(x + 6, y));
        sim.Step();
        var (building, _) = Assert.Single(standing.All());

        sim.Send(0, new RemoveBuilding(building));
        sim.Step();

        Assert.Empty(look.Rejected);
        Assert.Empty(standing.All());
        Assert.Null(SimUnits.TemplateOf(sim, building));
        Assert.Empty(map.Placed.ToArray());
        Assert.Equal(masks, map.Masks());
        Assert.Equal(2L, map.Edits);
    }

    // The points data with a pen whose centre tile is free (decision 500) and a well of one tile, both constructible.
    private static readonly GameData PenAndWell = GameDataFileTests.EditedPoints(
        "buildings.yaml",
        static text =>
        {
            const string Types = "  types:\n";
            Assert.Contains(Types, text, StringComparison.Ordinal);
            return text.Replace(
                Types,
                Types
                    + "    pen:\n      look: { name: \"Pen\", description: \"\" }\n      traits:\n        footprint: { tiles: [ \"###\", \"#.#\", \"###\" ] }\n"
                    + "        constructible: { points: 10 }\n"
                    + "    well:\n      look: { name: \"Well\", description: \"\" }\n      traits:\n        footprint: { tiles: [ \"#\" ] }\n"
                    + "        constructible: { points: 10 }\n",
                StringComparison.Ordinal
            );
        }
    );

    // Two buildings share a point where one stands on the other's free centre tile (decision 500): a removal takes off
    // its own building's map object, found by its entity's entry (SpawnSystem's EntryOf), and frees its own tiles, the
    // other's object, tiles and entity left as they were, whichever of the two is removed.
    [Theory]
    [InlineData("well", "pen")]
    [InlineData("pen", "well")]
    public void A_removal_takes_off_its_own_building_where_two_share_a_point(string removed, string kept)
    {
        var data = PenAndWell;
        var map = Map(data, 64);
        using var sim = OnMap(data, map); // the map the sim plays on, edited in place
        var standing = Standing.On(sim);
        var look = MovementTests.Look.On(sim);
        var (_, _, x, y) = First(look);
        sim.Send(0, new PlaceBuilding(data.Find<BuildingEntry>("pen").AsRef, x + 8, y));
        sim.Step();
        sim.Send(0, new PlaceBuilding(data.Find<BuildingEntry>("well").AsRef, x + 8, y)); // on the pen's free tile
        sim.Step();
        var both = standing.All(); // in id order, the order placed
        Assert.Equal(2, both.Length);
        Assert.Equal(both[0].At, both[1].At);
        var ids = new Dictionary<string, SimId> { ["pen"] = both[0].Id, ["well"] = both[1].Id };
        var only = Map(data, 64); // the map holding the kept building alone
        var kind = only.Objects.BuildingKind(
            only.Objects.Buildings.Index.NumberOf(data.Find<BuildingEntry>(kept).AsRef)
        );
        only.Add(new PlacedObject(both[0].At, kind));

        sim.Send(0, new RemoveBuilding(ids[removed]));
        sim.Step();

        Assert.Empty(look.Rejected);
        Assert.Equal(ids[kept], Assert.Single(standing.All()).Id);
        Assert.Equal(new PlacedObject(both[0].At, kind), Assert.Single(map.Placed.ToArray()));
        Assert.Equal(only.Masks(), map.Masks());
    }

    // A placement then its removal leaves each kind's route tables as they were, the hash a save holds (decision 428):
    // as plain a check as the Dev one, for every build.
    [Fact]
    public void A_placement_then_its_removal_leaves_the_route_tables_hash_as_before()
    {
        using var sim = MovementTests.New(out var map, map: Map(Points, 64));
        var routes = SimColumns.Maps(sim)[0];
        var (_, _, x, y) = First(MovementTests.Look.On(sim));
        ulong[] Hashes()
        {
            var hashes = new ulong[map.Terrains.Kinds];
            for (var kind = 0; kind < hashes.Length; kind++)
                hashes[kind] = routes.TablesHash(kind);
            return hashes;
        }
        var before = Hashes();

        sim.Send(0, Warehouse(x + 6, y));
        sim.Step();
        var placed = Hashes();
        sim.Send(0, new RemoveBuilding(Assert.Single(Standing.On(sim).All()).Id));
        sim.Step();

        Assert.NotEqual(before, placed);
        Assert.Equal(before, Hashes());
    }

    // Where a removed building stood is crossed again: a walker sent across its tiles walks over them, under either
    // search. Its straight line is judged by the map's costs (decision 420): that the routes were edited too is
    // The_routes_a_removal_edits_are_those_a_fresh_build_gives'.
    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_walker_crosses_where_a_removed_building_stood(Search search)
    {
        using var sim = MovementTests.New(out _, map: Map(Points, 64), search: search);
        var standing = Standing.On(sim);
        var look = MovementTests.Look.On(sim);
        var (unit, _, x, y) = First(look);
        sim.Send(0, Warehouse(x + 6, y));
        sim.Step();
        sim.Send(0, new RemoveBuilding(Assert.Single(standing.All()).Id));
        sim.Step();
        var goal = MessyMap.Centre(x + 12, y);

        sim.Send(0, new MoveUnit(unit, goal));
        var (there, over) = (false, false);
        for (var tick = 0; tick < 2_000 && !there; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            var (tx, ty) = (at.X / MessyMap.TileSize, at.Y / MessyMap.TileSize);
            over |= tx >= x + 5 && tx <= x + 7 && ty == y; // a tile the warehouse covered
            there = at == goal && walk.Left == 0;
        }

        Assert.True(there);
        Assert.True(over, "The walker went round where the warehouse stood.");
        Assert.Empty(look.Rejected);
    }

    // A removal names a building standing: an id no entity has, a walker's, and a building's taken off already, by an
    // earlier removal of the same tick or a tick before, are each rejected NoSuchBuilding, changing nothing.
    [Fact]
    public void A_removal_of_no_building_standing_is_rejected_no_such_building()
    {
        using var sim = MovementTests.New(out var map, map: Map(Points, 64));
        var standing = Standing.On(sim);
        var look = MovementTests.Look.On(sim);
        var (unit, _, x, y) = First(look);
        sim.Send(0, Warehouse(x + 6, y));
        sim.Step();
        var (building, _) = Assert.Single(standing.All());

        const int NoSuch = (int)RemoveRefusal.NoSuchBuilding;
        sim.Send(0, new RemoveBuilding(default)); // no entity has it
        sim.Send(0, new RemoveBuilding(unit)); // it walks
        sim.Send(0, new RemoveBuilding(building));
        sim.Send(0, new RemoveBuilding(building)); // taken off by the one before, its entity still standing this tick
        sim.Step();
        sim.Send(0, new RemoveBuilding(building)); // gone
        sim.Step();

        Assert.Equal(
            new[] { NoSuch, NoSuch, NoSuch, NoSuch },
            look.Rejected.AsValueEnumerable().Select(static r => r.Reason).ToArray()
        );
        Assert.Empty(standing.All());
        Assert.Equal((0, 2L), (map.Placed.Length, map.Edits));
        Assert.Single(look.Units().AsValueEnumerable().Where(u => u.Id == unit).ToArray()); // the walker kept
    }

    // A tick may take a building off and place another on its freed tiles, the new one standing once the commands ran.
    // A second removal of the first on that tick is refused NoSuchBuilding: its entity still stands until the
    // SpawnSystem slot, but its removal is asked already, and the building now at its point is the new one, which it
    // leaves be.
    [Fact]
    public void A_building_placed_where_one_was_removed_on_the_same_tick_stands_and_a_second_removal_is_refused()
    {
        using var sim = MovementTests.New(out var map, map: Map(Points, 64));
        var standing = Standing.On(sim);
        var look = MovementTests.Look.On(sim);
        var (_, _, x, y) = First(look);
        sim.Send(0, Warehouse(x + 6, y));
        sim.Step();
        var (first, at) = Assert.Single(standing.All());

        sim.Send(0, new RemoveBuilding(first));
        sim.Send(0, Warehouse(x + 6, y)); // on its tiles, freed by the removal before it
        sim.Send(0, new RemoveBuilding(first)); // asked already: its point is the new one's now
        sim.Step();

        Assert.Equal(
            [(int)RemoveRefusal.NoSuchBuilding],
            look.Rejected.AsValueEnumerable().Select(static r => r.Reason).ToArray()
        );
        var (second, stands) = Assert.Single(standing.All());
        Assert.NotEqual(first, second);
        Assert.Equal(at, stands);
        Assert.Equal(new PlacedObject(at, WarehouseKind(map)), Assert.Single(map.Placed.ToArray()));
        Assert.Equal(3L, map.Edits);
    }

    // Decision 490: a map read from a file takes no edit, a removal's neither.
    [Fact]
    public void On_a_read_only_map_a_removal_is_rejected_read_only()
    {
        var readOnly = Map(Points, 64);
        readOnly = new MessyMap(readOnly.Terrains, 64, [.. readOnly.Tiles], readOnly.Objects, []) { ReadOnly = true };
        using var sim = MovementTests.New(out var map, map: readOnly);
        var look = MovementTests.Look.On(sim);

        sim.Send(0, new RemoveBuilding(First(look).Unit));
        sim.Step();

        Assert.Equal(
            [(int)RemoveRefusal.ReadOnlyMap],
            look.Rejected.AsValueEnumerable().Select(static r => r.Reason).ToArray()
        );
        Assert.Equal(0L, map.Edits);
    }

    // The same sim whatever its threads: a removal is a command, run in its turn on the sim's thread, a walker under way
    // across where the building stood.
    [Fact]
    public void A_removal_gives_the_same_checksum_on_one_thread_and_four()
    {
        ulong Run(int threads)
        {
            using var sim = MovementTests.New(threads: threads, map: Map(Points, 64));
            var standing = Standing.On(sim);
            var look = MovementTests.Look.On(sim);
            var (unit, _, x, y) = First(look);
            sim.Send(0, new MoveUnit(unit, MessyMap.Centre(x + 12, y)));
            sim.Send(0, Warehouse(x + 6, y));
            for (var tick = 0; tick < 50; tick++)
                sim.Step();
            Assert.True(look.Units()[0].Walk.Left > 0, "The walker got there before the removal."); // under way still
            sim.Send(0, new RemoveBuilding(Assert.Single(standing.All()).Id));
            for (var tick = 0; tick < 150; tick++)
                sim.Step();
            Assert.Empty(standing.All()); // removed
            Assert.Empty(look.Rejected);
            return sim.Checksum();
        }

        Assert.Equal(Run(1), Run(4));
    }

    // A save from before buildings were saved, its grid's and map objects' tables and none of buildings, as a build
    // before #280 wrote it: loaded tolerantly, the buildings' table said new, the map as saved, and no building on it.
    [Fact]
    public void A_save_from_before_buildings_were_saved_loads_with_none_its_table_said_new()
    {
        var data = GameDataFileTests.Data;
        HashSet<Id<FactionEntry>> picks = [data.Id(Factions.Goblin), data.Id(Factions.Orc)];
        using var sim = new Sim(1, data, MessyStart.Of(data, picks));
        var map = MessySystems.Add(sim, data);
        sim.Step();
        MapSaveTests.InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            var older = Path.Combine(folder, "older.sav");
            MapSaveTests.Write(sim, path);
            SaveKit.TableDropped(path, older, MessyMapSave.BuildingRow);
            Assert.DoesNotContain(SaveInfo.Read(older).Tables, static t => t.Name == MessyMapSave.BuildingRow);
            MessyMap? reloaded = null;

            var load = Sim.Load(
                older,
                data,
                SaveCheck.Tolerant,
                loaded => reloaded = MessySystems.Add(loaded, data),
                threads: 1
            );
            using var loadedSim =
                load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");

            Assert.Contains(new LoadNote(LoadChange.New, LoadItem.Table, MessyMapSave.BuildingRow), load.Report);
            Assert.Equal(map.Placed.ToArray(), reloaded!.Placed.ToArray()); // !: the load ran the factory
            Assert.Equal(map.Masks(), reloaded.Masks());
            Assert.Empty(Standing.On(loadedSim).All());

            // The buildings' table has no row, so no block to drop: the map objects' has, the grid's after them, which
            // TableDropped moves back. A save without it loads, its blocks where the reader looks, with no object.
            var objectless = Path.Combine(folder, "objectless.sav");
            SaveKit.TableDropped(path, objectless, MessyMapSave.PlacedRow);
            Assert.NotEmpty(map.Placed.ToArray());
            MessyMap? bare = null;
            var without = Sim.Load(
                objectless,
                data,
                SaveCheck.Tolerant,
                loaded => bare = MessySystems.Add(loaded, data),
                threads: 1
            );
            using var withoutSim =
                without.Sim ?? throw new InvalidOperationException($"Refused: {without.Refusal} {without.Subject}");
            Assert.Contains(new LoadNote(LoadChange.New, LoadItem.Table, MessyMapSave.PlacedRow), without.Report);
            Assert.Empty(bare!.Placed.ToArray()); // !: the load ran the factory
            Assert.Equal(map.Tiles.ToArray(), bare.Tiles.ToArray()); // the grid read from its moved blocks
        });
    }

    // A save after a removal holds no building, and loads strictly: the map as it was rid of it, and no entity standing.
    [Fact]
    public void A_save_after_a_removal_loads_strictly_with_no_building()
    {
        using var sim = Placed(out var map);
        sim.Send(0, new RemoveBuilding(Assert.Single(Standing.On(sim).All()).Id));
        sim.Step();
        Assert.DoesNotContain(map.Placed.ToArray(), p => map.Objects.IsBuilding(p.Entry));
        MapSaveTests.InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            MapSaveTests.Write(sim, path);
            var data = GameDataFileTests.Data;
            MessyMap? reloaded = null;

            var load = Sim.Load(
                path,
                data,
                SaveCheck.Strict,
                loaded => reloaded = MessySystems.Add(loaded, data),
                threads: 1
            );
            using var loadedSim =
                load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");

            Assert.DoesNotContain(
                SaveInfo.Read(path).Tables,
                static t => t.Name == MessyMapSave.BuildingRow && t.Rows > 0
            );
            Assert.Equal(map.Placed.ToArray(), reloaded!.Placed.ToArray()); // !: the load ran the factory
            Assert.Equal(map.Masks(), reloaded.Masks());
            Assert.Empty(Standing.On(loadedSim).All());
        });
    }

#if LOUM_NAMES
    // A dev load across data that lost the building (decision 396, a hot reload's among them) drops its map object and
    // its entity together, and says so: both keyed by the building, gone the same way.
    [Fact]
    public void A_dev_load_whose_data_lost_the_building_drops_its_object_and_its_entity()
    {
        using var sim = Placed(out _);
        MapSaveTests.InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            MapSaveTests.Write(sim, path);
            var without = GameDataFileTests.Edited(
                "buildings.yaml",
                static text => Regex.Replace(text, @"(?ms)^    warehouse:\n.*?(?=^    [a-z_]+:|\z)", "")
            );
            Assert.False(without.TryFind<BuildingEntry>("warehouse", out _));
            MessyMap? reloaded = null;

            var dev = Sim.Load(
                path,
                without,
                SaveCheck.Dev,
                loaded => reloaded = MessySystems.Add(loaded, without),
                threads: 1
            );
            using var devSim = dev.Sim ?? throw new InvalidOperationException($"Refused: {dev.Refusal} {dev.Subject}");

            Assert.DoesNotContain(reloaded!.Placed.ToArray(), p => reloaded.Objects.IsBuilding(p.Entry)); // !: loaded
            Assert.Empty(Standing.On(devSim).All());
            Assert.Contains(
                new LoadNote(
                    LoadChange.Dropped,
                    LoadItem.TableRows,
                    "buildings.warehouse",
                    MessyMapSave.BuildingRow,
                    1
                ),
                dev.Report
            );
        });
    }

    // Decision 430's Dev check: the routes edited by a placement are what a fresh build of the map as placed gives,
    // bodies and their radii among them, a tree beside it.
    [Fact]
    public void The_routes_a_placement_edits_are_those_a_fresh_build_gives()
    {
        var data = GameDataFileTests.Data;
        HashSet<Id<FactionEntry>> picks = [data.Id(Factions.Goblin), data.Id(Factions.Orc)];
        using var sim = new Sim(1, data, MessyStart.Of(data, picks));
        sim.CheckMapEdits();
        var tree = new PlacedObject(MessyMap.Centre(29, 30), MessyObjects.Of(data).Place("tree"));
        MessySystems.Add(sim, Map(data, 64, placed: [tree]));
        var found = new List<MapEditMismatch>();

        sim.Send(0, PlaceBuilding.Of(data, Buildings.Warehouse, 31, 30));
        sim.Step();
        sim.Step();
        sim.TakeMapEditMismatches(found, wait: true);

        Assert.Empty(found);
        Assert.Equal(1L, SimColumns.MapEditChecks(sim));
    }

    // Decision 430's Dev check: the routes edited by a removal are what a fresh build of the map rid of it gives, bodies
    // and their radii among them, the tree beside it keeping its own.
    [Fact]
    public void The_routes_a_removal_edits_are_those_a_fresh_build_gives()
    {
        var data = GameDataFileTests.Data;
        HashSet<Id<FactionEntry>> picks = [data.Id(Factions.Goblin), data.Id(Factions.Orc)];
        using var sim = new Sim(1, data, MessyStart.Of(data, picks));
        sim.CheckMapEdits();
        var tree = new PlacedObject(MessyMap.Centre(29, 30), MessyObjects.Of(data).Place("tree"));
        MessySystems.Add(sim, Map(data, 64, placed: [tree]));
        var standing = Standing.On(sim);
        var found = new List<MapEditMismatch>();
        sim.Send(0, PlaceBuilding.Of(data, Buildings.Warehouse, 31, 30));
        sim.Step();

        sim.Send(0, new RemoveBuilding(Assert.Single(standing.All()).Id));
        sim.Step();
        sim.Step();
        sim.TakeMapEditMismatches(found, wait: true);

        Assert.Empty(found);
        Assert.Equal(2L, SimColumns.MapEditChecks(sim));
    }
#endif
}
