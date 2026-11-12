using Loum.Authoring;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Game;

namespace Messy.Tests.Data;

/// <summary>
/// Map objects in the data and their <c>footprint</c> (decision 437): what the map's generator places, and what
/// <c>check</c> says of them.
/// </summary>
public sealed class MapObjectDataTests
{
    private static GameData Data => GameDataFileTests.Data;

    // The smallest data with a map and what its generator places, the lines a test changes each on its own.
    private const string Small = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 8 }
        terrains:
          types:
            grass: { cost: { walk: 1 } }
            dirt: { cost: { walk: 2 } }
            water: { cost: {} }
            rock: { cost: {} }
        map_objects:
          types:
            tree: { traits: { footprint: { from: [0, 0], rows: [ "....", ".x..", "....", "...." ] } } }
            boulder: { traits: { footprint: { from: [0, 0], rows: [ "....", ".xx.", ".xx.", "...." ] } } }
        families: { types: { folk: { traits: {} } } }
        factions: { types: { band: { is: folk, recruits: { walker: 1 }, traits: {} } } }
        units:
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

    [Fact]
    public void The_real_datas_tree_and_boulder_have_their_placeholder_footprints()
    {
        var objects = MessyObjects.Of(Data);

        Assert.Equal(
            new Footprint(new TileOffset(0, 0), TileMasks.Of("....", ".x..", "....", "....")),
            objects.Footprint(objects.Place(MapObjects.Tree))
        );
        Assert.Equal(
            new Footprint(new TileOffset(0, 0), TileMasks.Of("....", ".xx.", ".xx.", "....")),
            objects.Footprint(objects.Place(MapObjects.Boulder))
        );
        Assert.Null(objects.Footprint(objects.Place(MapObjects.BerryBush))); // blocks nothing
        Assert.Null(objects.Footprint(-1));
        Assert.Equal(-1, objects.Place("nothing"));
    }

    [Fact]
    public void The_small_data_loads_with_nothing_to_say()
    {
        var load = MovementTests.LoadText(Small);

        Assert.NotNull(load.Data);
        Assert.DoesNotContain(load.Diagnostics, static d => d.Severity is Severity.Error or Severity.Warning);
    }

    [Fact]
    public void A_map_object_the_generator_places_lacking_is_an_error_at_the_first_by_key()
    {
        var error = Error(Load("    boulder: { traits:", "    stone: { traits:"));

        Assert.Equal(
            "The map's generator places `boulder` (decision 437), which `map_objects:` doesn't have: add `boulder`, with a `footprint`.",
            error.Message
        );
        Assert.Equal(13, error.Range.Line); // at the first map object by key, `stone`
    }

    [Fact]
    public void A_map_object_the_generator_places_without_a_footprint_is_an_error()
    {
        var error = Error(
            Load(
                """boulder: { traits: { footprint: { from: [0, 0], rows: [ "....", ".xx.", ".xx.", "...." ] } } }""",
                "boulder: { traits: {} }"
            )
        );

        Assert.StartsWith(
            "The map's generator places `boulder` (decision 437), which has no `footprint`",
            error.Message
        );
    }

    [Fact]
    public void A_footprint_blocking_nothing_is_an_error()
    {
        var error = Error(Load("\".xx.\", \".xx.\", \"....\"", "\"....\", \"....\", \"....\""));

        Assert.Equal(
            "`boulder`'s `footprint` blocks no sub-tile: leave it out of a map object that blocks nothing.",
            error.Message
        );
        Assert.Equal(13, error.Range.Line);
    }

    [Fact]
    public void A_malformed_footprint_is_an_error_at_its_rows()
    {
        var error = Error(Load("\".x..\", \"....\", \"....\" ]", "\".x..\", \"....\" ]"));

        Assert.StartsWith("`rows` has 3 rows", error.Message, StringComparison.Ordinal);
        Assert.Equal(12, error.Range.Line);
    }

    [Fact]
    public void A_footprint_written_on_a_unit_is_new_there_and_left_out()
    {
        var load = Load(
            "walker: { is: band, traits: { mobile: { speed: 2.5 } } }",
            """walker: { is: band, traits: { mobile: { speed: 2.5 }, footprint: { from: [0, 0], rows: [ x..., ...., ...., .... ] } } }"""
        );

        // Read as new where it isn't allowed (decision 95): the unit has none, and the data still loads.
        var said = Assert.Single(
            load.Diagnostics,
            static d => d.Message.Contains("footprint", StringComparison.Ordinal)
        );
        Assert.Equal("`footprint` on `units` isn't implemented yet (it's on `map_objects`)", said.Message);
        Assert.Equal(Severity.New, said.Severity);
        Assert.NotNull(load.Data);
    }
}
