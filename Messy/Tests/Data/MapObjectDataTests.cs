using Loum.Authoring;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Game;

namespace Messy.Tests.Data;

/// <summary>
/// Map objects in the data and their footprints, in <c>footprints:</c> (decisions 437 and 441): what the map's generator places, and what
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
            tree: { traits: {} }
            boulder: { traits: {} }
        footprints:
          types:
            tree: { rows: [ "....", ".x..", "....", "...." ] }
            boulder: { from: [0, 0], rows: [ "....", ".xx.", ".xx.", "...." ] }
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

    private const string BoulderFootprint =
        """    boulder: { from: [0, 0], rows: [ "....", ".xx.", ".xx.", "...." ] }""" + "\n";

    [Fact]
    public void The_real_datas_tree_and_boulder_have_the_footprints_their_shapes_block()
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
            Load(BoulderFootprint, BoulderFootprint + "    moss: { rows: [ x..., ...., ...., .... ] }\n")
        );

        Assert.StartsWith("`moss` names no map object", error.Message, StringComparison.Ordinal);
        Assert.Equal(18, error.Range.Line);
    }

    [Fact]
    public void A_footprint_blocking_nothing_is_an_error()
    {
        var error = Error(Load("\".xx.\", \".xx.\", \"....\"", "\"....\", \"....\", \"....\""));

        Assert.Equal(
            "`boulder`'s footprint blocks no sub-tile: a map object that blocks nothing has none.",
            error.Message
        );
        Assert.Equal(17, error.Range.Line);
    }

    [Fact]
    public void A_malformed_footprint_is_an_error_at_its_rows()
    {
        var error = Error(Load("\".x..\", \"....\", \"....\" ]", "\".x..\", \"....\" ]"));

        Assert.StartsWith("`rows` has 3 rows", error.Message, StringComparison.Ordinal);
        Assert.Equal(16, error.Range.Line);
    }
}
