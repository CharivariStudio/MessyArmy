using Loum.Authoring;
using Loum.Presentation;
using Loum.Presentation.Console;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Presenter;
using Messy.Tests.Data;
using Messy.Tests.Game;
using GameCommands = Messy.Game.LoumCommands; // the game's catalogue, not this assembly's own

namespace Messy.Tests.Presenter;

/// <summary>
/// Whether a building may stand on a tile, asked of the sim (#383, decision 517 amended): <see cref="CanPlace"/>, the
/// rule <see cref="PlaceBuilding"/> runs on its tick, over the sim's own map, answering each tile the building would
/// cover with its status, its refusal the worst of them (<see cref="CanPlace.RefusalOf"/>). It answers as the client's
/// own check did over its copy of the map (#280), on every tile of a seed's map for each building, and the console's
/// <c>can_place</c> is the same query, its refusals named as <c>place_building</c>'s rejections are.
/// </summary>
public sealed class CanPlaceTests
{
    private static Ref<BuildingEntry> Warehouse => BakedContent.Data.Id(Buildings.Warehouse).AsRef;

    // The answer to CanPlace, at once: its tiles and the refusal read from them.
    private static (PlaceTile[] Tiles, PlaceRefusal? Refusal) Asked(
        SimSession session,
        Ref<BuildingEntry> building,
        int x,
        int y
    )
    {
        Assert.True(session.CanPlace(building, x, y).TryGet(out var answer));
        return (answer.Items.ToArray(), CanPlace.RefusalOf(answer.Items, session.Map.ReadOnly));
    }

    // The map as the client's own check read it before #383 (ClientGround): the session's answers and facts, each tile's
    // terrain matched to the data's rules by name, each tile's mask joined from the facts' footprints.
    private sealed class AnsweredGround(MapFacts facts, byte[] tiles, ulong[] masks, PlacementRules rules)
        : IPlacementGround
    {
        public bool IsReadOnly => facts.ReadOnly;

        public bool Holds(int x, int y) => (uint)x < (uint)facts.Width && (uint)y < (uint)facts.Height;

        public int Terrain(int x, int y) => rules.TerrainPlace(facts.Terrains[tiles[(y * facts.Width) + x]]);

        public ulong Mask(int x, int y) => masks[(y * facts.Width) + x];
    }

    // Decision 517 amended: the ghost's question, asked of the sim, answers as the client's own check did over the
    // session's map and the data's rules: every building on every tile, after two placements, a removal and a terrain
    // edit, each tile's status among it.
    [Fact]
    public void CanPlace_answers_as_the_clients_own_check_did_on_every_tile_for_each_building()
    {
        var (session, map) = MapQueryTests.New();
        using var _ = session;
        var data = BakedContent.Data;
        var (x, y) = MapQueryTests.FreeForWarehouse(map);
        session.Send(PlaceBuilding.Of(data, Buildings.Warehouse, x, y));
        session.Step(1);
        Assert.True(session.At(x, y).TryGet(out var first));
        var (x2, y2) = MapQueryTests.FreeForWarehouse(map);
        session.Send(PlaceBuilding.Of(data, Buildings.Warehouse, x2, y2));
        session.Send(SetTerrain.Of(data, Terrains.Water, x2 + 4, y2, 3, 3));
        session.Step(1);
        session.Send(new RemoveBuilding(first[0].Building));
        session.Step(1);
        Assert.Equal(1, map.Placed.ToArray().AsValueEnumerable().Count(p => map.Objects.IsBuilding(p.Entry)));

        var rules = PlacementRules.Of(data);
        var (tiles, placed) = MapQueryTests.Answered(session);
        var ground = new AnsweredGround(session.Map, tiles, MapQueryTests.Masks(session.Map, placed), rules);
        var expected = new PlaceAnswer(rules);
        var seen = new HashSet<TileStatus>();
        for (var number = 0; number < map.Objects.Buildings.Index.Count; number++)
        {
            var building = map.Objects.Buildings.Index.RefOf(number);
            for (var tile = 0; tile < map.Size * map.Size; tile++)
            {
                var (tx, ty) = (tile % map.Size, tile / map.Size);
                Placement.Check(ground, rules, building, tx, ty, expected);
                var (answered, refusal) = Asked(session, building, tx, ty);
                Assert.True(expected.Refusal == refusal, $"{building} at ({tx}, {ty})");
                // Its point off the map where no tile it covers is, its centre tile left free (decision 500): a tile
                // of its own, so the answer's worst status is the refusal.
                PlaceTile[] own = [.. expected.Tiles];
                var offTile = own.AsValueEnumerable().Any(static t => t.Status == TileStatus.OffMap);
                if (expected.Refusal == PlaceRefusal.OffMap && !offTile)
                {
                    own = [.. own, new PlaceTile(tx, ty, TileStatus.OffMap)];
                }
                Assert.Equal(own, answered);
                foreach (var each in answered)
                    seen.Add(each.Status);
            }
        }
        Assert.Equal(
            [TileStatus.Free, TileStatus.OffMap, TileStatus.NotBuildable, TileStatus.Blocked],
            seen.AsValueEnumerable().Order().ToArray()
        );
    }

