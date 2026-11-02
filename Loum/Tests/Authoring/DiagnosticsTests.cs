using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>Diagnostics: their order, "did you mean", and the developer's to-do list (decision 76).</summary>
public class DiagnosticsTests
{
    private static SourceRange At(string file, int line, int column = 1) => new(file, line, column, line, column + 1);

    [Fact]
    public void Diagnostics_come_by_file_then_line_then_column()
    {
        var diagnostics = new Diagnostics();
        diagnostics.Error(At("b.yaml", 1), "third");
        diagnostics.Error(At("a.yaml", 9), "second");
        diagnostics.Warning(At("a.yaml", 2, 5), "first");
        diagnostics.Error(At("b.yaml", 1), "fourth"); // same place: the order found

        Assert.Equal(
            ["first", "second", "third", "fourth"],
            diagnostics.Items.AsValueEnumerable().Select(d => d.Message).ToArray()
        );
    }

    [Theory]
    [InlineData("neds", "needs")]
    [InlineData("decy", "decay")]
    [InlineData("decya", "decay")] // two neighbours swapped: one edit
    [InlineData("unist", "units")]
    public void A_close_name_is_suggested(string typo, string expected)
    {
        Assert.Equal(expected, Suggestions.Closest(typo, ["needs", "decay", "units", "start"]));
    }

    [Theory]
    [InlineData("destructible")]
    [InlineData("sleep")]
    [InlineData("needs")] // the name itself is never its own hint
    public void A_name_far_from_every_known_one_gets_no_hint(string name)
    {
        Assert.Null(Suggestions.Closest(name, ["needs", "decay"]));
    }

    [Fact]
    public void Of_two_equally_close_names_the_first_in_ordinal_order_is_suggested()
    {
        Assert.Equal("bat", Suggestions.Closest("cat", ["hat", "bat"]));
    }

    [Fact]
    public void To_dos_are_grouped_by_subject_with_every_place()
    {
        var diagnostics = new Diagnostics();
        diagnostics.NotImplemented(At("units.yaml", 9), "mobile", "mobile", []);
        diagnostics.NotImplemented(At("units.yaml", 3), "destructible", "destructible", []);
        diagnostics.NotImplemented(At("buildings.yaml", 7), "destructible", "destructible", []);
        diagnostics.Warning(At("units.yaml", 1), "not a to-do");

        var groups = diagnostics.NewBySubject();

        Assert.Equal(["destructible", "mobile"], groups.AsValueEnumerable().Select(group => group.Subject).ToArray());
        Assert.Equal(
            ["buildings.yaml:7", "units.yaml:3"],
            groups[0].Places.AsValueEnumerable().Select(place => place.Place).ToArray()
        );
    }

    [Fact]
    public void To_dos_and_warnings_are_not_errors()
    {
        var diagnostics = new Diagnostics();
        diagnostics.NotImplemented(At("units.yaml", 3), "destructible", "destructible", []);
        diagnostics.Warning(At("units.yaml", 1), "a warning");
        Assert.False(diagnostics.HasErrors);

        diagnostics.Error(At("units.yaml", 2), "an error");
        Assert.True(diagnostics.HasErrors);
    }

    [Fact]
    public void A_diagnostic_prints_as_place_severity_and_message()
    {
        var diagnostics = new Diagnostics();
        diagnostics.NotImplemented(At("units.yaml", 12, 7), "neds", "neds", ["needs"]);

        Assert.Equal(
            "units.yaml:12:7: new: `neds` isn't implemented yet: did you mean `needs`?",
            diagnostics.Items[0].ToString()
        );
    }
}
