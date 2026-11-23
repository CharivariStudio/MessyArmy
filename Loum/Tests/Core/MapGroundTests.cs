using Loum.Core;
using Loum.Values;

namespace Loum.Tests.Core;

/// <summary>
/// What stands on a map, as its routes take it (m5b; decisions 445, 454, 457, 459 and 460): the ground, each tile's
/// mask and the placed objects, under the Mosaic its sub-tile leaves, under JPSW a masked tile blocked whole (decision
/// 433); the line test; an edit's masks and objects; what a view reads. The kernel's own tests hold the leaves, their
/// prices and their shapes against references (leaves_tests.cpp); here is what C# sees.
/// </summary>
public sealed class MapGroundTests
{
    private const int SubTiles = 5;

    // A trunk, a diamond 150 milli-tiles each way round its point: the sub-tile its point is on at five a side.
    private static readonly Shapes Trunk = new([
        [
            [(-150, 0), (0, -150), (150, 0), (0, 150)],
        ],
    ]);

    private static readonly MapGround Ground = new(SubTiles, [Trunk]);

    // Each tile's mask of a map `width` by `height` tiles with `placed` on it, the masks of those sharing a tile joined
    // (decision 444, as a game makes them with Footprints.Of), and the placed objects.
    private static (ulong[] Masks, MapObject[] Objects) Stand(int width, int height, params MapPoint[] placed)
    {
        var masks = new ulong[width * height];
        foreach (var at in placed)
        {
            var footprint = Footprints.Of(SubTiles, Trunk, (at.X, at.Y))!; // !: a trunk covers its own sub-tile
            for (var y = 0; y < footprint.Masks.Height; y++)
            {
                for (var x = 0; x < footprint.Masks.Width; x++)
                {
                    int tx = footprint.From.X + x,
                        ty = footprint.From.Y + y;
                    if (tx >= 0 && ty >= 0 && tx < width && ty < height)
                        masks[(ty * width) + tx] |= footprint.Masks[x, y];
                }
            }
        }
        return (masks, [.. placed.AsValueEnumerable().Select(static at => new MapObject(at, 0))]);
    }

    // A map five tiles by three, of cost 1 but its middle column, rock (0) except the middle tile: what crosses it
    // crosses that tile. Two trunks stand on it, 400 milli-tiles apart, a sub-tile's room between them.
    private static readonly byte[] Column = Costs();

    private static byte[] Costs()
    {
        var costs = new byte[5 * 3];
        for (var tile = 0; tile < costs.Length; tile++)
            costs[tile] = (byte)(tile % 5 == 2 && tile / 5 != 1 ? 0 : 1);
        return costs;
    }

    private static readonly MapPoint[] Trunks = [new(2_300, 1_500), new(2_700, 1_500)];

    private static Map Made(Search search, int searches = 1)
    {
        var (masks, objects) = Stand(5, 3, Trunks);
        return search switch
        {
            Search.Mosaic => new Mosaic(5, 3, 1, Column, searches, Ground, masks, objects),
            Search.Mosaic2 => new Mosaic2(5, 3, 1, Column, searches, Ground, masks, objects),
            _ => new GridMap(5, 3, 1, Column, searches, Ground, masks),
        };
    }

