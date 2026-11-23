using Loum.Core;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Core;

/// <summary>
/// The Mosaic library behind a map (decision 478, #228): what is its own beside today's Mosaic, whose calls it answers
/// the same, to the bit (MosaicTests run under both). A map made from each kind of movement's costs once, its route
/// kinds naming theirs, answers as one made from each route kind's; an edit hands each kind of movement's on once.
/// </summary>
public sealed class Mosaic2Tests
{
    private static readonly PathMap Wide = PathMaps.Regions(150, 100, [0, 1, 1, 2, 3], rounds: 2, seed: 7, pairs: 300);

    // Three route kinds of two kinds of movement: a walker as a point and with a body, then a swimmer, as Messy orders
    // them (MessyTerrains); the walker crossing Wide's land, the swimmer its water at 2.
    private static readonly int[] Kinds = [0, 0, 1];
    private static readonly MapGround Bodies = new(5, [], [0, 400, 0]);

    // Each kind of movement's costs on Wide: the land's, then the water's.
    private static byte[] ByMovement()
    {
        var tiles = Wide.Costs.Length;
        var costs = new byte[2 * tiles];
        Wide.Costs.CopyTo(costs, 0);
        for (var tile = 0; tile < tiles; tile++)
            costs[tiles + tile] = (byte)(Wide.Costs[tile] == 0 ? 2 : 0);
        return costs;
    }

    // The same, each route kind's: its kind of movement's.
    private static byte[] ByKind(byte[] byMovement)
    {
        var tiles = Wide.Costs.Length;
        var costs = new byte[Kinds.Length * tiles];
        for (var kind = 0; kind < Kinds.Length; kind++)
            byMovement.AsSpan(Kinds[kind] * tiles, tiles).CopyTo(costs.AsSpan(kind * tiles, tiles));
        return costs;
    }

    private static void AnswersAlike(Map one, Map other)
    {
        for (var kind = 0; kind < Kinds.Length; kind++)
        {
            Assert.Equal(other.TablesHash(kind), one.TablesHash(kind));
            foreach (var (from, goal) in Wide.Pairs.AsSpan(0, 60))
            {
                var (a, b) = (one.Centre(from), one.Centre(goal));
                var mine = new MapPoint[PathSearches.MostTurns];
                var theirs = new MapPoint[PathSearches.MostTurns];
                var count = one.WayOn(kind, a, b, mine);
                Assert.Equal(other.WayOn(kind, a, b, theirs), count);
                Assert.Equal(theirs[..count], mine[..count]);
                Assert.Equal(other.Reaches(kind, a, b), one.Reaches(kind, a, b));
            }
        }
    }

    [Fact]
    public void Route_kinds_sharing_a_kind_of_movement_answer_as_each_made_with_its_own_costs_edited_or_not()
    {
        var byMovement = ByMovement();
        using var shared = new Mosaic2(Wide.Width, Wide.Height, 2, byMovement, Kinds, 1, Bodies, [], []);
        using var own = new Mosaic2(Wide.Width, Wide.Height, Kinds.Length, ByKind(byMovement), 1, Bodies, [], []);
        using var today = new Mosaic(Wide.Width, Wide.Height, Kinds.Length, ByKind(byMovement), 1, Bodies, [], []);
        Assert.Equal((Kinds.Length, 2, Search.Mosaic2), (shared.Kinds, shared.Movements, shared.Search));
        AnswersAlike(shared, own);
        AnswersAlike(shared, today);
        Assert.Equal(byMovement, shared.Costs());

        // An edit given each route kind's rectangle, as a game's walk gives it: its kinds of one kind of movement alike.
        var (left, top, width, height) = (60, 30, 9, 9); // across the corner four storage tiles meet at
        var patch = new byte[width * height * 2];
        var random = new Mt19937(5);
        for (var i = 0; i < patch.Length; i++)
            patch[i] = (byte)random.Below(4);
        var byKindPatch = new byte[width * height * Kinds.Length];
        for (var kind = 0; kind < Kinds.Length; kind++)
        {
            patch
                .AsSpan(Kinds[kind] * width * height, width * height)
                .CopyTo(byKindPatch.AsSpan(kind * width * height, width * height));
        }
        shared.Edit(left, top, width, height, byKindPatch);
        own.Edit(left, top, width, height, byKindPatch);
        today.Edit(left, top, width, height, byKindPatch);

        AnswersAlike(shared, own);
        AnswersAlike(shared, today);
        Assert.True(shared.Rebuilt(1).Tiles >= 4, $"{shared.Rebuilt(1).Tiles} storage tiles rebuilt.");
        Assert.Equal(today.StorageHashes(2), shared.StorageHashes(2));
        for (var movement = 0; movement < 2; movement++)
        {
            for (var y = 0; y < height; y++)
            {
                patch
                    .AsSpan(((movement * height) + y) * width, width)
                    .CopyTo(byMovement.AsSpan((movement * Wide.Costs.Length) + ((top + y) * Wide.Width) + left, width));
            }
        }
        Assert.Equal(byMovement, shared.Costs());
        using var fresh = shared.Fresh(shared.Costs(), [], []);
        AnswersAlike(shared, fresh);
    }