    [Fact]
    public void On_a_free_place_a_building_may_stand_and_on_a_building_it_may_not()
    {
        var (session, map) = MapQueryTests.New();
        using var _ = session;
        var (x, y) = MapQueryTests.FreeForWarehouse(map);

        var (free, may) = Asked(session, Warehouse, x, y);
        Assert.Null(may);
        Assert.NotEmpty(free);
        Assert.All(free, static tile => Assert.Equal(TileStatus.Free, tile.Status));

        session.Send(PlaceBuilding.Of(BakedContent.Data, Buildings.Warehouse, x, y));
        session.Step(1);

        var (taken, refusal) = Asked(session, Warehouse, x, y);
        Assert.Equal(PlaceRefusal.Blocked, refusal);
        Assert.Equal(
            free.AsValueEnumerable().Select(static t => (t.X, t.Y)).ToArray(),
            taken.AsValueEnumerable().Select(static t => (t.X, t.Y)).ToArray()
        );
    }

    [Fact]
    public void Off_the_map_each_tile_says_off_map()
    {
        using var session = MapQueryTests.New().Session;

        var (tiles, refusal) = Asked(session, Warehouse, -5, 0);

        Assert.Equal(PlaceRefusal.OffMap, refusal);
        Assert.NotEmpty(tiles);
        Assert.All(tiles, static tile => Assert.Equal(TileStatus.OffMap, tile.Status));
    }

    // Decision 490: on a `--map` game every placement is refused read-only, as the sim rejects it: no tile.
    [Fact]
    public void On_a_map_read_from_a_file_no_tile_is_answered_and_the_refusal_is_read_only()
    {
        var data = GameDataFileTests.Points;
        using var session = MapQueryTests.FileSession(data, static (_, _) => 1);

        var (tiles, refusal) = Asked(session, data.Id(Buildings.Warehouse).AsRef, 5, 5);

        Assert.Empty(tiles);
        Assert.Equal(PlaceRefusal.ReadOnlyMap, refusal);
    }

    // A value that names no building of the data: no tile, refused as no such building.
    [Fact]
    public void No_building_answers_no_tile_and_reads_as_no_such_building()
    {
        using var session = MapQueryTests.New().Session;

        var (tiles, refusal) = Asked(session, default, 5, 5);

        Assert.Empty(tiles);
        Assert.Equal(PlaceRefusal.NoSuchBuilding, refusal);
    }