    [Fact]
    public void A_ground_refuses_sub_tiles_and_radii_out_of_range_and_a_kind_with_no_shapes()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapGround(3, [Trunk]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapGround(5, [Trunk], [-1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapGround(5, [Trunk], [MapGround.MaxRadius + 1]));
        Assert.Throws<ArgumentNullException>(() => new MapGround(5, [null!])); // !: what's refused
        Assert.Throws<ArgumentNullException>(() => new MapGround(5, null!)); // !: as above
        // A kind spanning the most a footprint may, or more (decision 446), each way.
        static Shapes Bar(int along, int across) =>
            new([
                [
                    [(0, 0), (along, 0), (along, across), (0, across)],
                ],
            ]);
        Assert.Throws<ArgumentException>(() => new MapGround(5, [Bar(Footprints.MaxSpan, 100)]));
        Assert.Throws<ArgumentException>(() => new MapGround(5, [Bar(100, Footprints.MaxSpan)]));
        Assert.Single(new MapGround(5, [Bar(Footprints.MaxSpan - 1, 100)]).Kinds);
        var ground = new MapGround(8, [Trunk, Shapes.None], [0, MapGround.MaxRadius]);
        Assert.Equal((8, 2), (ground.SubTiles, ground.Kinds.Count));
        Assert.Equal([0, MapGround.MaxRadius], ground.Radii);
        Assert.Equal((5, 0), (MapGround.None.SubTiles, MapGround.None.Kinds.Count));
    }

    [Fact]
    public void A_map_refuses_masks_and_objects_not_as_its_ground_has_them()
    {
        var (masks, _) = Stand(5, 3, Trunks);
        var past = (ulong[])masks.Clone();
        past[0] = 1UL << 25; // a bit past five by five

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Mosaic(5, 3, 1, Column, 1, Ground, masks.AsSpan(0, 14), [])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => new Mosaic(5, 3, 1, Column, 1, Ground, past, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GridMap(5, 3, 1, Column, 1, Ground, past));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Mosaic(5, 3, 1, Column, 1, Ground, masks, [new MapObject(new MapPoint(5_000, 0), 0)])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Mosaic(5, 3, 1, Column, 1, Ground, masks, [new MapObject(new MapPoint(500, 500), 1)])
        );
        // JPSW reads the masks alone, and checks the objects as the Mosaic does.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new GridMap(5, 3, 1, Column, 1, Ground, masks, [new MapObject(new MapPoint(5_000, 0), 0)])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new GridMap(5, 3, 1, Column, 1, Ground, masks, [new MapObject(new MapPoint(500, 500), 1)])
        );
        using (var grid = new GridMap(5, 3, 1, Column, 1, Ground, masks, [new MapObject(new MapPoint(500, 500), 0)]))
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                grid.Edit(0, 0, 1, 1, [1], [0], [new MapObject(new MapPoint(1_500, 500), 0)])
            );
        }
        Assert.Throws<ArgumentNullException>(() => new Mosaic(5, 3, 1, Column, 1, null!, masks, [])); // !: refused
    }

    [Fact]
    public void Under_the_mosaic_a_route_threads_between_two_trunks_on_one_tile_where_jpsw_finds_none()
    {
        // Decisions 433 and 460: the middle tile is the only way across, two trunks on it. The Mosaic's leaves pass
        // between and round them, never on their sub-tiles nor touching them (decision 454); JPSW blocks the tile whole.
        using var mosaic = Made(Search.Mosaic);
        using var grid = Made(Search.Jpsw);
        MapPoint from = new(500, 1_500),
            goal = new(4_500, 1_500);
        var points = new MapPoint[64];

        var count = mosaic.Route(0, from, goal, points, out var cost);

        Assert.True(count > 0);
        Assert.True(mosaic.Reaches(0, from, goal));
        Assert.False(grid.Reaches(0, from, goal));
        Assert.Equal(0, grid.Route(0, from, goal, points, out _));
        var at = new MapPoint(500, 1_500);
        foreach (var turn in points.AsSpan(0, count))
        {
            Assert.True(mosaic.Clear(0, at, turn), $"{at} to {turn} isn't clear.");
            at = turn;
        }
        Assert.True(cost > 4 * 2 * Map.Straight); // dearer than four straight tiles: round a trunk
        Assert.All(Trunks, trunk => Assert.False(mosaic.Reaches(0, from, trunk))); // on a trunk's own sub-tile
    }

    [Fact]
    public void The_line_test_is_the_leaves_and_the_shapes_under_the_mosaic_and_the_tiles_under_jpsw()
    {
        // Decision 459: through a trunk, cut; past it on the same tile, clear under the Mosaic, the tile closed whole
        // under JPSW; along the open row of a map with no trunk, clear under both.
        using var mosaic = Made(Search.Mosaic);
        using var grid = Made(Search.Jpsw);
        MapPoint west = new(1_500, 1_300),
            east = new(3_500, 1_300),
            above = new(2_500, 500);

        Assert.False(mosaic.Clear(0, new MapPoint(1_500, 1_500), new MapPoint(3_500, 1_500))); // through both trunks
        Assert.True(mosaic.Clear(0, west, east)); // 200 above their points, 50 past their tops
        Assert.False(grid.Clear(0, west, east));
        Assert.False(mosaic.Clear(0, west, above)); // onto the rock above
        Assert.False(grid.Clear(0, west, above));
        Assert.True(mosaic.Clear(0, new MapPoint(500, 500), new MapPoint(1_500, 2_500)));
        Assert.True(grid.Clear(0, new MapPoint(500, 500), new MapPoint(1_500, 2_500)));
        Assert.True(grid.Clear(0, west, west));
        Assert.Throws<ArgumentOutOfRangeException>(() => mosaic.Clear(1, west, east));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Clear(0, west, new MapPoint(5_000, 0)));
    }

    [Fact]
    public void An_edit_with_masks_and_objects_leaves_the_tables_a_fresh_build_gives_and_reads_back()
    {
        // Decision 457: a trunk planted at the middle of tile (1, 1) by an edit of its tile, its mask and itself; then
        // taken away. Each time what a mosaic made so from the start holds.
        var (masks, objects) = Stand(5, 3, Trunks);
        var planted = new MapPoint(1_500, 1_500);
        var (plantedMasks, plantedObjects) = Stand(5, 3, [.. Trunks, planted]);
        using var mosaic = new Mosaic(5, 3, 1, Column, 1, Ground, masks, objects);
        using var fresh = new Mosaic(5, 3, 1, Column, 1, Ground, plantedMasks, plantedObjects);
        var before = mosaic.TablesHash(0);

        mosaic.Edit(1, 1, 1, 1, Column.AsSpan(6, 1), plantedMasks.AsSpan(6, 1), [new MapObject(planted, 0)]);

        Assert.Equal(fresh.TablesHash(0), mosaic.TablesHash(0));
        Assert.NotEqual(before, mosaic.TablesHash(0));
        var (standing, placed) = mosaic.Standing();
        Assert.Equal(plantedMasks, standing);
        Assert.Equal([.. objects, new MapObject(planted, 0)], placed);

        mosaic.Edit(1, 1, 1, 1, Column.AsSpan(6, 1), [], []);
        Assert.Equal(before, mosaic.TablesHash(0));
        var (after, kept) = mosaic.Standing();
        Assert.Equal(masks, after);
        Assert.Equal(objects, kept);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            mosaic.Edit(1, 1, 1, 1, Column.AsSpan(6, 1), [], [new MapObject(new MapPoint(500, 500), 0)])
        );
    }

    [Fact]
    public void Under_jpsw_an_edits_masks_block_their_tiles_whole()
    {
        // Decision 433: an edit's masks block its tiles for every kind, whatever their costs; none, they're open again.
        var open = new byte[15];
        Array.Fill(open, (byte)1);
        using var grid = new GridMap(5, 3, 1, open, 1, Ground, []);
        MapPoint from = new(500, 1_500),
            goal = new(4_500, 1_500);
        var (masks, _) = Stand(5, 3, new MapPoint(2_500, 500), new MapPoint(2_500, 1_500), new MapPoint(2_500, 2_500));
        var column = new byte[] { 1, 1, 1 };
        var columnMasks = new[] { masks[2], masks[7], masks[12] };

        grid.Edit(2, 0, 1, 3, column, columnMasks, []);
        Assert.False(grid.Reaches(0, from, goal));

        grid.Edit(2, 0, 1, 3, column, [], []);
        Assert.True(grid.Reaches(0, from, goal));
    }

    [Fact]
    public void A_view_reads_a_cut_tiles_leaves_and_portals_at_sub_tiles_centres()
    {
        // A map 70 tiles by 3 of cost 1, a trunk on each tile of the storage tiles' edge, columns 63 and 64: the
        // portals across that edge stand on sub-tiles, named at their centres; a cut tile's leaves are its 25.
        var trunks = new List<MapPoint>();
        for (var y = 0; y < 3; y++)
        {
            trunks.Add(new MapPoint(63_500, (y * 1_000) + 500));
            trunks.Add(new MapPoint(64_500, (y * 1_000) + 500));
        }
        var costs = new byte[70 * 3];
        costs.AsSpan().Fill(1);
        var (masks, objects) = Stand(70, 3, [.. trunks]);
        using var mosaic = new Mosaic(70, 3, 1, costs, 1, Ground, masks, objects);
        var pieces = new int[25];
        var regions = new byte[25];

        Assert.Equal(25, mosaic.LeafPieces(0, 63, 1, pieces, regions));
        Assert.Equal(Mosaic.NoPiece, pieces[12]); // the trunk's, the middle sub-tile
        Assert.Equal(0, regions[12]);
        for (var sub = 0; sub < pieces.Length; sub++)
            Assert.True(sub == 12 || pieces[sub] >= 0, $"Sub-tile {sub} has no piece.");
        Assert.Equal(1, mosaic.LeafPieces(0, 10, 1, pieces.AsSpan(0, 1), regions.AsSpan(0, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => mosaic.LeafPieces(0, 70, 0, pieces, regions));
        Assert.Throws<ArgumentOutOfRangeException>(() => mosaic.LeafPieces(0, 0, 0, pieces, regions.AsSpan(0, 1)));
        var portals = mosaic.Portals(0);
        Assert.NotEmpty(portals);
        Assert.Contains(portals, static portal => portal.From.X % 1_000 is not 500 || portal.To.X % 1_000 is not 500);
        Assert.All(
            portals,
            static portal => Assert.True(portal.From.X % 200 == 100 || portal.From.X % 1_000 == 500, $"{portal}")
        );
    }

#if LOUM_NAMES
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void A_dev_check_builds_an_edited_mosaic_anew_with_what_stands_on_it(int workers)
    {
        // Decision 430 with objects: the check builds anew from the costs, the masks and the objects the kernel holds
        // after each edit, a trunk planted, the terrain under the others changed, the trunk taken away.
        var (masks, objects) = Stand(5, 3, Trunks);
        var planted = new MapPoint(1_500, 1_500);
        var (plantedMasks, _) = Stand(5, 3, [.. Trunks, planted]);
        using var map = new Mosaic(5, 3, 1, Column, workers + 1, Ground, masks, objects);
        using var searches = new PathSearches(workers);
        var found = new List<MapEditMismatch>();
        searches.CheckEdits();

        searches.Edit(map, 1, 1, 1, 1, Column.AsSpan(6, 1), plantedMasks.AsSpan(6, 1), [new MapObject(planted, 0)]);
        searches.Deliver(new Tick(1));
        searches.Edit(map, 2, 1, 1, 1, [2], masks.AsSpan(7, 1), [.. objects]);
        searches.Deliver(new Tick(2));
        searches.Edit(map, 1, 1, 1, 1, Column.AsSpan(6, 1), [], []);
        searches.Deliver(new Tick(3));
        searches.TakeMismatches(found, wait: true);

        Assert.Empty(found);
        Assert.Equal((3L, 3L), (searches.Checked, searches.Edits));
    }

    [Fact]
    public void A_dev_check_builds_an_edited_mosaic_anew_for_kinds_with_a_radius()
    {
        // Decision 474: a kind's radius grows the tiles it can't cross and the map's edge too, so an edit of the costs
        // reaches the leaves and steps round what it changed: water dug and filled again beside the trunks, for kinds of
        // radius 0, a quarter tile, half a tile and more, every edit then what a fresh build gives.
        const int Width = 12,
            Height = 9;
        var costs = new byte[Width * Height * 4];
        Array.Fill(costs, (byte)1);
        var ground = new MapGround(SubTiles, [Trunk], [0, 250, 500, 700]);
        MapPoint[] trunks = [new(5_300, 4_500), new(5_700, 4_500), new(6_200, 3_100)];
        var (masks, objects) = Stand(Width, Height, trunks);
        using var map = new Mosaic(Width, Height, 4, costs, 1, ground, masks, objects);
        using var searches = new PathSearches(0);
        var found = new List<MapEditMismatch>();
        searches.CheckEdits();
        var tick = 0;
        foreach (var (x, y, cost) in new[] { (4, 4, 0), (6, 3, 0), (0, 0, 0), (4, 4, 2), (6, 3, 1), (0, 0, 1) })
        {
            var rectangle = new byte[4];
            Array.Fill(rectangle, (byte)cost);
            var tile = (y * Width) + x;
            searches.Edit(
                map,
                x,
                y,
                1,
                1,
                rectangle,
                masks.AsSpan(tile, 1),
                [.. objects.AsValueEnumerable().Where(o => o.At.X / 1_000 == x && o.At.Y / 1_000 == y)]
            );
            searches.Deliver(new Tick(++tick));
        }
        searches.TakeMismatches(found, wait: true);

        Assert.Empty(found);
        Assert.Equal((6L, 6L), (searches.Checked, searches.Edits));
    }
#endif

    // A system whose map stands as `MapGroundTests` places it.
    private sealed class Grounded(SystemSetup setup, Search search) : ISystem
    {
        public Map Map { get; } = Made(setup, search);

        private static Map Made(SystemSetup setup, Search search)
        {
            var (masks, objects) = Stand(5, 3, Trunks);
            return setup.Map(5, 3, 1, Column, Ground, masks, objects, search);
        }

        public void Run(in Tick tick) { }
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Mosaic2)]
    [InlineData(Search.Jpsw)]
    public void A_map_made_at_setup_with_a_ground_stands_as_its_search_has_it(Search search)
    {
        using var sim = TestSims.New();
        Grounded? made = null;
        sim.Add(setup => made = new Grounded(setup, search));

        var map = made!.Map; // !: the factory ran
        Assert.Equal((search, Ground), (map.Search, map.Ground));
        Assert.Equal(search != Search.Jpsw, map.Reaches(0, new MapPoint(500, 1_500), new MapPoint(4_500, 1_500)));
    }
}
