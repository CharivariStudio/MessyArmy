using Loum.Core;
using Loum.Ecs;

namespace Loum.Tests.Core;

/// <summary>
/// The template's bits (decisions 209, 216 and 285): the traits, then one bit per entry, then one
/// per section with prefabs, carrying its own block's <c>while</c>s; the words sized for all of them.
/// </summary>
public sealed class TraitBitsTests
{
    [Fact]
    public void A_sections_bit_comes_after_every_entrys_and_the_template_holds_it()
    {
        using var world = new World();
        var bits = new TraitBits(world, traits: 50, entries: 13, whiles: 0, thresholds: 1, sections: 3);

        Assert.Equal(51, bits.EntryBit(0));
        Assert.Equal(64, bits.SectionBit(0));
        Assert.Equal(66, bits.SectionBit(2));
        Assert.Equal(3, bits.SectionCount);
        Assert.Equal(2, bits.Template.Words); // 67 bits
    }

    [Fact]
    public void A_negative_count_of_sections_is_refused()
    {
        using var world = new World();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TraitBits(world, traits: 1, entries: 1, whiles: 0, sections: -1)
        );
    }

    [Theory]
    [InlineData(0, null)] // no linked stat: no Started component
    [InlineData(1, 1)]
    [InlineData(64, 1)]
    [InlineData(65, 2)]
    public void Linked_stats_get_a_started_bit_each_and_none_without(int linked, int? words)
    {
        using var world = new World();
        var bits = new TraitBits(world, traits: 2, entries: 1, whiles: 1, linked: linked);

        Assert.Equal((linked, words), (bits.LinkedCount, bits.Started?.Words));
    }

    [Fact]
    public void A_negative_count_of_linked_stats_is_refused()
    {
        using var world = new World();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TraitBits(world, traits: 1, entries: 1, whiles: 0, linked: -1)
        );
    }

    [Fact]
    public void A_pass_refuses_the_bits_of_linked_stats_it_isnt_given()
    {
        using var world = new World();
        Loum.LoumComponents.Register(world);
        var bits = new TraitBits(world, traits: 1, entries: 1, whiles: 0, linked: 1);
        world.SealComponents();
        using var workers = new Workers(1);

        // Decision 305: never unmasked, never started, by mistake.
        Assert.Equal(
            "linked",
            Assert.Throws<ArgumentException>(() => new DecaySystem(world, [], workers, bits)).ParamName
        );
        Assert.Equal(
            "linked",
            Assert
                .Throws<ArgumentException>(() =>
                    new WhileService(
                        world,
                        [],
                        new WhileRegistry(),
                        [
                            [],
                        ],
                        new StatMarks(),
                        workers,
                        bits
                    )
                )
                .ParamName
        );
    }
}
