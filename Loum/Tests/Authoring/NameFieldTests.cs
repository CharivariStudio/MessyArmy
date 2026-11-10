using Loum.Authoring;
using Loum.Tests.Core;

namespace Loum.Tests.Authoring;

/// <summary>
/// A name the designer picks (decision 425's <c>moves: walk</c>): one unquoted word in snake_case, read as written,
/// what it names being the game's to check; and a game's check that warns.
/// </summary>
public sealed class NameFieldTests
{
    private const string Sim = "sim: { ticks_per_second: 20 }\n";

    private static DataLoad Load(string gaits) =>
        GameData.Load([("data.yaml", Sim + gaits)], LoumGame.Definition, Path.GetTempPath());

    [Fact]
    public void A_name_is_read_as_written_and_one_not_written_is_unset()
    {
        var data = TestSims.Load(
            Sim + "gaits: { types: { stroll: { moves: walk }, dash: { moves: run_fast, else: walk } } }\n"
        );

        var stroll = data.Entry(data.Find<GaitEntry>("stroll"));
        var dash = data.Entry(data.Find<GaitEntry>("dash"));
        Assert.Equal(("walk", null), (stroll.Moves, stroll.Else));
        Assert.Equal(("run_fast", "walk"), (dash.Moves, dash.Else));
    }

    [Theory]
    [InlineData("\"walk\"")] // a text, not a name
    [InlineData("Walk")]
    [InlineData("two words")]
    [InlineData("walk-fast")]
    [InlineData("2")]
    [InlineData("{ walk: 1 }")]
    [InlineData("[ walk ]")]
    public void A_name_that_isnt_one_word_in_snake_case_is_an_error_at_its_value(string written)
    {
        var load = Load($"gaits:\n  types:\n    stroll: {{ moves: walk, else: {written} }}\n");

        Assert.Null(load.Data);
        var error = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Error);
        Assert.Equal("`else` is a name, one word in snake_case.", error.Message);
        Assert.Equal((4, 34), (error.Range.Line, error.Range.Column));
    }

    [Fact]
    public void A_required_name_not_written_is_an_error()
    {
        var load = Load("gaits: { types: { stroll: { else: walk } } }\n");

        Assert.Null(load.Data);
        Assert.Contains(load.Diagnostics, static d => d.Message.Contains("`moves`", StringComparison.Ordinal));
    }

    [Fact]
    public void A_name_is_a_line_of_the_dump()
    {
        var data = TestSims.Load(Sim + "gaits: { types: { dash: { moves: run_fast, else: walk } } }\n");

        var dump = data.Dump();
        Assert.Contains("gaits.dash.moves: run_fast\n", dump, StringComparison.Ordinal);
        Assert.Contains("gaits.dash.else: walk\n", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void A_built_name_that_isnt_one_is_refused()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        var gaits = builder.Section<GaitEntry>(["stroll"]);

        var error = Assert.Throws<ArgumentException>(() =>
            builder.Entry(gaits[0], new GaitEntry { Moves = "Not A Name" })
        );

        Assert.StartsWith(
            "`gaits.stroll.moves`: `moves` holds `Not A Name`, which isn't a name: one word in snake_case.",
            error.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_games_check_warns_at_its_field_and_the_data_still_loads()
    {
        var load = Load("gaits:\n  types:\n    stroll: { moves: walk, else: walk }\n");

        Assert.NotNull(load.Data); // a warning: usable, a Release build's to refuse (decision 307)
        var warning = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Warning);
        Assert.Equal("`stroll` moves by `walk` either way.", warning.Message);
        Assert.Equal((4, 28), (warning.Range.Line, warning.Range.Column)); // at the field, `else`
        Assert.DoesNotContain(load.Diagnostics, static d => d.Severity == Severity.Error);
    }
}