    [Fact]
    public void A_way_on_and_a_route_asked_with_any_room_answer_as_todays_kernels_its_states_grown_to_the_route()
    {
        // The wrapper keeps room for 64 points a state, and for more searches the whole route first, to grow to what
        // the route needs and no more (mosaic2.cpp): the answers are today's, room by room, a long route's among them
        // (a maze of lanes, a few hundred turns).
        const int Side = 100;
        var lanes = new byte[Side * Side];
        for (var tile = 0; tile < lanes.Length; tile++)
        {
            // Every odd row a wall but for one tile, at its right end and its left in turn: one lane winding down.
            int x = tile % Side,
                y = tile / Side;
            lanes[tile] = (byte)(y % 2 == 1 && x != ((y / 2) % 2 == 0 ? Side - 1 : 0) ? 0 : 1);
        }
        using var today = new Mosaic(Side, Side, 1, lanes, 2);
        using var library = new Mosaic2(Side, Side, 1, lanes, 2);
        var (from, goal) = (new MapPoint(500, 500), new MapPoint(500, 98_500));
        var longest = 0;

        foreach (var room in new[] { 0, 1, 8, 64, 65, 200, 5_000 })
        {
            var mine = new MapPoint[room];
            var theirs = new MapPoint[room];
            var count = library.WayOn(0, from, goal, mine);
            Assert.Equal(today.WayOn(0, from, goal, theirs), count);
            Assert.Equal(theirs[..count], mine[..count]);
            var whole = library.Route(0, from, goal, mine, out var cost);
            Assert.Equal((today.Route(0, from, goal, theirs, out var theirCost), theirCost), (whole, cost));
            Assert.Equal(theirs[..Math.Min(whole, room)], mine[..Math.Min(whole, room)]);
            longest = Math.Max(longest, whole);
        }
        Assert.True(longest > 64, $"The longest route has {longest} turns: none past a state's room.");
    }

    [Fact]
    public void An_edit_giving_route_kinds_of_one_kind_of_movement_two_costs_is_refused_and_changes_nothing()
    {
        using var shared = new Mosaic2(Wide.Width, Wide.Height, 2, ByMovement(), Kinds, 1, Bodies, [], []);
        var before = shared.TablesHash(1);
        var patch = new byte[2 * 2 * Kinds.Length];
        Array.Fill(patch, (byte)1);
        patch[4] = 2; // the walker with a body: one tile at another cost than the point's

        Assert.Throws<ArgumentException>(() => shared.Edit(10, 10, 2, 2, patch));
        Assert.Equal(before, shared.TablesHash(1));
        Assert.Equal((0, TimeSpan.Zero, TimeSpan.Zero), shared.Rebuilt(1));
    }

