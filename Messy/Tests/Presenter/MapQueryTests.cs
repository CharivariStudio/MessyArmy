using System.Globalization;
using System.Text;
using Loum;
using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Tests.Data;
using Messy.Tests.Game;

namespace Messy.Tests.Presenter;

/// <summary>
/// Messy's map through a presenter's session (decision 517, amended, #383): its fixed facts, read once, and its grid
/// and objects, asked (<see cref="TilesOf"/>, <see cref="PlacedOf"/>), are the sim's map, terrain by tile, the objects
/// placed in its order, each tile's mask worked out from the facts' shapes, and the route kinds: on the seeds' maps,
/// after a <see cref="SetTerrain"/>, after placements and a removal, after several ticks' edits taken in one snapshot
/// in order, for a session opened after an edit, and after a load and a hot reload. Its terrains are numbered in the
/// data's order, a map read from a file's made-up ones after them. And the costs' query of the debug view, a dev
/// build's alone.
/// </summary>
public sealed class MapQueryTests
{
    internal static (SimSession Session, MessyMap Map) New(ulong seed = 1)
    {
        var game = MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc);
        return (new SimSession(game.Sim), game.Map);
    }

    // Two answers of the map alike, item by item.
    private static bool Same((byte[] Tiles, MapPlacement[] Placed) a, (byte[] Tiles, MapPlacement[] Placed) b) =>
        a.Tiles.AsSpan().SequenceEqual(b.Tiles) && a.Placed.AsSpan().SequenceEqual(b.Placed);

    // The map's grid and objects, as the session's queries answer them now.
    internal static (byte[] Tiles, MapPlacement[] Placed) Answered(SimSession session)
    {
        Assert.True(session.TilesOf().TryGet(out var tiles));
        Assert.True(session.PlacedOf().TryGet(out var placed));
        return (tiles.Items.ToArray(), placed.Items.ToArray());
    }

    // Each tile's mask, joined from the footprints the facts give the objects answered, as a view works it out.
    internal static ulong[] Masks(MapFacts facts, MapPlacement[] placed)
    {
        var masks = new ulong[facts.Width * facts.Height];
        foreach (var each in placed)
        {
            if (facts.Footprint(each) is not { } footprint)
                continue;
            for (var y = 0; y < footprint.Masks.Height; y++)
            {
                for (var x = 0; x < footprint.Masks.Width; x++)
                {
                    int tileX = footprint.From.X + x,
                        tileY = footprint.From.Y + y;
                    if (
                        footprint.Cuts(tileX, tileY)
                        && tileX >= 0
                        && tileY >= 0
                        && tileX < facts.Width
                        && tileY < facts.Height
                    )
                    {
                        masks[(tileY * facts.Width) + tileX] |= footprint.Masks[x, y];
                    }
                }
            }
        }
        return masks;
    }

    // The session's facts and answers against the sim's own map, every part of it.
    internal static void AssertAnswers(MessyMap map, SimSession session)
    {
        var facts = session.Map;
        Assert.Equal((map.Size, map.Size, map.SubTiles), (facts.Width, facts.Height, facts.SubTiles));
        Assert.Equal(
            map.Terrains.Keys.AsValueEnumerable().Select(static key => MapRules.TerrainName(key)).ToArray(),
            facts.Terrains
        );
        // A map object's kind is named by its section; a building's key carries its own (`buildings.warehouse`).
        Assert.Equal(
            map.Objects.Keys.AsValueEnumerable()
                .Select((key, kind) => map.Objects.IsBuilding(kind) ? key : $"map_objects.{key}")
                .ToArray(),
            facts.Kinds
        );
        for (var kind = 0; kind < map.Objects.Count; kind++)
            Assert.Equal(map.Objects.Shapes(kind), facts.Shapes(kind));
        var kinds = ValueEnumerable
            .Range(0, map.Terrains.Kinds)
            .Select(kind => new MapRouteKind(map.Terrains.Name(kind), map.Terrains.Radius(kind)))
            .ToArray();
        Assert.Equal(kinds, facts.RouteKinds);
        Assert.Equal(map.Terrains.Kind(MessyTerrains.Walk), facts.Walker);

        var (tiles, placed) = Answered(session);
        Assert.Equal(map.Tiles.ToArray(), tiles);
        // In the sim's own order: a view keeps its scenes in it.
        Assert.Equal(
            map.Placed.ToArray()
                .AsValueEnumerable()
                .Select(static p => new MapPlacement(p.At.X, p.At.Y, p.Entry))
                .ToArray(),
            placed
        );
        var masks = new ulong[map.Size * map.Size];
        for (var y = 0; y < map.Size; y++)
        {
            for (var x = 0; x < map.Size; x++)
                masks[(y * map.Size) + x] = map.Mask(x, y);
        }
        Assert.Equal(masks, Masks(facts, placed));
    }

    // The place of `entry` among its section's entries, the data's order: what a presenter's numbers are.
    private static int DataPlace<T>(GameData data, EntryKey<T> entry)
        where T : struct, ISectionData<T>
    {
        var ids = data.Ids<T>();
        var id = data.Id(entry);
        for (var place = 0; place < ids.Length; place++)
        {
            if (ids[place] == id)
                return place;
        }
        return -1;
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(4UL)]
    [InlineData(11UL)]
    public void The_map_query_is_the_sims_map_on_a_seeds_map(ulong seed)
    {
        var (session, map) = New(seed);
        using var _ = session;

        Assert.NotEmpty(map.Placed.ToArray()); // footprints to mask
        Assert.NotEmpty(session.Map.RouteKinds);
        AssertAnswers(map, session);
        // Numbered in the data's order (#383), as the sim's map numbers them.
        var data = BakedContent.Data;
        Assert.Equal(DataPlace(data, Terrains.Grass), session.Map.TerrainOf(Terrains.Grass));
        Assert.Equal(DataPlace(data, Terrains.Rock), session.Map.TerrainOf(Terrains.Rock));
        Assert.Equal(map.Terrains.Place(Terrains.Rock), session.Map.TerrainOf(Terrains.Rock));
        Assert.Equal(DataPlace(data, MapObjects.Tree), session.Map.KindOf(MapObjects.Tree));
        Assert.Equal(map.Objects.Place(MapObjects.BerryBush), session.Map.KindOf(MapObjects.BerryBush));
        // A handle of another section names none of them: refused, not taken for one keyed alike.
        Assert.Throws<ArgumentException>(() => session.Map.TerrainOf(MapObjects.Tree));
        Assert.Throws<ArgumentException>(() => session.Map.KindOf(Terrains.Grass));
    }

    // A map read from a file (decision 487) numbers its terrains as the data does, its made-up ones after the data's:
    // `At` and `TilesOf` give a terrain the place a handle names.
    [Fact]
    public void A_map_read_from_a_file_numbers_its_terrains_as_the_data_its_made_up_ones_after()
    {
        var data = GameDataFileTests.Points;
        // Its tiles show grass (1), then dirt (2), rock (0) and cost_3 (3) first.
        static int Cost(int x, int y) =>
            (x, y) switch
            {
                (1, 0) => 2,
                (2, 0) => 0,
                (3, 0) => 3,
                _ => 1,
            };
        using var session = FileSession(data, Cost);
        var named = MessyTerrains.Of(data);
        var keys = named.Keys.AsValueEnumerable().Select(static key => MapRules.TerrainName(key)).ToArray();

        Assert.Equal([.. keys, "terrains.cost_3"], session.Map.Terrains);
        var (tiles, _) = Answered(session);
        Assert.Equal(
            [
                session.Map.TerrainOf(Terrains.Grass),
                session.Map.TerrainOf(Terrains.Dirt),
                session.Map.TerrainOf(Terrains.Rock),
                named.Count,
            ],
            tiles.AsValueEnumerable().Take(4).Select(static tile => (int)tile).ToArray()
        );
        Assert.Equal(DataPlace(data, Terrains.Dirt), session.Map.TerrainOf(Terrains.Dirt));
        Assert.True(session.At(1, 0).TryGet(out var on));
        Assert.Equal(session.Map.TerrainOf(Terrains.Dirt), on[0].Terrain);
    }

    // A map read from a file takes no edit (decision 490): the session's facts say so; a seed's map takes edits.
    [Fact]
    public void A_map_read_from_a_file_reaches_the_session_read_only()
    {
        using var file = FileSession(GameDataFileTests.Points, static (_, _) => 1);
        var (seeded, _) = New();
        using var generated = seeded;

        Assert.True(file.Map.ReadOnly);
        Assert.False(generated.Map.ReadOnly);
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

    // A placement sent as a player sends it: ConstructionSystem runs it on its tick, its change a moment of that frame,
    // and PlacedOf answers its building among the trees, by its own key (decisions 506, 507 and 517). Removed, it's
    // gone from the answer, a moment of its own.
    [Fact]
    public void A_building_placed_and_removed_by_its_commands_comes_and_goes_in_the_answers()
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
        Assert.Equal("buildings.warehouse", session.Map.Kinds[kind]);
        Assert.Contains(new MapPlacement(point.X, point.Y, kind), Answered(session).Placed);
        AssertAnswers(map, session);

        Assert.True(session.At(x, y).TryGet(out var on));
        session.Send(new RemoveBuilding(on[0].Building));
        session.Step(1);

        Assert.Equal(
            [new MapChange(MapChangeKind.Removed, point.X, point.Y, 0, 0, kind)],
            session.Snapshot.Map.Changes.ToArray()
        );
        Assert.DoesNotContain(new MapPlacement(point.X, point.Y, kind), Answered(session).Placed);
        AssertAnswers(map, session);
    }

    [Fact]
    public void After_a_set_terrain_the_answers_are_the_sims_edited_map()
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
        Assert.Equal(rock, Answered(session).Tiles[(14 * map.Size) + 14]);
        AssertAnswers(map, session);
        var edits = session.Snapshot.Map.Edits;

        session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Rock, 10, 12, 5, 3)); // changes no tile: none recorded
        session.Step(1);

        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        Assert.Equal(edits, session.Snapshot.Map.Edits);
    }

    // A view asking the map again on the snapshot's change moments, as Messy's map view does: each step's edit is drawn
    // in that frame where answers come at once, and by the next where they come a step late (decision 517's delay).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_view_asking_on_the_change_moments_follows_each_edit(bool delayed)
    {
        var (session, map) = New();
        using var _ = session;
#if LOUM_NAMES
        session.DelayAnswers = delayed;
#else
        if (delayed)
            return; // a release build has no delay
#endif
        var view = new TilesView(session);
        view.Frame(); // its first ask
        session.Step(0);
        view.Frame();
        Assert.Equal(map.Tiles.ToArray(), view.Drawn);
        var (rock, water) = (map.Terrains.Place(Terrains.Rock), map.Terrains.Place(Terrains.Water));

        for (var edit = 0; edit < 4; edit++)
        {
            var terrain = edit % 2 == 0 ? Terrains.Rock : Terrains.Water;
            session.Send(SetTerrain.Of(BakedContent.Data, terrain, 20 + edit, 20, 1, 1));
            session.Step(1);
            Assert.Equal(1, session.Snapshot.Map.Changes.Length); // the moment, in this frame
            view.Frame();
            if (delayed)
            {
                Assert.NotEqual(map.Tiles.ToArray(), view.Drawn); // asked, its answer still to come
                session.Step(0);
                view.Frame();
            }
            Assert.Equal(map.Tiles.ToArray(), view.Drawn);
            Assert.Equal(edit % 2 == 0 ? rock : water, view.Drawn[(20 * map.Size) + 20 + edit]);
        }
    }

    // What Messy's map view does with the tiles, its drawing a copy: the answer the step gave, then asked again when
    // the map changed, then the answer given at once.
    private sealed class TilesView(SimSession session)
    {
        private long _edits = -1;
        private QueryHandle<byte> _asked;

        public byte[] Drawn { get; private set; } = [];

        public void Frame()
        {
            Take();
            if (session.Snapshot.Map.Edits != _edits)
                (_asked, _edits) = (session.TilesOf(), session.Snapshot.Map.Edits);
            Take();
        }

        private void Take()
        {
            if (_asked == default || _asked.Waiting)
                return;
            if (!_asked.Ready)
                _asked = session.TilesOf();
            if (!_asked.TryGet(out var tiles))
                return;
            Drawn = tiles.Items.ToArray();
            _asked = default;
        }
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
        var tiles = Answered(session).Tiles;
        Assert.Equal(
            (rock, water, water),
            (tiles[(21 * map.Size) + 21], tiles[(23 * map.Size) + 23], tiles[(25 * map.Size) + 25])
        );
        AssertAnswers(map, session);
    }

    [Fact]
    public void A_session_opened_after_an_edit_asks_the_edited_map()
    {
        var game = MessyGame.New(BakedContent.Data, 1, Factions.Goblin, Factions.Orc);
        var (sim, map) = (game.Sim, game.Map);
        var rock = map.Terrains.Place(Terrains.Rock);
        sim.Send(0, SetTerrain.Of(BakedContent.Data, Terrains.Rock, 30, 2, 2, 40));
        sim.Step();
        sim.Step();

        using var session = new SimSession(sim);

        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        Assert.Equal(rock, Answered(session).Tiles[(41 * map.Size) + 31]);
        AssertAnswers(map, session);
    }

    // A game played on: an edit of the terrain and a warehouse placed, a tick run.
    private static MessyGame Played()
    {
        var data = BakedContent.Data;
        var game = MessyGame.New(data, 1, Factions.Goblin, Factions.Orc);
        var (x, y) = FreeForWarehouse(game.Map);
        game.Sim.Send(0, SetTerrain.Of(data, Terrains.Rock, 3, 3, 4, 2));
        game.Sim.Send(0, PlaceBuilding.Of(data, Buildings.Warehouse, x, y));
        game.Sim.Step();
        return game;
    }

    // A load makes another sim: a session on it reads the map's facts again and asks its grid and objects, the edits and
    // the building the save holds among them. The one path a presenter takes after a load, and after a reload.
    [Fact]
    public void After_a_load_a_new_session_reads_the_facts_again_and_asks_the_saved_map()
    {
        var data = BakedContent.Data;
        var sim = Played().Sim;
        MapSaveTests.InFolder(folder =>
        {
            var path = Path.Combine(folder, "a.sav");
            MapSaveTests.Write(sim, path);
            using var played = new SimSession(sim); // owns the sim from here
            var expected = Answered(played);
            Assert.Contains(expected.Placed, p => played.Map.Kinds[p.Kind] == "buildings.warehouse");

            MessyMap? loadedMap = null;
            var load = Sim.Load(path, data, SaveCheck.Strict, s => loadedMap = MessySystems.Add(s, data), threads: 1);
            using var loaded = new SimSession(load.Sim ?? throw new InvalidOperationException($"{load.Refusal}"));

            Assert.True(Same(expected, Answered(loaded)), "the load's answers aren't the played map's");
            Assert.Equal(played.Map.Terrains, loaded.Map.Terrains);
            Assert.NotSame(played.Map, loaded.Map); // its own, read as it started
            AssertAnswers(loadedMap!, loaded); // !: the load added the systems
        });
    }

#if LOUM_NAMES
    // A hot reload (decision 422), dev builds only, the same: another sim, a new session reading its facts again.
    [Fact]
    public void After_a_reload_a_new_session_reads_the_facts_again_and_asks_the_reloaded_map()
    {
        var data = BakedContent.Data;
        using var sim = Played().Sim;
        MessyMap? reloadedMap = null;

        var reload = sim.Reload(data, s => reloadedMap = MessySystems.Add(s, data));

        using var reloaded = new SimSession(reload.Sim ?? throw new InvalidOperationException($"{reload.Refusal}"));
        using var played = new SimSession(Played().Sim); // the same game, played the same way
        Assert.True(Same(Answered(played), Answered(reloaded)), "the reload's answers aren't the played map's");
        AssertAnswers(reloadedMap!, reloaded); // !: the reload added the systems
    }
#endif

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
