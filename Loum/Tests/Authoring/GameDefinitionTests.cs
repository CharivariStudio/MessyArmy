using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Tests.Authoring;

/// <summary>A game's definition (decision 111): its declarations and components, kept together.</summary>
public sealed class GameDefinitionTests
{
    [Fact]
    public void Combined_definitions_bring_every_declaration_and_register_each_part_in_order()
    {
        var registered = new List<string>();
        var first = new GameDefinition(LoumData.Shapes, _ => registered.Add("first"));
        var second = new GameDefinition(new DataShapes([], []), _ => registered.Add("second"));

        var both = GameDefinition.Combine(first, second);
        using var world = new World();
        both.RegisterComponents(world);

        Assert.Equal(["first", "second"], registered);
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

        Assert.StartsWith("The section `factions` is declared by both", error.Message);
    }
}