    [Fact]
    public void A_kind_of_movement_no_route_kind_moves_by_or_a_route_kind_of_none_is_refused()
    {
        var costs = new byte[2 * 2 * 3];
        Array.Fill(costs, (byte)1);

        Assert.Throws<ArgumentException>(() => new Mosaic2(2, 2, 3, costs, [0, 2], 1, MapGround.None, [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Mosaic2(2, 2, 3, costs, [0, 1, 3], 1, MapGround.None, [], [])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Mosaic2(2, 2, 3, costs, [0, -1, 2], 1, MapGround.None, [], [])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => new Mosaic2(2, 2, 3, costs, [], 1, MapGround.None, [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Mosaic2(2, 2, 3, costs.AsSpan(0, 8), [0, 1, 2], 1, MapGround.None, [], [])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Mosaic2(2, 2, 1, costs.AsSpan(0, 4), new int[Map.MaxKinds + 1], 1, MapGround.None, [], [])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => new Mosaic2(2, 2, 0, [], [0], 1, MapGround.None, [], []));
        using var made = new Mosaic2(2, 2, 3, costs, [2, 0, 1, 1], 1, MapGround.None, [], []);
        Assert.Equal((4, 3), (made.Kinds, made.Movements));
    }

    // A system that makes its map from each kind of movement's costs at setup, as Messy's walk does (#228).
    private sealed class Moved(SystemSetup setup, Search search, int movements, byte[] costs, int[] kinds) : ISystem
    {
        public Map Map { get; } = setup.Map(Wide.Width, Wide.Height, movements, costs, kinds, Bodies, [], [], search);

        public void Run(in Tick tick) { }
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Mosaic2)]
    [InlineData(Search.Jpsw)]
    public void A_systems_map_made_from_each_kind_of_movements_costs_answers_as_one_made_from_each_route_kinds(
        Search search
    )
    {
        var byMovement = ByMovement();
        using var sim = TestSims.New();
        Moved? moved = null;
        sim.Add(setup => moved = new Moved(setup, search, 2, byMovement, Kinds));
        var map = moved!.Map; // !: the factory ran
        using Map own =
            search == Search.Jpsw
                ? new GridMap(Wide.Width, Wide.Height, Kinds.Length, ByKind(byMovement), 1, Bodies, [])
                : new Mosaic(Wide.Width, Wide.Height, Kinds.Length, ByKind(byMovement), 1, Bodies, [], []);

        Assert.Equal((search, Kinds.Length), (map.Search, map.Kinds));
        AnswersAlike(map, own);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Mosaic2)]
    [InlineData(Search.Jpsw)]
    public void A_systems_map_refuses_a_kind_of_movement_no_route_kind_moves_by_and_one_of_none(Search search)
    {
        var costs = new byte[Wide.Costs.Length * 3];
        Exception Refused(int movements, byte[] given, int[] kinds)
        {
            using var sim = TestSims.New();
            return Assert.ThrowsAny<ArgumentException>(() =>
                sim.Add(setup => new Moved(setup, search, movements, given, kinds))
            );
        }

        Assert.IsType<ArgumentException>(Refused(3, costs, [0, 0, 1]));
        Assert.IsType<ArgumentOutOfRangeException>(Refused(3, costs, [0, 3, 1, 2]));
        Assert.IsType<ArgumentOutOfRangeException>(Refused(0, [], [0]));
        Assert.IsType<ArgumentOutOfRangeException>(Refused(1, new byte[Wide.Costs.Length], []));
        Assert.IsType<ArgumentOutOfRangeException>(Refused(3, new byte[7], [0, 1, 2]));
    }
}

/// <summary>The library's ABI, <c>loum_mosaic2.h</c>, called as C# never calls it (CppRules T1): null pointers, sizes that disagree, handles never made.</summary>
public sealed unsafe class Mosaic2RawTests
{
    // loum_mosaic2_new of a map nothing stands on, at five sub-tiles a side: one route kind a kind of movement, each a
    // point, as many as `kinds`.
    private static LoumStatus New(
        int width,
        int height,
        int movements,
        byte* costs,
        long length,
        int searches,
        ulong* mosaic
    )
    {
        var kinds = Math.Clamp(movements, 1, Native.Mosaic2MaxMovements);
        var each = stackalloc int[kinds];
        var radii = stackalloc int[kinds];
        for (var kind = 0; kind < kinds; kind++)
            (each[kind], radii[kind]) = (kind, 0);
        return RawNative.loum_mosaic2_new(
            width,
            height,
            movements,
            costs,
            length,
            kinds,
            each,
            radii,
            5,
            null,
            0,
            0,
            null,
            0,
            null,
            0,
            searches,
            mosaic
        );
    }

    // loum_mosaic2_new of a 3 by 2 map of one kind of movement and one route kind, with what's given standing on it.
    private static LoumStatus Standing(
        byte* costs,
        int subTiles,
        ulong* masks,
        long masksLength,
        int objectKinds,
        int* shapes,
        long shapesLength,
        int* objects,
        long objectsLength,
        int* radii,
        ulong* mosaic
    )
    {
        var kinds = stackalloc int[1] { 0 };
        return RawNative.loum_mosaic2_new(
            3,
            2,
            1,
            costs,
            6,
            1,
            kinds,
            radii,
            subTiles,
            masks,
            masksLength,
            objectKinds,
            shapes,
            shapesLength,
            objects,
            objectsLength,
            1,
            mosaic
        );
    }

    // loum_mosaic2_edit of a rectangle nothing stands on.
    private static LoumStatus Edit(ulong mosaic, int left, int top, int width, int height, byte* costs, long length) =>
        RawNative.loum_mosaic2_edit(mosaic, left, top, width, height, costs, length, null, 0, null, 0);

    [Fact]
    public void A_mosaic_refuses_null_pointers_sides_movements_kinds_searches_or_a_length_out_of_range()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[12] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };
        var side = Native.MosaicMaxSide + 1;
        var one = stackalloc int[1] { 0 };
        var past = stackalloc int[1] { 1 }; // a kind of movement the map hasn't
        var below = stackalloc int[1] { -1 };
        var many = stackalloc int[Native.MosaicMaxKinds + 1];
        var still = stackalloc int[Native.MosaicMaxKinds + 1];

        LoumStatus[] statuses =
        [
            New(3, 2, 1, null, 6, 1, &mosaic),
            New(3, 2, 1, costs, 6, 1, null),
            New(0, 2, 1, costs, 0, 1, &mosaic),
            New(3, 0, 1, costs, 0, 1, &mosaic),
            New(-3, -2, 1, costs, 6, 1, &mosaic),
            New(side, 1, 1, costs, side, 1, &mosaic),
            New(1, side, 1, costs, side, 1, &mosaic),
            New(3, 2, 0, costs, 0, 1, &mosaic),
            New(3, 2, -1, costs, 6, 1, &mosaic),
            New(1, 1, Native.Mosaic2MaxMovements + 1, costs, Native.Mosaic2MaxMovements + 1, 1, &mosaic),
            New(3, 2, 2, costs, 6, 1, &mosaic), // one kind of movement's worth for two
            New(3, 2, 1, costs, 7, 1, &mosaic),
            New(3, 2, 1, costs, -6, 1, &mosaic),
            New(3, 2, 1, costs, 6, 0, &mosaic), // made for no search
            New(3, 2, 1, costs, 6, Native.MosaicMaxSearches + 1, &mosaic),
            RawNative.loum_mosaic2_new(3, 2, 1, costs, 6, 0, one, still, 5, null, 0, 0, null, 0, null, 0, 1, &mosaic),
            RawNative.loum_mosaic2_new(3, 2, 1, costs, 6, 1, null, still, 5, null, 0, 0, null, 0, null, 0, 1, &mosaic),
            RawNative.loum_mosaic2_new(3, 2, 1, costs, 6, 1, one, null, 5, null, 0, 0, null, 0, null, 0, 1, &mosaic),
            RawNative.loum_mosaic2_new(3, 2, 1, costs, 6, 1, past, still, 5, null, 0, 0, null, 0, null, 0, 1, &mosaic),
            RawNative.loum_mosaic2_new(3, 2, 1, costs, 6, 1, below, still, 5, null, 0, 0, null, 0, null, 0, 1, &mosaic),
            RawNative.loum_mosaic2_new(
                1,
                1,
                1,
                costs,
                1,
                Native.MosaicMaxKinds + 1,
                many,
                still,
                5,
                null,
                0,
                0,
                null,
                0,
                null,
                0,
                1,
                &mosaic
            ),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal(0UL, mosaic);
        Assert.Equal(LoumStatus.Ok, New(3, 2, 2, costs, 12, 1, &mosaic));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_free(mosaic));
    }

