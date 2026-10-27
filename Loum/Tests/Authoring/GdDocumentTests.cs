using Loum.Authoring;

namespace Loum.Tests.Authoring;

public class GdDocumentTests
{
    private static (GdDocument? Doc, Diagnostics Diagnostics) Parse(string text)
    {
        var diagnostics = new Diagnostics();
        return (GdDocument.Parse(text, diagnostics), diagnostics);
    }

    [Fact]
    public void A_syntax_error_is_reported_with_its_line()
    {
        var (doc, diagnostics) = Parse("sim:\n  ticks_per_second: [20\n");
        Assert.Null(doc);
        Assert.True(Assert.Single(diagnostics.Errors).Line > 0);
    }

    [Fact]
    public void A_duplicate_key_is_an_error()
    {
        var (doc, diagnostics) = Parse("units: {}\nunits: {}\n");
        Assert.Null(doc);
        Assert.Single(diagnostics.Errors);
    }

    [Fact]
    public void The_root_must_be_a_map_of_sections()
    {
        var (doc, diagnostics) = Parse("- units\n");
        Assert.Null(doc);
        Assert.Contains("root is a map of sections", Assert.Single(diagnostics.Errors).Message);
    }

    [Fact]
    public void Entries_are_keyed_by_id_and_skip_what_is_not_a_map()
    {
        var (doc, diagnostics) = Parse("units:\n  goblin: { name: Goblin }\n  note: not a map\n");
        Assert.False(diagnostics.HasErrors);
        var entry = Assert.Single(doc!.Entries("units"));
        Assert.Equal(("units", "goblin"), (entry.Section, entry.Id));
        Assert.Equal(2, Convert.ToInt32(entry.KeyNode.Start.Line));
    }
}
