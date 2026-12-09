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

    // Decision 442: a unit standing where the building goes is moved off it, as off a tile an edit closed.
    [Fact]
    public void A_unit_standing_where_a_building_is_placed_is_moved_off_it()
    {
        using var sim = MovementTests.New(out var map, map: Map(Points, 64));
        var look = MovementTests.Look.On(sim);
        var (_, _, x, y) = First(look);
        var byFoot = map.Terrains.Kind(MessyTerrains.Walk);

        sim.Send(0, Warehouse(x, y));
        sim.Step();

        var (_, at, _) = look.Units()[0];
        Assert.Empty(look.Rejected);
        Assert.True(map.Cost(byFoot, at) != 0, $"Left on a blocked point at {at}.");
        var (tx, ty) = (at.X / 1000, at.Y / 1000);
        Assert.False(tx >= x - 1 && tx <= x + 1 && ty >= y && ty <= y + 1, $"Left on the warehouse at ({tx}, {ty}).");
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
        var (x, y) = (-1, -1);
        for (var tile = 0; tile < map.Size * map.Size && x < 0; tile++)
        {
            Placement.Check(map, buildings, warehouse, tile % map.Size, tile / map.Size, answer);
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
        for (var tile = 0; tile < map.Size * map.Size; tile++)
        {
            Placement.Check(map, buildings, warehouse, tile % map.Size, tile / map.Size, answer);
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
            foreach (var chunk in _standing)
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
#endif
}
