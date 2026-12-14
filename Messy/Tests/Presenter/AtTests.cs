using Loum;
using Loum.Presentation;
using Loum.Presentation.Looks;
using Loum.TestSupport;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Tests.Game;

namespace Messy.Tests.Presenter;

/// <summary>
/// The first game queries (#382, decision 517), asked as a presenter asks them, through the methods its assembly's
/// generator writes: Messy's <see cref="At"/>, what stands on a tile, on the seeds' maps, after a building is placed and
/// removed and after a terrain's edit; and Loum's <see cref="EntryOf"/>, which entry a unit and a building were made
/// from.
/// </summary>
public sealed class AtTests
{
    private static MessyGame New(ulong seed) => MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc);

    // The one item an ask answered at once.
    private static T One<T>(QueryHandle<T> handle)
        where T : unmanaged
    {
        Assert.True(handle.TryGet(out var answer));
        Assert.Equal(1, answer.Length);
        return answer[0];
    }

    // What a tile should answer, worked out from the map's own lists: the first tree or boulder, in the map's order,
    // whose footprint cuts it (Footprints.Of's rule); and how many cut it.
    private static (int Kind, Position At, int Count) Expected(
        List<(PlacedObject Placed, Footprint Footprint)> objects,
        int x,
        int y
    )
    {
        var (kind, at, count) = (-1, default(Position), 0);
        foreach (var (placed, footprint) in objects)
        {
            if (!footprint.Cuts(x, y))
                continue;
            if (count++ == 0)
                (kind, at) = (placed.Entry, placed.At);
        }
        return (kind, at, count);
    }

    // The map's trees and boulders, each with its footprint where it stands, in the map's order.
    private static List<(PlacedObject, Footprint)> Footprints(MessyMap map)
    {
        var objects = new List<(PlacedObject, Footprint)>();
        foreach (var placed in map.Placed)
        {
            if (map.Objects.IsBuilding(placed.Entry))
                continue; // a building is At's Building, never its MapObject
            if (map.Objects.Footprint(placed.Entry, placed.At) is { } footprint)
                objects.Add((placed, footprint));
        }
        return objects;
    }

    [Fact]
    public void On_the_seeds_maps_every_tile_answers_its_terrain_and_the_first_object_covering_it()
    {
        var (shared, covered) = (0, 0);
        foreach (var seed in (ulong[])[1, 2, 3])
        {
            var game = New(seed);
            using var session = new SimSession(game.Sim);
            var map = game.Map;
            var objects = Footprints(map);
            for (var y = 0; y < map.Size; y++)
            {
                for (var x = 0; x < map.Size; x++)
                {
                    var on = One(session.At(x, y));
                    var (kind, at, count) = Expected(objects, x, y);
                    Assert.Equal(map.At(x, y), on.Terrain);
                    Assert.True(kind == on.MapObject, $"seed {seed}, tile ({x}, {y}): {on}, not object {kind}");
                    Assert.Equal(kind >= 0 ? at : default, on.MapObjectAt);
                    Assert.Equal(kind >= 0, on.HasMapObject);
                    Assert.False(on.HasBuilding);
                    (shared, covered) = (shared + (count > 1 ? 1 : 0), covered + (count > 0 ? 1 : 0));
                }
            }
            // A tile off the map: nothing there.
            Assert.True(session.At(-1, 0).TryGet(out var off));
            Assert.True(off.IsEmpty);
            Assert.True(session.At(0, map.Size).TryGet(out var past));
            Assert.True(past.IsEmpty);
        }
        Assert.True(
            covered > 0 && shared > 0,
            $"{covered} tiles covered, {shared} by two objects: both must be asked."
        );
    }

    // The command pages' check (#374): a building placed, found under its tiles, told by its entry, then removed.
    [Fact]
    public void A_placed_warehouse_is_on_each_tile_it_covers_as_a_site_and_gone_once_removed()
    {
        var game = New(1);
        using var session = new SimSession(game.Sim);
        var (x, y) = ConstructionTests.NearestFreeForWarehouse(game.Map);
        var rules = PlacementRules.Of(BakedContent.Data);
        var check = new PlaceAnswer(rules);
        Placement.Check(game.Map, rules, BakedContent.Data.Id(Buildings.Warehouse).AsRef, x, y, check);
        var tiles = check.Tiles.ToArray();
        var positions = session.Snapshot.Component<Position>();
        var sites = session.Snapshot.Component<Construction>();

        session.Send(PlaceBuilding.Of(BakedContent.Data, Buildings.Warehouse, x, y));
        session.Step(1);

        var building = One(session.At(x, y)).Building;
        var slot = session.Snapshot.SlotOf(building);
        Assert.NotEqual(Snapshot.NoSlot, slot);
        Assert.Equal(MessyMap.Centre(x, y), positions.Current(slot)); // the entity standing at the footprint's centre
        Assert.True(sites.Has(slot));
        Assert.True(tiles.Length > 1);
        foreach (var tile in tiles)
        {
            var on = One(session.At(tile.X, tile.Y));
            Assert.True(on.HasBuilding, $"tile ({tile.X}, {tile.Y})");
            Assert.Equal(building, on.Building);
            Assert.True(on.Site);
            Assert.EndsWith($", building {building.Value}, a site", on.ToString(), StringComparison.Ordinal);
        }
        var warehouse = session.Looks.TemplateOf(Buildings.Warehouse);
        Assert.Equal(warehouse, One(session.EntryOf(building)).Template);
        Assert.Equal(LookId.Of(Buildings.Warehouse), session.Looks.Entry(warehouse));

        session.Send(new RemoveBuilding(building));
        session.Step(1);

        foreach (var tile in tiles)
            Assert.False(One(session.At(tile.X, tile.Y)).HasBuilding);
        Assert.True(session.EntryOf(building).TryGet(out var gone));
        Assert.True(gone.IsEmpty);
    }

    // OnTile.Site's promise: false once the site is built, the building still there. A point's worth to build, so the
    // builders finish it as they get there.
    [Fact]
    public void A_site_once_built_is_on_its_tiles_as_a_building_and_no_site()
    {
        var game = New(1);
        using var session = new SimSession(game.Sim);
        var (x, y) = ConstructionTests.NearestFreeForWarehouse(game.Map);
        session.Send(PlaceBuilding.Of(BakedContent.Data, Buildings.Warehouse, x, y));
        session.Step(1);
        var building = One(session.At(x, y)).Building;
        SimUnits.Add(game.Sim, building, new Construction(1, 0, 0, false));
        var snapshot = session.Snapshot;
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            if (snapshot.IdOf(slot) != building)
                session.Send(new AssignBuilder(snapshot.IdOf(slot), building)); // those that can't build are refused
        }

        var ticks = 0;
        while (One(session.At(x, y)).Site && ticks++ < 3_000)
            session.Step(1);

        var built = One(session.At(x, y));
        Assert.True(built.HasBuilding, $"no building after {ticks} ticks");
        Assert.False(built.Site, $"still a site after {ticks} ticks");
        Assert.Equal(building, built.Building);
    }

    [Fact]
    public void A_tiles_terrain_is_the_edited_one_once_its_edit_has_run()
    {
        var game = New(1);
        using var session = new SimSession(game.Sim);
        var rock = session.Map.TerrainOf(Terrains.Rock);
        var (x, y) = (3, 5);
        Assert.NotEqual(rock, One(session.At(x, y)).Terrain); // the seed's map has none there to begin with

        session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Rock, x, y, 1, 1));
        Assert.NotEqual(rock, One(session.At(x, y)).Terrain); // the edit runs on the next tick
        session.Step(1);

        Assert.Equal(rock, One(session.At(x, y)).Terrain);
        Assert.Equal(game.Map.At(x, y), rock);
    }

    [Fact]
    public void Entry_of_gives_each_units_entry_as_the_snapshots_template()
    {
        var game = New(1);
        using var session = new SimSession(game.Sim);
        var snapshot = session.Snapshot;

        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            var made = One(session.EntryOf(snapshot.IdOf(slot)));
            Assert.Equal(snapshot.Templates.Current(slot), made.Template);
            Assert.Equal("units", session.Looks.Entry(made.Template).Section);
        }
    }

    [Fact]
    public void Messys_catalogue_lists_at_and_its_tile_and_can_place()
    {
        var queries = Messy.Game.LoumCommands.Catalogue.Queries;

        Assert.Equal(2, queries.Length);
        Assert.Equal(("at", "can_place"), (queries[0].Name, queries[1].Name));
        Assert.Equal(2, queries[0].Fields.Length);
        Assert.Equal(("x", "y"), (queries[0].Fields[0].Name, queries[0].Fields[1].Name));
        Assert.Equal(3, queries[1].Fields.Length);
        Assert.Equal("building", queries[1].Fields[0].Name);
    }
}