    [Fact]
    public void A_mosaic_refuses_sub_tiles_masks_shapes_objects_and_radii_not_as_said()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        var masks = stackalloc ulong[6];
        var past = stackalloc ulong[6] { 1UL << 25, 0, 0, 0, 0, 0 }; // a bit past five by five
        // One kind of one shape of one ring: a triangle; one of two vertices; counts below 0 and past the stream.
        var shapes = stackalloc int[] { 1, 1, 3, 0, 0, 100, 0, 0, 100, 7 };
        var flat = stackalloc int[] { 1, 1, 2, 0, 0, 100, 0 };
        var noShapes = stackalloc int[] { -1 };
        var noRings = stackalloc int[] { 1, -1 };
        var noVertices = stackalloc int[] { 1, 1, -3 };
        var longRing = stackalloc int[] { 1, 1, 4, 0, 0, 100, 0, 0, 100 };
        var objects = stackalloc int[] { 500, 500, 0 };
        var offMap = stackalloc int[] { 3_000, 500, 0 };
        var noKind = stackalloc int[] { 500, 500, 1 };
        var radii = stackalloc int[] { 0 };
        var wide = stackalloc int[] { Native.MosaicMaxRadius + 1 };
        var below = stackalloc int[] { -1 };

        LoumStatus[] statuses =
        [
            Standing(costs, 3, null, 0, 0, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, past, 6, 0, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, masks, 5, 0, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 6, 0, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, masks, -1, 0, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, flat, 7, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 8, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 10, null, 0, radii, &mosaic), // a number past the shapes
            Standing(costs, 5, null, 0, 1, noShapes, 1, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, noRings, 2, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, noVertices, 3, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, longRing, 9, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 2, shapes, 9, null, 0, radii, &mosaic), // two kinds of one's shapes
            Standing(costs, 5, null, 0, 1, null, 9, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, -1, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 9, offMap, 3, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 9, noKind, 3, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 9, objects, 2, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 9, null, 3, radii, &mosaic),
            Standing(costs, 5, null, 0, 0, null, 0, null, 0, wide, &mosaic),
            Standing(costs, 5, null, 0, 0, null, 0, null, 0, below, &mosaic),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal(0UL, mosaic);
        Assert.Equal(LoumStatus.Ok, Standing(costs, 5, masks, 6, 1, shapes, 9, objects, 3, radii, &mosaic));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_free(mosaic));
    }

    [Fact]
    public void The_line_test_the_leaves_and_the_ground_refuse_null_pointers_kinds_tiles_and_rooms_not_as_said()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        Assert.Equal(LoumStatus.Ok, New(3, 2, 1, costs, 6, 1, &mosaic));
        var pieces = stackalloc int[1];
        var regions = stackalloc byte[1];
        var masks = stackalloc ulong[6];
        var objects = stackalloc int[3];
        int clear = -5,
            count = -5;

        LoumStatus[] statuses =
        [
            RawNative.loum_mosaic2_clear(mosaic, 0, 500, 500, 2_500, 1_500, null),
            RawNative.loum_mosaic2_clear(mosaic, 1, 500, 500, 2_500, 1_500, &clear),
            RawNative.loum_mosaic2_clear(mosaic, 0, -1, 500, 2_500, 1_500, &clear),
            RawNative.loum_mosaic2_clear(mosaic, 0, 500, 500, 2_500, 2_000, &clear),
            RawNative.loum_mosaic2_leaf_pieces(mosaic, 0, 0, 0, pieces, regions, 1, null),
            RawNative.loum_mosaic2_leaf_pieces(mosaic, 0, 0, 0, null, regions, 1, &count),
            RawNative.loum_mosaic2_leaf_pieces(mosaic, 0, 0, 0, pieces, null, 1, &count),
            RawNative.loum_mosaic2_leaf_pieces(mosaic, 0, 0, 0, pieces, regions, -1, &count),
            RawNative.loum_mosaic2_leaf_pieces(mosaic, 1, 0, 0, pieces, regions, 1, &count),
            RawNative.loum_mosaic2_leaf_pieces(mosaic, 0, 3, 0, pieces, regions, 1, &count),
            RawNative.loum_mosaic2_leaf_pieces(mosaic, 0, 0, -1, pieces, regions, 1, &count),
            RawNative.loum_mosaic2_masks(mosaic, null, 6),
            RawNative.loum_mosaic2_masks(mosaic, masks, 5),
            RawNative.loum_mosaic2_objects(mosaic, objects, 1, null),
            RawNative.loum_mosaic2_objects(mosaic, null, 1, &count),
            RawNative.loum_mosaic2_objects(mosaic, objects, -1, &count),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal((-5, -5), (clear, count)); // a refused call writes nothing
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_clear(mosaic, 0, 500, 500, 2_500, 1_500, &clear));
        Assert.Equal(1, clear);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_leaf_pieces(mosaic, 0, 2, 1, pieces, regions, 1, &count));
        Assert.Equal((1, (byte)1), (count, regions[0]));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_masks(mosaic, masks, 6));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_objects(mosaic, null, 0, &count));
        Assert.Equal(0, count);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_free(mosaic));
    }

    [Fact]
    public void A_search_refuses_null_pointers_a_negative_room_a_kind_it_hasnt_and_points_off_the_map()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        Assert.Equal(LoumStatus.Ok, New(3, 2, 1, costs, 6, 1, &mosaic));
        var turns = stackalloc int[8];
        int count = -5,
            reaches = -5,
            left = -5;
        long cost = -5;
        ulong hash = 5;

        LoumStatus[] statuses =
        [
            RawNative.loum_mosaic2_way_on(mosaic, 0, 500, 500, 2_500, 1_500, turns, 4, null),
            RawNative.loum_mosaic2_way_on(mosaic, 0, 500, 500, 2_500, 1_500, null, 4, &count),
            RawNative.loum_mosaic2_way_on(mosaic, 0, 500, 500, 2_500, 1_500, turns, -1, &count),
            RawNative.loum_mosaic2_way_on(mosaic, 1, 500, 500, 2_500, 1_500, turns, 4, &count),
            RawNative.loum_mosaic2_way_on(mosaic, -1, 500, 500, 2_500, 1_500, turns, 4, &count),
            RawNative.loum_mosaic2_way_on(mosaic, 0, -1, 500, 2_500, 1_500, turns, 4, &count),
            RawNative.loum_mosaic2_way_on(mosaic, 0, 500, 2_000, 2_500, 1_500, turns, 4, &count),
            RawNative.loum_mosaic2_way_on(mosaic, 0, 500, 500, 3_000, 1_500, turns, 4, &count),
            RawNative.loum_mosaic2_way_on(mosaic, 0, 500, 500, 2_500, -1, turns, 4, &count),
            RawNative.loum_mosaic2_route(mosaic, 0, 500, 500, 2_500, 1_500, turns, 4, null, &cost),
            RawNative.loum_mosaic2_route(mosaic, 0, 500, 500, 2_500, 1_500, turns, 4, &count, null),
            RawNative.loum_mosaic2_route(mosaic, 0, 500, 500, 2_500, 1_500, null, 4, &count, &cost),
            RawNative.loum_mosaic2_route(mosaic, 0, 500, 500, 2_500, 1_500, turns, -1, &count, &cost),
            RawNative.loum_mosaic2_route(mosaic, 1, 500, 500, 2_500, 1_500, turns, 4, &count, &cost),
            RawNative.loum_mosaic2_route(mosaic, 0, 3_000, 500, 2_500, 1_500, turns, 4, &count, &cost),
            RawNative.loum_mosaic2_route(mosaic, 0, 500, 500, 2_500, 2_000, turns, 4, &count, &cost),
            RawNative.loum_mosaic2_box(mosaic, 0, 500, 500, 2_500, 1_500, null, &count, &count, &count),
            RawNative.loum_mosaic2_box(mosaic, 0, 500, 500, 2_500, 1_500, &left, null, &count, &count),
            RawNative.loum_mosaic2_box(mosaic, 0, 500, 500, 2_500, 1_500, &left, &count, null, &count),
            RawNative.loum_mosaic2_box(mosaic, 0, 500, 500, 2_500, 1_500, &left, &count, &count, null),
            RawNative.loum_mosaic2_box(mosaic, 1, 500, 500, 2_500, 1_500, &left, &count, &count, &count),
            RawNative.loum_mosaic2_box(mosaic, 0, 500, 500, 2_500, 2_000, &left, &count, &count, &count),
            RawNative.loum_mosaic2_reaches(mosaic, 0, 500, 500, 2_500, 1_500, null),
            RawNative.loum_mosaic2_reaches(mosaic, 1, 500, 500, 2_500, 1_500, &reaches),
            RawNative.loum_mosaic2_reaches(mosaic, 0, -1, 500, 2_500, 1_500, &reaches),
            RawNative.loum_mosaic2_reaches(mosaic, 0, 500, 500, 2_500, 2_000, &reaches),
            RawNative.loum_mosaic2_tables_hash(mosaic, 0, null),
            RawNative.loum_mosaic2_tables_hash(mosaic, 1, &hash),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal((-5, -5, -5, -5L, 5UL), (count, reaches, left, cost, hash)); // a refused call writes nothing
        // No turns asked for: a null span is fine. The route's count and cost still come; the way on writes none.
        Assert.Equal(
            LoumStatus.Ok,
            RawNative.loum_mosaic2_route(mosaic, 0, 500, 500, 2_500, 1_500, null, 0, &count, &cost)
        );
        Assert.Equal((2, (4 * 707) + 2_000L), (count, cost));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_way_on(mosaic, 0, 500, 500, 2_500, 1_500, null, 0, &count));
        Assert.Equal(0, count);
        // More room than a state keeps (64 points): it grows, and the route is the same.
        var room = new int[2 * 200];
        fixed (int* points = room)
        {
            Assert.Equal(
                LoumStatus.Ok,
                RawNative.loum_mosaic2_route(mosaic, 0, 500, 500, 2_500, 1_500, points, 200, &count, &cost)
            );
        }
        Assert.Equal((2, 1_500, 500, 2_500, 1_500), (count, room[0], room[1], room[2], room[3]));
        // The route found in the box round the goal (decision 447): the whole map, clipped to it.
        int top = -5,
            right = -5,
            bottom = -5;
        Assert.Equal(
            LoumStatus.Ok,
            RawNative.loum_mosaic2_box(mosaic, 0, 500, 500, 2_500, 1_500, &left, &top, &right, &bottom)
        );
        Assert.Equal((0, 0, 2, 1), (left, top, right, bottom));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_free(mosaic));
    }

    [Fact]
    public void A_view_refuses_null_pointers_a_kind_it_hasnt_and_a_room_that_isnt_the_maps()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 2, 2, 2 };
        Assert.Equal(LoumStatus.Ok, New(3, 2, 1, costs, 6, 1, &mosaic));
        var pieces = stackalloc int[6];
        var regions = stackalloc byte[6];
        var leaves = stackalloc long[2];
        var count = -5;

        LoumStatus[] statuses =
        [
            RawNative.loum_mosaic2_pieces(mosaic, 0, null, regions, 6),
            RawNative.loum_mosaic2_pieces(mosaic, 0, pieces, null, 6),
            RawNative.loum_mosaic2_pieces(mosaic, 0, pieces, regions, 5),
            RawNative.loum_mosaic2_pieces(mosaic, 0, pieces, regions, 7),
            RawNative.loum_mosaic2_pieces(mosaic, 1, pieces, regions, 6),
            RawNative.loum_mosaic2_portals(mosaic, 0, leaves, 1, null),
            RawNative.loum_mosaic2_portals(mosaic, 0, null, 1, &count),
            RawNative.loum_mosaic2_portals(mosaic, 0, leaves, -1, &count),
            RawNative.loum_mosaic2_portals(mosaic, -1, leaves, 1, &count),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal(-5, count);
        // No room asked for: the count still comes. With room for one, the one portal: a leaf is its tile's place
        // times 64 (loum_mosaic.h), the step from (1, 0) down to (1, 1), the middle of the border.
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_portals(mosaic, 0, null, 0, &count));
        Assert.Equal(1, count);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_portals(mosaic, 0, leaves, 1, &count));
        Assert.Equal((1 * 64L, 4 * 64L), (leaves[0], leaves[1]));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_pieces(mosaic, 0, pieces, regions, 6));
        Assert.Equal((0, 1, (byte)1, (byte)2), (pieces[0], pieces[5], regions[0], regions[5]));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_free(mosaic));
    }

    [Fact]
    public void An_edit_and_what_reads_it_refuse_null_pointers_masks_objects_a_rectangle_off_the_map_and_a_wrong_length()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        Assert.Equal(LoumStatus.Ok, New(3, 2, 1, costs, 6, 1, &mosaic));
        var past = stackalloc ulong[6] { 1UL << 25, 0, 0, 0, 0, 0 }; // a bit past five by five
        var objects = stackalloc int[] { 500, 500, 0 }; // of a kind the mosaic hasn't
        var read = stackalloc byte[6];
        var hashes = stackalloc ulong[1];
        int count = -5,
            tiles = -5;
        long took = -5;
        ulong before = 0,
            after = 0;
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_tables_hash(mosaic, 0, &before));

        LoumStatus[] statuses =
        [
            Edit(mosaic, 0, 0, 3, 2, null, 6),
            RawNative.loum_mosaic2_edit(mosaic, 0, 0, 3, 2, costs, 6, past, 6, null, 0),
            RawNative.loum_mosaic2_edit(mosaic, 0, 0, 3, 2, costs, 6, null, 6, null, 0),
            RawNative.loum_mosaic2_edit(mosaic, 0, 0, 3, 2, costs, 6, past, 5, null, 0),
            RawNative.loum_mosaic2_edit(mosaic, 0, 0, 3, 2, costs, 6, null, 0, objects, 3),
            RawNative.loum_mosaic2_edit(mosaic, 0, 0, 3, 2, costs, 6, null, 0, objects, 2),
            RawNative.loum_mosaic2_edit(mosaic, 0, 0, 3, 2, costs, 6, null, 0, null, 3),
            Edit(mosaic, -1, 0, 3, 2, costs, 6),
            Edit(mosaic, 0, -1, 3, 2, costs, 6),
            Edit(mosaic, 0, 0, 0, 2, costs, 0),
            Edit(mosaic, 0, 0, 3, 0, costs, 0),
            Edit(mosaic, 1, 0, 3, 2, costs, 6), // a column past the map's last
            Edit(mosaic, 0, 1, 3, 2, costs, 6),
            Edit(mosaic, int.MaxValue, 0, int.MaxValue, 1, costs, int.MaxValue),
            Edit(mosaic, 0, 0, 3, 2, costs, 5),
            Edit(mosaic, 0, 0, 3, 2, costs, -6),
            RawNative.loum_mosaic2_rebuilt(mosaic, 1, &tiles, &took, &took),
            RawNative.loum_mosaic2_rebuilt(mosaic, -1, &tiles, &took, &took),
            RawNative.loum_mosaic2_rebuilt(mosaic, 0, null, &took, &took),
            RawNative.loum_mosaic2_rebuilt(mosaic, 0, &tiles, null, &took),
            RawNative.loum_mosaic2_rebuilt(mosaic, 0, &tiles, &took, null),
            RawNative.loum_mosaic2_storage_hashes(mosaic, 1, hashes, 1, &count),
            RawNative.loum_mosaic2_storage_hashes(mosaic, 0, null, 1, &count),
            RawNative.loum_mosaic2_storage_hashes(mosaic, 0, hashes, -1, &count),
            RawNative.loum_mosaic2_storage_hashes(mosaic, 0, hashes, 1, null),
            RawNative.loum_mosaic2_costs(mosaic, 1, read, 6), // a kind of movement the map hasn't
            RawNative.loum_mosaic2_costs(mosaic, -1, read, 6),
            RawNative.loum_mosaic2_costs(mosaic, 0, null, 6),
            RawNative.loum_mosaic2_costs(mosaic, 0, read, 5),
            RawNative.loum_mosaic2_costs(mosaic, 0, read, 7),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal((-5, -5, -5L), (count, tiles, took));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_tables_hash(mosaic, 0, &after));
        Assert.Equal(before, after); // a refused edit changes nothing
        // And answered: an edit of the whole map, its costs read back, its one storage tile's hash.
        costs[4] = 0;
        Assert.Equal(LoumStatus.Ok, Edit(mosaic, 0, 0, 3, 2, costs, 6));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_rebuilt(mosaic, 0, &tiles, &took, &took));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_costs(mosaic, 0, read, 6));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_storage_hashes(mosaic, 0, null, 0, &count));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_storage_hashes(mosaic, 0, hashes, 1, &count));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_tables_hash(mosaic, 0, &after));
        Assert.Equal((1, 1, (byte)0, (byte)1), (tiles, count, read[4], read[5]));
        Assert.NotEqual(before, after);
        Assert.NotEqual(0UL, hashes[0]);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_free(mosaic));
    }

    [Fact]
    public void Objects_read_back_as_many_as_the_room_holds_and_a_count_of_all()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        var shapes = stackalloc int[] { 1, 1, 3, 0, 0, 100, 0, 0, 100 };
        var objects = stackalloc int[] { 500, 500, 0, 2_500, 1_500, 0 };
        var radii = stackalloc int[] { 0 };
        Assert.Equal(LoumStatus.Ok, Standing(costs, 5, null, 0, 1, shapes, 9, objects, 6, radii, &mosaic));
        var read = stackalloc int[3];
        var count = -5;

        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_objects(mosaic, read, 1, &count));

        Assert.Equal((2, 500, 500, 0), (count, read[0], read[1], read[2]));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_free(mosaic));
    }

    [Fact]
    public void A_handle_never_made_or_freed_is_no_mosaic()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[1] { 1 };
        Assert.Equal(LoumStatus.Ok, New(1, 1, 1, costs, 1, 1, &mosaic));
        Assert.NotEqual(0UL, mosaic);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_free(mosaic));
        int count;
        long cost;
        ulong hash;

        foreach (var handle in new[] { mosaic, 0UL, ulong.MaxValue })
        {
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_free(handle));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_way_on(handle, 0, 0, 0, 0, 0, null, 0, &count));
            Assert.Equal(
                LoumStatus.BadMosaic,
                RawNative.loum_mosaic2_route(handle, 0, 0, 0, 0, 0, null, 0, &count, &cost)
            );
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_reaches(handle, 0, 0, 0, 0, 0, &count));
            Assert.Equal(
                LoumStatus.BadMosaic,
                RawNative.loum_mosaic2_box(handle, 0, 0, 0, 0, 0, &count, &count, &count, &count)
            );
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_tables_hash(handle, 0, &hash));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_pieces(handle, 0, null, null, 0));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_portals(handle, 0, null, 0, &count));
            Assert.Equal(LoumStatus.BadMosaic, Edit(handle, 0, 0, 1, 1, costs, 1));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_rebuilt(handle, 0, &count, &cost, &cost));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_storage_hashes(handle, 0, &hash, 1, &count));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_costs(handle, 0, costs, 1));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_clear(handle, 0, 0, 0, 0, 0, &count));
            Assert.Equal(
                LoumStatus.BadMosaic,
                RawNative.loum_mosaic2_leaf_pieces(handle, 0, 0, 0, null, null, 0, &count)
            );
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_masks(handle, &hash, 1));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_objects(handle, null, 0, &count));
            // A mosaic that isn't one is said before its arguments are looked at.
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic2_way_on(handle, 0, 0, 0, 0, 0, null, 0, null));
        }
    }

    [Fact]
    public void A_new_mosaics_handle_is_never_one_used_before()
    {
        var costs = stackalloc byte[1] { 1 };
        var handles = new HashSet<ulong>();
        for (var i = 0; i < 50; i++)
        {
            ulong mosaic = 0;
            Assert.Equal(LoumStatus.Ok, New(1, 1, 1, costs, 1, 1, &mosaic));
            Assert.True(handles.Add(mosaic));
            Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic2_free(mosaic));
        }
    }
}
