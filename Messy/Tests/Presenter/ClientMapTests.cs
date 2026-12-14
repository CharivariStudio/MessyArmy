using System.Globalization;
using System.Text;
using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Presenter;
using Messy.Tests.Data;
#if LOUM_NAMES
using Loum;
#endif

namespace Messy.Tests.Presenter;

/// <summary>
/// Messy's map through a presenter's session (decision 506, "How the map gets there"): the session's copy, which every
/// view reads, is the sim's map, terrain by tile, mask by tile, the objects placed and the route kinds: on a seed's map,
/// after a <see cref="SetTerrain"/>, after several ticks' edits taken in one snapshot in order, and for a session
/// opened after an edit. And the costs' query of the debug view, a dev build's alone.
/// </summary>
public sealed class ClientMapTests
{
    internal static (SimSession Session, MessyMap Map) New(ulong seed = 1)
    {
        var game = MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc);
        return (new SimSession(game.Sim), game.Map);
    }

    // The session's copy against the sim's own map, every part of it.
    private static void AssertMirrors(MessyMap map, ClientMap copy)
    {
        Assert.Equal((map.Size, map.Size, map.SubTiles), (copy.Width, copy.Height, copy.SubTiles));
        Assert.Equal(
            map.Terrains.Keys.AsValueEnumerable().Select(static key => MapRules.TerrainName(key)).ToArray(),
            copy.Terrains
        );
        // A map object's kind is named by its section; a building's key carries its own (`buildings.warehouse`).
        Assert.Equal(
            map.Objects.Keys.AsValueEnumerable()
                .Select((key, kind) => map.Objects.IsBuilding(kind) ? key : $"map_objects.{key}")
                .ToArray(),
            copy.Kinds
        );
        for (var kind = 0; kind < map.Objects.Count; kind++)
            Assert.Equal(map.Objects.Shapes(kind), copy.Shapes(kind));
        Assert.Equal(map.Tiles.ToArray(), copy.Tiles.ToArray());
        var (masks, copied) = (new ulong[map.Size * map.Size], new ulong[map.Size * map.Size]);
        for (var y = 0; y < map.Size; y++)
        {
            for (var x = 0; x < map.Size; x++)
                (masks[(y * map.Size) + x], copied[(y * map.Size) + x]) = (map.Mask(x, y), copy.Mask(x, y));
        }
        Assert.Equal(masks, copied);
        // As a set: the sim keeps its objects sorted (row, column, kind), the client appends one placed in play, and a
        // presenter draws each where it stands whatever their order.
        Assert.Equal(
            map.Placed.ToArray()
                .AsValueEnumerable()
                .Select(static p => new MapPlacement(p.At.X, p.At.Y, p.Entry))
                .OrderBy(static p => (p.Y, p.X, p.Kind))
                .ToArray(),
            copy.Placed.ToArray().AsValueEnumerable().OrderBy(static p => (p.Y, p.X, p.Kind)).ToArray()
        );
        var kinds = ValueEnumerable
            .Range(0, map.Terrains.Kinds)
            .Select(kind => new MapRouteKind(map.Terrains.Name(kind), map.Terrains.Radius(kind)))
            .ToArray();
        Assert.Equal(kinds, copy.RouteKinds);
        Assert.Equal(map.Terrains.Kind(MessyTerrains.Walk), copy.Walker);
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(4UL)]
    public void The_session_s_map_is_the_sim_s_on_a_seed_s_map(ulong seed)
    {
        var (session, map) = New(seed);
        using var _ = session;

        Assert.True(session.Snapshot.Map.Whole);
        Assert.NotEmpty(map.Placed.ToArray()); // footprints to mask
        Assert.NotEmpty(session.Map.RouteKinds);
        AssertMirrors(map, session.Map);
        Assert.Equal(map.Terrains.Place(Terrains.Grass), session.Map.TerrainOf(Terrains.Grass));
        Assert.Equal(map.Terrains.Place(Terrains.Rock), session.Map.TerrainOf(Terrains.Rock));
        Assert.Equal(map.Objects.Place(MapObjects.Tree), session.Map.KindOf(MapObjects.Tree));
        Assert.Equal(map.Objects.Place(MapObjects.BerryBush), session.Map.KindOf(MapObjects.BerryBush));
        // A handle of another section names none of them: refused, not taken for one keyed alike.
        Assert.Throws<ArgumentException>(() => session.Map.TerrainOf(MapObjects.Tree));
        Assert.Throws<ArgumentException>(() => session.Map.KindOf(Terrains.Grass));
    }

    // Decision 506, amended: a building's ghost runs the sim's own rule over the session's copy of the map, through
    // ClientGround and the data's rules, and answers as the sim does over its map: every building on every tile, after
    // two placements, a removal and a terrain edit, each tile's status among it.
    [Fact]
    public void The_session_s_map_answers_a_placement_as_the_sim_s_on_every_tile()
    {
        var (session, map) = New();
        using var _ = session;
        var data = BakedContent.Data;
        var (x, y) = FreeForWarehouse(map);
        session.Send(PlaceBuilding.Of(data, Buildings.Warehouse, x, y));
        session.Step(1);
        var first = Assert.Single(map.Placed.ToArray(), p => map.Objects.IsBuilding(p.Entry));
        var (x2, y2) = FreeForWarehouse(map);
        session.Send(PlaceBuilding.Of(data, Buildings.Warehouse, x2, y2));
        session.Send(SetTerrain.Of(data, Terrains.Water, x2 + 4, y2, 3, 3));
        session.Step(1);
        Assert.Equal(2, map.Placed.ToArray().AsValueEnumerable().Count(p => map.Objects.IsBuilding(p.Entry)));
        Assert.Equal(map.Terrains.Place(Terrains.Water), map.At(x2 + 4, y2));
        map.Remove(first); // the map's own door call, which RemoveBuilding's handler makes: its entity and routes left be
        session.Step(1);

        var ours = new PlacementRules(map.Objects.Buildings, map.Terrains);
        var theirs = PlacementRules.Of(data);
        var ground = new ClientGround(session.Map, theirs);
        var (expected, answer) = (new PlaceAnswer(ours), new PlaceAnswer(theirs));
        var seen = new HashSet<TileStatus>();
        for (var number = 0; number < map.Objects.Buildings.Index.Count; number++)
        {
            var building = map.Objects.Buildings.Index.RefOf(number);
            for (var tile = 0; tile < map.Size * map.Size; tile++)
            {
                var (tx, ty) = (tile % map.Size, tile / map.Size);
                Placement.Check(map, ours, building, tx, ty, expected);
                Placement.Check(ground, theirs, building, tx, ty, answer);
                Assert.True(expected.Refusal == answer.Refusal, $"{building} at ({tx}, {ty})");
                Assert.Equal(expected.Tiles.ToArray(), answer.Tiles.ToArray());
                foreach (var each in expected.Tiles)
                    seen.Add(each.Status);
            }
        }
        Assert.Equal(
            [TileStatus.Free, TileStatus.OffMap, TileStatus.NotBuildable, TileStatus.Blocked],
            seen.AsValueEnumerable().Order().ToArray()
        );
    }

    // A map numbering its terrains its own way, one read from a file (decision 487), is read right: each of the
    // session's terrains is the data's of its name, and one the data doesn't name (`cost_3`) is none, never buildable.
    [Fact]
    public void A_map_numbering_its_own_terrains_is_read_by_name()
    {
        var data = GameDataFileTests.Points;
        // Its tiles show grass (1), then dirt (2), rock (0) and cost_3 (3) first, where the data keys them dirt, grass,
        // rock, water.
        static int Cost(int x, int y) =>
            (x, y) switch
            {
                (1, 0) => 2,
                (2, 0) => 0,
                (3, 0) => 3,
                _ => 1,
            };
        using var session = FileSession(data, Cost);
        var rules = PlacementRules.Of(data);
        var ground = new ClientGround(session.Map, rules);
        var named = MessyTerrains.Of(data);

        Assert.Equal(["terrains.grass", "terrains.dirt", "terrains.rock", "terrains.cost_3"], session.Map.Terrains);
        Assert.Equal(named.Place(Terrains.Grass), ground.Terrain(0, 0));
        Assert.Equal(named.Place(Terrains.Dirt), ground.Terrain(1, 0));
        Assert.Equal(named.Place(Terrains.Rock), ground.Terrain(2, 0));
        Assert.Equal(-1, ground.Terrain(3, 0));
        // Its map refuses every placement read-only (decision 490), so the rules are asked of each matched terrain.
        bool[] buildable = [true, true, false, false];
        for (var x = 0; x < 4; x++)
        {
            Assert.True(ground.Holds(x, 0));
            Assert.Equal(buildable[x], rules.Buildable(ground.Terrain(x, 0)));
        }
        Assert.False(ground.Holds(16, 0) || ground.Holds(0, -1));
    }

    // A map read from a file takes no edit (decision 490): the session's copy says so; a seed's map takes edits.
    [Fact]
    public void A_map_read_from_a_file_reaches_the_session_read_only()
    {
        using var file = FileSession(GameDataFileTests.Points, static (_, _) => 1);
        var (seeded, _) = New();
        using var generated = seeded;

        Assert.True(file.Map.ReadOnly);
        Assert.False(generated.Map.ReadOnly);
    }

    // What the ghost sees on a `--map` game: its free grass refused read-only, no tile shown, as the sim rejects it.
    [Fact]
    public void On_a_map_read_from_a_file_the_session_s_map_refuses_a_placement_read_only()
    {
        var data = GameDataFileTests.Points;
        using var session = FileSession(data, static (_, _) => 1);
        var rules = PlacementRules.Of(data);
        var answer = new PlaceAnswer(rules);

        Placement.Check(new ClientGround(session.Map, rules), rules, data.Id(Buildings.Warehouse).AsRef, 5, 5, answer);

        Assert.Equal((PlaceRefusal.ReadOnlyMap, 0), (answer.Refusal, answer.Tiles.Length));
    }

    // A session on a 16 by 16 map read from a file in the Mosaic library's test format, one movement and no object, each
    // tile of the cost `cost` gives it, the game started with two factions on `data`. The session owns the sim.
    internal static SimSession FileSession(GameData data, Func<int, int, int> cost)
    {
        var text = new StringBuilder("mosaic-map 1\nsize 16 16\nsub_tiles 5\nmovements 1\n");
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
                text.Append(CultureInfo.InvariantCulture, $"{cost(x, y)} ");
            text.Append('\n');
        }
        text.Append("bodies 1\n0 0\nobject_kinds 0\nmasks 0\nobjects 0\n");
        var map = MessyMapFile.Of(data, MosaicMapFile.Read(new StringReader(text.ToString())));
        HashSet<Id<FactionEntry>> picks = [data.Id(Factions.Goblin), data.Id(Factions.Orc)];
        var sim = new Sim(1, data, MessyStart.Of(data, picks));
        try
        {
            MessySystems.Add(sim, data, Search.Mosaic, map);
        }
        catch
        {
            sim.Dispose();
            throw;
        }
        return new SimSession(sim); // owns the sim from here, failing or not
    }

    // The ghost asks each frame: after its table of terrains is made, a check over the session's map allocates nothing.
    [Fact]
    public void A_check_over_the_session_s_map_allocates_nothing()
    {
        var (session, map) = New();
        using var _ = session;
        var rules = PlacementRules.Of(BakedContent.Data);
        var ground = new ClientGround(session.Map, rules);
        var answer = new PlaceAnswer(rules);
        var warehouse = BakedContent.Data.Id(Buildings.Warehouse).AsRef;
        var (x, y) = FreeForWarehouse(map);
        Placement.Check(ground, rules, warehouse, x, y, answer); // warmed: its table made

        var before = GC.GetAllocatedBytesForCurrentThread();
        Placement.Check(ground, rules, warehouse, x, y, answer);
        Placement.Check(ground, rules, warehouse, 0, 0, answer);
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, after - before);
        Assert.NotEqual(0, answer.Tiles.Length); // it answered
    }

    // The first tile, row by row, a warehouse may stand on, on `map`: the seed's map has one.
    internal static (int X, int Y) FreeForWarehouse(MessyMap map)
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

    [Fact]
    public void A_building_added_to_the_sims_map_reaches_the_sessions_map_by_its_own_key()
    {
        // The map's own door call (#280): ConstructionSystem adds it from PlaceBuilding's handler; a test adds it
        // between two ticks, which the door takes the same way.
        var (session, map) = New();
        using var _ = session;
        var (x, y) = FreeForWarehouse(map);
        var point = MessyMap.Centre(x, y);
        var kind = map.Objects.BuildingKind(map.Objects.Buildings.Index.NumberOf(Buildings.Warehouse));

        map.Add(new PlacedObject(point, kind));
        session.Step(1);

        Assert.Equal(
            [new MapChange(MapChangeKind.Placed, point.X, point.Y, 0, 0, kind)],
            session.Snapshot.Map.Changes.ToArray()
        );
        Assert.Equal("buildings.warehouse", session.Map.Kinds[kind]);
        AssertMirrors(map, session.Map);
    }

    // A placement sent as a player sends it: ConstructionSystem runs it on its tick, and the session's map takes its
    // building as it takes a map object, by its own key (decisions 506 and 507).
    [Fact]
    public void A_building_placed_by_its_command_reaches_the_sessions_map()
    {
        var (session, map) = New();
        using var _ = session;
        var (x, y) = FreeForWarehouse(map);
        var point = MessyMap.Centre(x, y);
        var kind = map.Objects.BuildingKind(map.Objects.Buildings.Index.NumberOf(Buildings.Warehouse));

        session.Send(PlaceBuilding.Of(BakedContent.Data, Buildings.Warehouse, x, y));
        session.Step(1);

        Assert.Equal(
            [new MapChange(MapChangeKind.Placed, point.X, point.Y, 0, 0, kind)],
            session.Snapshot.Map.Changes.ToArray()
        );
        Assert.Contains(new MapPlacement(point.X, point.Y, kind), session.Map.Placed.ToArray());
        AssertMirrors(map, session.Map);
    }

    // A building taken off the sim's map (#280, RemoveBuilding's handler calls it) leaves the session's map the same way,
    // a change of its own, the building gone from what it shows.
    [Fact]
    public void A_building_removed_from_the_sims_map_leaves_the_sessions_map()
    {
        var (session, map) = New();
        using var _ = session;
        var (x, y) = FreeForWarehouse(map);
        var point = MessyMap.Centre(x, y);
        var kind = map.Objects.BuildingKind(map.Objects.Buildings.Index.NumberOf(Buildings.Warehouse));
        map.Add(new PlacedObject(point, kind));
        session.Step(1);

        map.Remove(new PlacedObject(point, kind));
        session.Step(1);

        Assert.Equal(
            [new MapChange(MapChangeKind.Removed, point.X, point.Y, 0, 0, kind)],
            session.Snapshot.Map.Changes.ToArray()
        );
        Assert.DoesNotContain(new MapPlacement(point.X, point.Y, kind), session.Map.Placed.ToArray());
        AssertMirrors(map, session.Map);
    }

    [Fact]
    public void After_a_set_terrain_the_session_s_map_is_the_sim_s_edited_map()
    {
        var (session, map) = New();
        using var _ = session;
        var rock = map.Terrains.Place(Terrains.Rock);

        session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Rock, 10, 12, 5, 3));
        session.Step(1);

        Assert.Equal(
            [new MapChange(MapChangeKind.Terrain, 10, 12, 5, 3, rock)],
            session.Snapshot.Map.Changes.ToArray()
        );
        Assert.Equal(rock, session.Map.At(14, 14));
        AssertMirrors(map, session.Map);
        var edits = session.Map.Edits;

        session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Rock, 10, 12, 5, 3)); // changes no tile: none recorded
        session.Step(1);

        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        Assert.Equal(edits, session.Map.Edits);
    }

    [Fact]
    public void Several_ticks_edits_come_in_one_snapshot_in_order()
    {
        var game = MessyGame.New(BakedContent.Data, 1, Factions.Goblin, Factions.Orc);
        var (sim, map) = (game.Sim, game.Map);
        using var session = new SimSession(sim);
        var (rock, water) = (map.Terrains.Place(Terrains.Rock), map.Terrains.Place(Terrains.Water));
        session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Rock, 20, 20, 4, 4));
        sim.Step(); // a tick no snapshot followed: its edit waits in the door
        session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Water, 22, 22, 4, 4));

        session.Step(2);

        Assert.Equal(
            [
                new MapChange(MapChangeKind.Terrain, 20, 20, 4, 4, rock),
                new MapChange(MapChangeKind.Terrain, 22, 22, 4, 4, water),
            ],
            session.Snapshot.Map.Changes.ToArray()
        );
        Assert.Equal((rock, water, water), (session.Map.At(21, 21), session.Map.At(23, 23), session.Map.At(25, 25)));
        AssertMirrors(map, session.Map);
    }

    [Fact]
    public void A_session_opened_after_an_edit_gets_the_edited_map()
    {
        var game = MessyGame.New(BakedContent.Data, 1, Factions.Goblin, Factions.Orc);
        var (sim, map) = (game.Sim, game.Map);
        var rock = map.Terrains.Place(Terrains.Rock);
        sim.Send(0, SetTerrain.Of(BakedContent.Data, Terrains.Rock, 30, 2, 2, 40));
        sim.Step();
        sim.Step();

        using var session = new SimSession(sim);

        Assert.True(session.Snapshot.Map.Whole);
        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        Assert.Equal(rock, session.Map.At(31, 41));
        AssertMirrors(map, session.Map);
    }

    [Fact]
    public void The_costs_query_is_in_dev_builds_only()
    {
        var query = typeof(SimSession).Assembly.GetType("Loum.Presentation.CostsOf");
        var type = typeof(SimSession).Assembly.GetType("Loum.Presentation.MapCosts");
        Assert.Null(typeof(SimSession).GetMethod("Costs")); // the session's special call it was
#if LOUM_NAMES
        Assert.NotNull(query);
        Assert.NotNull(type);
#else
        Assert.Null(query);
        Assert.Null(type);
#endif
    }