/// <summary>
/// Asking <see cref="At"/> and <see cref="EntryOf"/> every frame allocates nothing once their buffers have grown, a
/// building standing among the trees (decision 517, CSharpRules X5).
/// </summary>
[Collection(MovementAllocations.Name)]
public sealed class AtAllocationTests
{
    [Fact]
    public void Asking_at_and_entry_of_each_frame_allocates_nothing()
    {
        var game = MessyGame.New(BakedContent.Data, 1, Factions.Goblin, Factions.Orc);
        using var session = new SimSession(game.Sim);
        var (x, y) = ConstructionTests.NearestFreeForWarehouse(game.Map);
        session.Send(PlaceBuilding.Of(BakedContent.Data, Buildings.Warehouse, x, y));
        session.Step(1);
        var (buildings, made) = (0L, 0L);

        var asked = Allocated.By(
            () =>
            {
                for (var tile = 0; tile < 16; tile++)
                {
                    if (session.At(x - 2 + (tile % 4), y - 2 + (tile / 4)).TryGet(out var on))
                    {
                        foreach (var item in on)
                            buildings += item.HasBuilding ? 1 : 0; // the building's path, its search among the standing
                    }
                }
                if (session.EntryOf(session.Snapshot.IdOf(0)).TryGet(out var entry))
                    made += entry.Length;
                session.Step(0);
            },
            times: 200
        );

        Assert.Equal((0L, 0L, 0L), asked);
        Assert.True(buildings > 0 && made > 0, $"{buildings} tiles answered a building, {made} entries");
    }
}
