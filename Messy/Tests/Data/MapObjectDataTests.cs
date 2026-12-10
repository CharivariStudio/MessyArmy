using Loum.Authoring;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Game;

namespace Messy.Tests.Data;

/// <summary>
/// Map objects in the data and their footprints, in <c>footprints:</c> (decisions 437, 441, 444 and 445): what the
/// map's generator places, their shapes and the rows they block at a tile's centre at the map's sub-tiles, and what
/// <c>check</c> says of them.
/// </summary>
public sealed class MapObjectDataTests
{
    private static GameData Data => GameDataFileTests.Data;

    // The smallest data with a map and what its generator places, the lines a test changes each on its own.
    private const string Small = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 8, sub_tiles: 5 }
        terrains:
          types:
            grass: { cost: { walk: 1 } }
            dirt: { cost: { walk: 2 } }
            water: { cost: {} }
            rock: { cost: {} }
        map_objects:
          types:
            tree: { traits: {} }
            boulder: { traits: {} }
        footprints:
          types:
            tree: { shapes: [ [ [ [-150, 0], [0, -150], [150, 0], [0, 150] ] ] ], rows: [ ".....", ".....", "..x..", ".....", "....." ] }
            boulder: { shapes: [ [ [ [-250, -250], [250, -250], [250, 250], [-250, 250] ] ] ], from: [0, 0], rows: [ ".....", ".xxx.", ".xxx.", ".xxx.", "....." ] }
        families: { types: { folk: { traits: {} } } }
        factions: { types: { band: { is: folk, recruits: { walker: 1 }, traits: {} } } }
        units:
          traits: { placed: {} }   # it stands on the map (decision 508), as the data's units do
          types:
            walker: { is: band, traits: { mobile: { speed: 2.5 } } }
        """;

    private static DataLoad Load(string old, string written)
    {
        Assert.Contains(old, Small, StringComparison.Ordinal);
        return MovementTests.LoadText(Small.Replace(old, written, StringComparison.Ordinal));
    }

    private static Diagnostic Error(DataLoad load)
    {
        Assert.Null(load.Data);
        return Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Error);
    }

    private const string BoulderFootprint =
        """    boulder: { shapes: [ [ [ [-250, -250], [250, -250], [250, 250], [-250, 250] ] ] ], from: [0, 0], rows: [ ".....", ".xxx.", ".xxx.", ".xxx.", "....." ] }"""
        + "\n";

    [Fact]
    public void The_real_datas_tree_and_boulder_have_the_footprints_their_shapes_block()
    {
        var objects = MessyObjects.Of(Data);

        Assert.Equal(5, objects.SubTiles);
        Assert.Equal(
            new Footprint(new TileOffset(0, 0), TileMasks.Of(5, ".....", ".....", "..x..", ".....", ".....")),
            objects.Footprint(objects.Place(MapObjects.Tree))
        );
        Assert.Equal(
            new Footprint(new TileOffset(0, 0), TileMasks.Of(5, ".....", "..x..", ".xxx.", "..x..", ".....")),
            objects.Footprint(objects.Place(MapObjects.Boulder))
        );
        Assert.Null(objects.Footprint(objects.Place(MapObjects.BerryBush))); // blocks nothing
        Assert.Null(objects.Shapes(objects.Place(MapObjects.BerryBush)));
        Assert.Null(objects.Footprint(-1));
        Assert.Null(objects.Footprint(-1, new Position(500, 500)));
        Assert.Equal(-1, objects.Place("nothing"));
    }

    [Fact]
    public void An_editor_reads_the_real_datas_sub_tiles_as_the_map_does()
    {
        Assert.Equal(5, MapRules.SubTilesOf(Data));
    }

    [Fact]
    public void An_editor_knows_which_map_objects_the_generator_places()
    {
        Assert.True(MapRules.Placed(MapRules.Element(MapObjects.Tree)));
        Assert.True(MapRules.Placed(MapRules.Element(MapObjects.Boulder)));
        Assert.False(MapRules.Placed(MapRules.Element(MapObjects.BerryBush)));
        Assert.False(MapRules.Placed("tree"));
    }

    [Fact]
    public void The_small_data_loads_with_nothing_to_say()
    {
        var load = MovementTests.LoadText(Small);

        Assert.NotNull(load.Data);
        Assert.DoesNotContain(load.Diagnostics, static d => d.Severity is Severity.Error or Severity.Warning);
    }

    [Fact]
    public void A_footprint_without_from_starts_on_its_own_tile()
    {
        var objects = MessyObjects.Of(MovementTests.LoadText(Small).Data!); // !: it loads

        Assert.Equal(new TileOffset(0, 0), objects.Footprint(objects.Place("tree"))!.From); // !: the tree has one
    }

    [Fact]
    public void A_map_object_the_generator_places_lacking_is_an_error_at_the_first_by_key()
    {
        var error = Error(
            MovementTests.LoadText(
                Small
                    .Replace("    boulder: { traits: {} }", "    stone: { traits: {} }", StringComparison.Ordinal)
                    .Replace(BoulderFootprint, "", StringComparison.Ordinal)
            )
        );

        Assert.Equal(
            "The map's generator places `boulder` (decision 437), which `map_objects:` doesn't have: add `boulder`, and its footprint.",
            error.Message
        );
        Assert.Equal(13, error.Range.Line); // at the first map object by key, `stone`
    }

    [Fact]
    public void A_map_object_the_generator_places_without_a_footprint_is_an_error_at_it()
    {
        var error = Error(Load(BoulderFootprint, ""));

        Assert.Equal(
            "The map's generator places `boulder` (decision 437), which has no entry in `footprints:`: draw its collision shape and run Write footprints (decision 441).",
            error.Message
        );
        Assert.Equal(13, error.Range.Line); // at `boulder`
    }

    [Fact]
    public void A_footprint_naming_no_map_object_is_an_error_at_it()
    {
        var error = Error(
            Load(
                BoulderFootprint,
                BoulderFootprint
                    + "    moss: { shapes: [ [ [ [-250, -250], [250, -250], [250, 250], [-250, 250] ] ] ], rows: [ \".....\", \".xxx.\", \".xxx.\", \".xxx.\", \".....\" ] }\n"
            )
        );

        Assert.StartsWith("`moss` names no map object", error.Message, StringComparison.Ordinal);
        Assert.Equal(18, error.Range.Line);
    }

    [Fact]
    public void Shapes_blocking_nothing_at_a_tiles_centre_are_an_error()
    {
        var error = Error(
            Load(
                "[ [ [ [-250, -250], [250, -250], [250, 250], [-250, 250] ] ] ]",
                "[ [ [ [10, 10], [90, 10], [90, 90] ] ] ]"
            )
        );

        Assert.Equal(
            "`boulder`'s shapes block no sub-tile standing at a tile's centre, where they're measured: a map object that blocks nothing has none.",
            error.Message
        );
        Assert.Equal(17, error.Range.Line);
    }

    [Fact]
    public void Shapes_blocking_nothing_at_an_even_sub_tiles_say_the_centre_is_a_corner()
    {
        // At four the tree's trunk, a diamond 150 milli-tiles round its origin, misses every sub-tile's centre, 125 away
        // along both axes.
        var error = Error(
            MovementTests.LoadText(
                Small
                    .Replace("sub_tiles: 5", "sub_tiles: 4", StringComparison.Ordinal)
                    .Replace(
                        "rows: [ \".....\", \".xxx.\", \".xxx.\", \".xxx.\", \".....\" ]",
                        "rows: [ \"....\", \".xx.\", \".xx.\", \"....\" ]",
                        StringComparison.Ordinal
                    )
            )
        );

        Assert.Equal(
            "`tree`'s shapes block no sub-tile standing at a tile's centre, where they're measured: at 4 sub-tiles a tile, an even number, that centre is the corner of four, their centres half a sub-tile off it along both axes, so a small shape round its origin can miss them all, though placed off it it may block one. Draw it to cover a sub-tile's centre there; a map object that blocks nothing has none.",
            error.Message
        );
        Assert.Equal(16, error.Range.Line);
    }

    [Fact]
    public void Shapes_too_wide_are_an_error_at_them()
    {
        var error = Error(Load("[ [ [ [-150, 0]", "[ [ [ [-20000, 0]"));

        Assert.StartsWith("`tree`'s shapes span 15 tiles or more a side", error.Message, StringComparison.Ordinal);
        Assert.Equal(16, error.Range.Line);
    }

    [Fact]
    public void A_malformed_footprint_is_an_error_at_its_rows()
    {
        var error = Error(Load("\".....\", \".....\", \"..x..\", \".....\", \".....\" ]", "\".....\", \"....\" ]"));

        Assert.StartsWith(
            "`rows` has row 2 4 sub-tiles long where the first is 5",
            error.Message,
            StringComparison.Ordinal
        );
        Assert.Equal(16, error.Range.Line);
    }

    [Fact]
    public void Rows_that_arent_what_the_shapes_give_are_an_error_saying_what_they_give()
    {
        var error = Error(
            Load(
                "\".....\", \".....\", \"..x..\", \".....\", \".....\" ]",
                "\".....\", \".x...\", \".....\", \".....\", \".....\" ]"
            )
        );

        Assert.Equal(
            "`tree`'s rows aren't what its shapes block standing at a tile's centre at 5 sub-tiles a tile, `..... ..... ..x.. ..... .....`: run Write footprints again (decision 444).",
            error.Message
        );
        Assert.Equal(16, error.Range.Line);
    }

    [Fact]
    public void Rows_from_another_sub_tiles_are_an_error()
    {
        // The rows written at four, the map at five: the tool wasn't run again (decision 445).
        var error = Error(
            Load("\".....\", \".....\", \"..x..\", \".....\", \".....\" ]", "\"....\", \".x..\", \"....\", \"....\" ]")
        );

        Assert.StartsWith("`tree`'s rows aren't what its shapes block", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_from_that_isnt_what_the_shapes_give_is_an_error_naming_it()
    {
        // The trunk moved a tile along x: it blocks the centre of the tile after its own.
        var error = Error(
            Load(
                "[ [ [ [-150, 0], [0, -150], [150, 0], [0, 150] ] ] ]",
                "[ [ [ [850, 0], [1000, -150], [1150, 0], [1000, 150] ] ] ]"
            )
        );

        Assert.Contains(
            "at 5 sub-tiles a tile, `from: [1, 0]` and `..... ..... ..x.. ..... .....`",
            error.Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    [InlineData(7)]
    public void Sub_tiles_not_two_four_five_or_eight_are_an_error_naming_those(int n)
    {
        var load = Load("sub_tiles: 5", $"sub_tiles: {n}");

        Assert.Null(load.Data);
        var error = Assert.Single(
            load.Diagnostics,
            static d => d.Message.Contains("`map.sub_tiles`", StringComparison.Ordinal)
        );
        Assert.Equal(
            $"`map.sub_tiles` is {n}: a tile is cut into 2, 4, 5 or 8 sub-tiles a side (decision 445), so a sub-tile is a whole number of milli-tiles and a tile's mask fits 64 bits. Write one of those.",
            error.Message
        );
        Assert.Equal((3, 1), (error.Range.Line, error.Range.Column)); // at `map:`, its one-block section's check (#156)
    }

    [Theory]
    [InlineData("sub_tiles: 1")]
    [InlineData("sub_tiles: 9")]
    [InlineData("sub_tiles: 4.5")]
    public void Sub_tiles_out_of_their_bounds_are_an_error_at_them(string written)
    {
        var error = Assert.Single(Load("sub_tiles: 5", written).Diagnostics, static d => d.Severity == Severity.Error);

        Assert.Contains("`sub_tiles`", error.Message, StringComparison.Ordinal);
        Assert.Equal(3, error.Range.Line);
    }

    [Fact]
    public void A_map_without_sub_tiles_is_an_error()
    {
        var load = Load("map: { size: 8, sub_tiles: 5 }", "map: { size: 8 }");

        Assert.Null(load.Data);
        Assert.Contains(load.Diagnostics, static d => d.Message.Contains("`sub_tiles`", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    public void Rows_written_at_each_sub_tiles_load_and_the_map_masks_at_them(int n)
    {
        // The boulder's square at a tile's centre, its rows as the function gives them at `n`.
        var square = new Shapes([
            [
                [(-250, -250), (250, -250), (250, 250), (-250, 250)],
            ],
        ]);
        var rest = Loum.Values.Footprints.Of(n, square, Loum.Values.Footprints.TileCentre)!; // !: it blocks at every size
        var rows = string.Join(", ", rest.Masks.ToRows().AsValueEnumerable().Select(static r => $"\"{r}\"").ToArray());
        var text = Small
            .Replace("sub_tiles: 5", $"sub_tiles: {n}", StringComparison.Ordinal)
            .Replace(
                "rows: [ \".....\", \".xxx.\", \".xxx.\", \".xxx.\", \".....\" ]",
                $"rows: [ {rows} ]",
                StringComparison.Ordinal
            )
            .Replace(
                "tree: { shapes: [ [ [ [-150, 0], [0, -150], [150, 0], [0, 150] ] ] ], rows: [ \".....\", \".....\", \"..x..\", \".....\", \".....\" ] }",
                $"tree: {{ shapes: [ [ [ [-250, -250], [250, -250], [250, 250], [-250, 250] ] ] ], rows: [ {rows} ] }}",
                StringComparison.Ordinal
            );

        var load = MovementTests.LoadText(text);

        Assert.True(load.Data is not null, string.Join("\n", load.Diagnostics));
        var objects = MessyObjects.Of(load.Data);
        Assert.Equal(n, objects.SubTiles);
        Assert.Equal(rest, objects.Footprint(objects.Place("boulder")));
        Assert.Equal(
            rest.Masks[0, 0],
            objects.Footprint(objects.Place("boulder"), new Position(3_500, 2_500))!.Mask(3, 2)
        );
    }
}