#if LOUM_NAMES
    [Fact]
    public void The_costs_query_answers_what_each_tile_costs_a_route_kind_and_what_its_radius_closes()
    {
        var (session, map) = New();
        using var _ = session;
        session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Rock, 10, 10, 3, 3)); // rock, a radius closing cells round it
        session.Step(1);

        var closed = 0; // cells a radius closes, on every kind
        for (var kind = 0; kind < map.Terrains.Kinds; kind++)
        {
            var tiles = Asked.Items(session.CostsOf(kind));
            Assert.Equal(map.Size * map.Size, tiles.Length);
            var costs = Asked.Costs(session, kind);
            Assert.Equal((map.Size, map.Size), (costs.Width, costs.Height));
            var dearest = 0;
            for (var y = 0; y < map.Size; y++)
            {
                for (var x = 0; x < map.Size; x++)
                {
                    var tile = tiles[(y * map.Size) + x]; // row by row
                    var mine = (tile.X, tile.Y, tile.Cost, tile.Closed);
                    if (mine != (x, y, map.Cost(kind, x, y), map.Closed(kind, x, y)))
                        Assert.Fail($"Route kind {kind}'s tile ({x}, {y}) isn't the map's.");
                    if ((costs.Cost(x, y), costs.Closed(x, y)) != (tile.Cost, tile.Closed))
                        Assert.Fail($"Route kind {kind}'s tile ({x}, {y}) isn't the answer's once read.");
                    closed += costs.Closed(x, y) != 0 ? 1 : 0;
                    dearest = Math.Max(dearest, tile.Cost);
                }
            }
            Assert.Equal(dearest, costs.Dearest);
        }
        Assert.True(closed > 0, "no radius closes a cell of the map: the data's bodies have none");
        Assert.Empty(Asked.Items(session.CostsOf(map.Terrains.Kinds)));
        Assert.Empty(Asked.Items(session.CostsOf(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Asked.Costs(session, 0).Cost(map.Size, 0));
    }

    [Fact]
    public void Costs_read_from_an_answer_of_another_map_s_size_are_refused()
    {
        var (session, map) = New();
        using var _ = session;
        var asked = session.CostsOf(0);
        Assert.True(asked.TryGet(out var tiles));
        var costs = new MapCosts();

        var refused = false;
        try
        {
            costs.Read(map.Size - 1, map.Size, tiles); // a tile of the last column is off a map one column narrower
        }
        catch (ArgumentOutOfRangeException)
        {
            refused = true;
        }

        Assert.True(refused);
        Assert.Equal((0, 0), (costs.Width, costs.Height)); // what it held: nothing yet
    }

    [Fact]
    public void Costs_read_from_an_empty_answer_hold_no_tile_the_kind_crosses()
    {
        var costs = new MapCosts();

        costs.Read(3, 2, default); // a route kind the map hasn't

        Assert.Equal((3, 2, 0, 0), (costs.Width, costs.Height, costs.Dearest, costs.Cost(2, 1)));
    }
#endif
}