    // The refusal read from tiles: the worst status, a smaller one the worse (decision 497).
    [Fact]
    public void The_refusal_read_from_an_answer_is_its_worst_tiles()
    {
        PlaceTile[] tiles =
        [
            new(0, 0, TileStatus.Free),
            new(1, 0, TileStatus.Blocked),
            new(2, 0, TileStatus.NotBuildable),
        ];

        Assert.Equal(PlaceRefusal.NotBuildable, CanPlace.RefusalOf(tiles, readOnlyMap: false));
        Assert.Equal(PlaceRefusal.Blocked, CanPlace.RefusalOf(tiles.AsSpan(0, 2), readOnlyMap: false));
        Assert.Null(CanPlace.RefusalOf(tiles.AsSpan(0, 1), readOnlyMap: false));
        Assert.Equal(PlaceRefusal.ReadOnlyMap, CanPlace.RefusalOf([], readOnlyMap: true));
        Assert.Equal(PlaceRefusal.NoSuchBuilding, CanPlace.RefusalOf([], readOnlyMap: false));
    }

    // The console's can_place is the query, typed (#383): each tile on a line, its status by name.
    [Fact]
    public async Task The_console_s_can_place_is_the_query_a_tile_a_line()
    {
        var (session, map) = MapQueryTests.New();
        using var _ = session;
        var console = new CommandConsole();
        console.Context.Data = BakedContent.Data;
        console.Context.Parsers.Add(new PositionParser()); // move_unit's, as the game's console has it
        var commands = new SimCommands([Loum.LoumCommands.Catalogue, GameCommands.Catalogue], session, console);
        console.Add(commands);
        var (x, y) = MapQueryTests.FreeForWarehouse(map);

        Assert.Equal(ConsoleStatus.Done, await console.Submit($"can_place warehouse {x} {y}"));
        var free = console.Log.Last?.Text ?? "";
        Assert.Equal(ConsoleStatus.Done, await console.Submit("can_place warehouse -5 0"));
        var off = (console.Log.Last?.Text ?? "").Split('\n');
        var refused = await console.Submit("can_place castle 5 5"); // a key that's no building: the parser's

        Assert.DoesNotContain("OffMap", free, StringComparison.Ordinal);
        Assert.Contains(" Free", free, StringComparison.Ordinal);
        Assert.EndsWith(":", off[0], StringComparison.Ordinal);
        Assert.All(off[1..], static line => Assert.EndsWith(" OffMap", line, StringComparison.Ordinal));
        Assert.Equal(ConsoleStatus.Failed, refused);
    }

    // One spelling: each refusal a ghost reads is the name the catalogue gives place_building's rejection of it.
    [Fact]
    public void Each_refusal_is_said_as_a_rejection_of_place_building_says_it()
    {
        var place = GameCommands
            .Catalogue.Commands.ToArray()
            .AsValueEnumerable()
            .Single(static command => command.Name == "place_building");

        foreach (var refusal in Enum.GetValues<PlaceRefusal>())
            Assert.Equal(place.Reason((int)refusal), refusal.ToString());
    }
}

/// <summary>
/// Asking <see cref="CanPlace"/> every frame, as a ghost does, allocates nothing once its buffer has grown, a building
/// standing among the trees (decision 517, CSharpRules X5).
/// </summary>
[Collection(MovementAllocations.Name)]
public sealed class CanPlaceAllocationTests
{
    [Fact]
    public void Asking_can_place_each_frame_allocates_nothing()
    {
        var game = MessyGame.New(BakedContent.Data, 1, Factions.Goblin, Factions.Orc);
        using var session = new SimSession(game.Sim);
        var (x, y) = ConstructionTests.NearestFreeForWarehouse(game.Map);
        session.Send(PlaceBuilding.Of(BakedContent.Data, Buildings.Warehouse, x, y));
        session.Step(1);
        var warehouse = BakedContent.Data.Id(Buildings.Warehouse).AsRef;
        var blocked = 0L;

        var asked = Allocated.By(
            () =>
            {
                for (var tile = 0; tile < 16; tile++)
                {
                    if (session.CanPlace(warehouse, x - 2 + (tile % 4), y - 2 + (tile / 4)).TryGet(out var tiles))
                        blocked += CanPlace.RefusalOf(tiles.Items, readOnlyMap: false) == PlaceRefusal.Blocked ? 1 : 0;
                }
                session.Step(0);
            },
            times: 200
        );

        Assert.Equal((0L, 0L, 0L), asked);
        Assert.True(blocked > 0, "no ask was blocked by the warehouse");
    }
}
