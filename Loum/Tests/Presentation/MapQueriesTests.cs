#if LOUM_NAMES
using Loum.Core;
using Loum.Presentation;
using Loum.Tests.Core;
#endif

namespace Loum.Tests.Presentation;

/// <summary>
/// The debug views' queries of the map and its walkers (decision 517, #381), Loum's own and dev-only: in a dev build's
/// catalogue and none in a release build's, and refused, saying what to implement, by a game whose systems don't walk
/// units on a map. What they answer on a map is Messy's tests' (<c>RouteTests</c>, <c>StructureTests</c>,
/// <c>MapQueryTests</c>).
/// </summary>
public sealed class MapQueriesTests
{
#if LOUM_NAMES
    private static readonly string[] Names =
    [
        "box_of",
        "chain_of",
        "costs_of",
        "pieces_of",
        "portals_of",
        "reach_of",
        "route_of",
    ];
#endif

    [Fact]
    public void Loums_catalogue_lists_the_map_queries_in_dev_builds_only()
    {
        var listed = Loum
            .LoumCommands.Catalogue.Queries.ToArray()
            .AsValueEnumerable()
            .Select(static query => query.Name)
            .Where(static name => name is not ("crew_of" or "entry_of" or "placed_of" or "tiles_of")) // Loum's in every build
            .ToArray();

#if LOUM_NAMES
        Assert.Equal(Names, listed);
#else
        Assert.Empty(listed);
#endif
    }

#if LOUM_NAMES
    [Fact]
    public void A_game_that_walks_no_unit_on_a_map_refuses_them_saying_what_to_implement()
    {
        using var session = new SimSession(new Sim(1, TestSims.Minimal, SimStart.Empty));

        var route = Assert.Throws<InvalidOperationException>(() => session.RouteOf(default));
        Assert.Contains("implement IRouteSource", route.Message, StringComparison.Ordinal);
        Func<object>[] mapped =
        [
            () => session.CostsOf(0),
            () => session.PiecesOf(0),
            () => session.PortalsOf(0),
            () => session.ChainOf(default),
            () => session.ReachOf(default),
            () => session.BoxOf(default),
        ];
        foreach (var ask in mapped)
        {
            var refused = Assert.Throws<InvalidOperationException>(ask);
            Assert.Contains("implement IMapSource", refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_structure_of_no_sub_tile_or_a_negative_size_is_refused()
    {
        var structure = new MapStructure();

        Assert.Throws<ArgumentOutOfRangeException>(() => structure.Read(4, 4, 0, default, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => structure.Read(-1, 4, 5, default, default));
    }

    [Theory]
    [InlineData(4, 0, -1)] // a whole tile past the last column
    [InlineData(0, 3, -1)] // past the last row
    [InlineData(1, 1, 25)] // a sub-tile past a tile's 5 by 5
    [InlineData(1, 1, -2)]
    public void A_structure_read_from_a_leaf_off_its_map_is_refused_and_keeps_what_it_held(int x, int y, int sub)
    {
        var structure = new MapStructure();
        structure.Read(2, 2, 5, Leaves([new MapLeaf(1, 1, -1, 0, 3)]), default);

        var refused = false;
        try
        {
            structure.Read(4, 3, 5, Leaves([new MapLeaf(0, 0, -1, 0, 1), new MapLeaf(x, y, sub, 0, 1)]), default);
        }
        catch (ArgumentOutOfRangeException)
        {
            refused = true;
        }

        Assert.True(refused);
        Assert.Equal((2, 2, 0, 3), (structure.Width, structure.Height, structure.Piece(1, 1), structure.Cost(1, 1)));
    }

    [Fact]
    public void A_structure_read_from_empty_answers_is_the_JPSW_search_s_grid()
    {
        var structure = new MapStructure();

        structure.Read(4, 3, 5, default, default);

        Assert.Equal((false, 4, 3, 0), (structure.Pieced, structure.Width, structure.Height, structure.PieceCount));
        Assert.Equal(-1, structure.Piece(0, 0));
    }

    // An answer of `leaves`, as the session gives one.
    private static QueryAnswer<MapLeaf> Leaves(MapLeaf[] leaves) => new(leaves, 0);
#endif
}
