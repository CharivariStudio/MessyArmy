using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Tests.Authoring;

/// <summary>A game's definition (decision 111): its declarations and components, kept together.</summary>
public sealed class GameDefinitionTests
{
    [Fact]
    public void Combined_definitions_bring_every_declaration_and_register_and_describe_each_part_in_order()
    {
        var registered = new List<string>();
        var described = new List<string>();
        var first = new GameDefinition(
            LoumData.Shapes,
            _ => registered.Add("first"),
            describeComponents: _ => described.Add("first")
        );
        var second = new GameDefinition(
            new DataShapes([], []),
            _ => registered.Add("second"),
            describeComponents: _ => described.Add("second")
        );

        var both = GameDefinition.Combine(first, second);
        using var world = new World();
        both.RegisterComponents(world);
        both.DescribeComponents(world); // decision 360: each part's own, for the Explorer

        Assert.Equal(["first", "second"], registered);
        Assert.Equal(["first", "second"], described);
        Assert.Equal(
            LoumData.Shapes.Sections.AsValueEnumerable().Select(s => s.Key).ToArray(),
            both.Shapes.Sections.AsValueEnumerable().Select(s => s.Key).ToArray()
        );
    }

    [Fact]
    public void Two_parts_declaring_the_same_key_are_refused()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            GameDefinition.Combine(LoumGame.Definition, LoumGame.Definition)
        );

        Assert.StartsWith("The section `critters` is declared by both", error.Message);
    }

    // A section declared by hand, past the generator's LOUM1205.
    private struct LineEntry : ISectionData<LineEntry>
    {
        public static SectionShape<LineEntry> Shape { get; } = new("line_entries", single: false, []);
    }

    [Theory]
    [InlineData("needs")] // a keyed trait's
    [InlineData("on_poke")] // an event's, as its hook writes it
    public void A_section_taking_a_line_another_kind_has_is_refused(string key)
    {
        var section = new DataShapes([new SectionShape<LineEntry>(key, single: false, [])], []);

        var error = Assert.Throws<ArgumentException>(() => DataShapes.Combine(LoumGame.Definition.Shapes, section));

        Assert.Contains($"`{key}` is declared by both", error.Message);
        Assert.Contains("one line for a key (decision 399)", error.Message);
    }

    [Fact]
    public void A_one_block_section_may_share_a_key_with_a_keyed_trait()
    {
        var section = new DataShapes([new SectionShape<LineEntry>("needs", single: true, [])], []);

        var both = DataShapes.Combine(LoumGame.Definition.Shapes, section);

        Assert.Contains(both.Sections, static s => s.Key == "needs");
    }

    [Fact]
    public void A_section_may_share_a_key_with_a_trait_that_has_no_keys()
    {
        var section = new DataShapes([new SectionShape<LineEntry>("mobile", single: false, [])], []);

        var both = DataShapes.Combine(LoumGame.Definition.Shapes, section);

        Assert.Contains(both.Sections, static s => s.Key == "mobile");
    }
}
