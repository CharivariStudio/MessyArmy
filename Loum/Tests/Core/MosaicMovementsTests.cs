using Loum.Core;
using Loum.Tests.Support;

namespace Loum.Tests.Core;

/// <summary>
/// The Mosaic's kinds of movement (decision 478, #228): a map made from each kind of movement's costs once, its route
/// kinds naming theirs, answers as one made from each route kind's; an edit hands each kind of movement's on once.
/// And the room a search writes a route into, the wrapper's (<c>mosaic.cpp</c>).
/// </summary>
public sealed class MosaicMovementsTests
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
        using var shared = new Mosaic(Wide.Width, Wide.Height, 2, byMovement, Kinds, 1, Bodies, [], []);
        using var own = new Mosaic(Wide.Width, Wide.Height, Kinds.Length, ByKind(byMovement), 1, Bodies, [], []);
        Assert.Equal((Kinds.Length, 2, Search.Mosaic), (shared.Kinds, shared.Movements, shared.Search));
        AnswersAlike(shared, own);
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

        AnswersAlike(shared, own);
        Assert.True(shared.Rebuilt(1).Tiles >= 4, $"{shared.Rebuilt(1).Tiles} storage tiles rebuilt.");
        Assert.Equal(own.StorageHashes(2), shared.StorageHashes(2));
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
    public void A_way_on_and_a_route_asked_with_any_room_answer_as_on_a_fresh_state_its_states_grown_to_the_route()
    {
        // The wrapper keeps room for 64 points a state, and for more searches the whole route first, to grow to what
        // the route needs and no more (mosaic.cpp): on states grown to a long route (a maze of lanes, a few hundred
        // turns), the answers are a fresh state's, room by room, and a route's points as many of the whole one's as the
        // room holds.
        const int Side = 100;
        var lanes = new byte[Side * Side];
        for (var tile = 0; tile < lanes.Length; tile++)
        {
            // Every odd row a wall but for one tile, at its right end and its left in turn: one lane winding down.
            int x = tile % Side,
                y = tile / Side;
            lanes[tile] = (byte)(y % 2 == 1 && x != ((y / 2) % 2 == 0 ? Side - 1 : 0) ? 0 : 1);
        }
        using var grown = new Mosaic(Side, Side, 1, lanes, 2);
        var (from, goal) = (new MapPoint(500, 500), new MapPoint(500, 98_500));
        var all = new MapPoint[5_000];
        var whole = grown.Route(0, from, goal, all, out var wholeCost);
        Assert.True(whole > 64, $"The route has {whole} turns: none past a state's room.");

        foreach (var room in new[] { 0, 1, 8, 64, 65, 200, 5_000 })
        {
            using var fresh = new Mosaic(Side, Side, 1, lanes);
            var mine = new MapPoint[room];
            var theirs = new MapPoint[room];
            var count = grown.WayOn(0, from, goal, mine);
            Assert.Equal(fresh.WayOn(0, from, goal, theirs), count);
            Assert.Equal(theirs[..count], mine[..count]);
            Assert.Equal((whole, wholeCost), (grown.Route(0, from, goal, mine, out var cost), cost));
            Assert.Equal(all[..Math.Min(whole, room)], mine[..Math.Min(whole, room)]);
        }
    }

    [Fact]
    public void An_edit_giving_route_kinds_of_one_kind_of_movement_two_costs_is_refused_and_changes_nothing()
    {
        using var shared = new Mosaic(Wide.Width, Wide.Height, 2, ByMovement(), Kinds, 1, Bodies, [], []);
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

        Assert.Throws<ArgumentException>(() => new Mosaic(2, 2, 3, costs, [0, 2], 1, MapGround.None, [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Mosaic(2, 2, 3, costs, [0, 1, 3], 1, MapGround.None, [], [])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Mosaic(2, 2, 3, costs, [0, -1, 2], 1, MapGround.None, [], [])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => new Mosaic(2, 2, 3, costs, [], 1, MapGround.None, [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Mosaic(2, 2, 3, costs.AsSpan(0, 8), [0, 1, 2], 1, MapGround.None, [], [])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Mosaic(2, 2, 1, costs.AsSpan(0, 4), new int[Map.MaxKinds + 1], 1, MapGround.None, [], [])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => new Mosaic(2, 2, 0, [], [0], 1, MapGround.None, [], []));
        using var made = new Mosaic(2, 2, 3, costs, [2, 0, 1, 1], 1, MapGround.None, [], []);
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
