using Loum.Authoring;
using Loum.Tests.Core;
using Loum.Values;

namespace Loum.Tests.Authoring;

/// <summary>
/// A footprint's three fields (decisions 437 and 444): a tile from another, <c>[x, y]</c>, rows of sub-tiles, and
/// shapes, rings of <c>[x, y]</c> milli-tiles, each read as written, refused at its value when it isn't one, a line of
/// the dump, and baked as written.
/// </summary>
public sealed class TileFieldTests
{
    private const string Sim = "sim: { ticks_per_second: 20 }\n";

    private static DataLoad Load(string plots) =>
        GameData.Load([("data.yaml", Sim + plots)], LoumGame.Definition, Path.GetTempPath());

    // The one error `bed`'s plot written with `fields` gives.
    private static Diagnostic Error(string fields)
    {
        var load = Load($"plots:\n  types:\n    bed: {{ {fields} }}\n");

        Assert.Null(load.Data);
        return Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Error);
    }

    [Fact]
    public void A_tile_and_rows_are_read_as_written_and_ones_not_written_are_unset()
    {
        var data = TestSims.Load(
            Sim
                + """
                plots:
                  types:
                    bed: { from: [-1, 2], rows: [ "....", ".x..", "....", "...x" ] }
                    yard: { from: [0, 0], rows: [ x..., ...., ...., .... ], shift: [16, -16], spare: [ "........", "........", "........", ".......x" ], outline: [ [ [ [-1, -2], [3, -4], [0, 5] ], [] ], [] ] }
                """
        );

        var bed = data.Entry(data.Find<PlotEntry>("bed"));
        var yard = data.Entry(data.Find<PlotEntry>("yard"));
        Assert.Equal(new TileOffset(-1, 2), bed.From);
        Assert.Equal(TileRows.Of("....", ".x..", "....", "...x"), bed.Rows);
        Assert.Equal((null, null, null), (bed.Shift, bed.Spare, bed.Outline));
        Assert.Equal(TileRows.Of("x...", "....", "....", "...."), yard.Rows);
        Assert.Equal(new TileOffset(16, -16), yard.Shift);
        Assert.Equal(TileRows.Of("........", "........", "........", ".......x"), yard.Spare);
        Assert.Equal(
            new Shapes([
                [
                    [(-1, -2), (3, -4), (0, 5)],
                    [],
                ],
                [],
            ]),
            yard.Outline
        );
    }

    [Theory]
    [InlineData("0")]
    [InlineData("[0]")]
    [InlineData("[0, 0, 0]")]
    [InlineData("{ x: 0, y: 0 }")]
    public void A_tile_that_isnt_two_numbers_is_an_error_at_its_value(string written)
    {
        var error = Error($"from: {written}, rows: [ x..., ...., ...., .... ]");

        Assert.Equal("`from` is a tile, `[x, y]` in whole tiles: `[0, 0]`, `[-1, 2]`.", error.Message);
        Assert.Equal((4, 18), (error.Range.Line, error.Range.Column));
    }

    [Theory]
    [InlineData("[17, 0]")]
    [InlineData("[0, -17]")]
    [InlineData("[a, 0]")]
    public void A_tile_too_far_or_not_a_number_is_an_error(string written)
    {
        var error = Error($"from: {written}, rows: [ x..., ...., ...., .... ]");

        Assert.Contains("`from`", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("x...", "`rows` is a list of rows of sub-tiles")]
    [InlineData("{ a: x... }", "`rows` is a list of rows of sub-tiles")]
    [InlineData("[ x..., [ .... ], ...., .... ]", "`rows`'s rows are text")]
    [InlineData("[ x..., ~, ...., .... ]", "`rows`'s rows are text")]
    [InlineData("[]", "`rows` has no sub-tile")]
    [InlineData("[ x.., ...., ..., ... ]", "`rows` has row 2 4 sub-tiles long where the first is 3")]
    [InlineData("[ x..., ...., ...., ...o ]", "`rows` has `o` in row 4")]
    public void Rows_that_arent_a_blocks_are_an_error_saying_why(string written, string message)
    {
        var error = Error($"from: [0, 0], rows: {written}");

        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("3")]
    [InlineData("[ 3 ]")]
    [InlineData("[ [ 3 ] ]")]
    [InlineData("[ [ [ 3 ] ] ]")]
    [InlineData("[ [ [ [ 1, 2, 3 ] ] ] ]")]
    public void Shapes_that_arent_lists_of_rings_of_vertices_are_an_error_at_what_isnt(string written)
    {
        var error = Error($"from: [0, 0], rows: [ x ], outline: {written}");

        Assert.StartsWith(
            "`outline` is a list of shapes, each a list of rings",
            error.Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("[ [ [ [ 1000001, 0 ] ] ] ]")]
    [InlineData("[ [ [ [ 0, a ] ] ] ]")]
    [InlineData("[ [ [ [ 0.5, 0 ] ] ] ]")]
    public void A_vertex_too_far_or_not_a_whole_number_is_an_error(string written)
    {
        var error = Error($"from: [0, 0], rows: [ x ], outline: {written}");

        Assert.Contains("`outline`", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Required_fields_not_written_are_errors()
    {
        var load = Load("plots: { types: { bed: { shift: [0, 0] } } }\n");

        Assert.Null(load.Data);
        Assert.Contains(load.Diagnostics, static d => d.Message.Contains("`from`", StringComparison.Ordinal));
        Assert.Contains(load.Diagnostics, static d => d.Message.Contains("`rows`", StringComparison.Ordinal));
    }

    [Fact]
    public void A_tile_and_rows_are_lines_of_the_dump()
    {
        var data = TestSims.Load(
            Sim
                + "plots: { types: { bed: { from: [-1, 2], rows: [ x..., ...., ...., ...x ], outline: [ [ [ [0, 0], [10, -20], [5, 7] ] ], [] ] } } }\n"
        );

        var dump = data.Dump();
        Assert.Contains("plots.bed.from: [-1, 2]\n", dump, StringComparison.Ordinal);
        Assert.Contains("plots.bed.rows: x... .... .... ...x\n", dump, StringComparison.Ordinal);
        Assert.Contains("plots.bed.outline: [[[[0, 0], [10, -20], [5, 7]]], []]\n", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void A_built_tile_too_far_is_refused()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        var plots = builder.Section<PlotEntry>(["bed"]);

        var error = Assert.Throws<ArgumentException>(() =>
            builder.Entry(plots[0], new PlotEntry { From = new TileOffset(0, 17), Rows = TileRows.Of("x") })
        );

        Assert.StartsWith(
            "`plots.bed.from`: `from` holds [0, 17]: each is between -16 and 16.",
            error.Message,
            StringComparison.Ordinal
        );
    }
}
