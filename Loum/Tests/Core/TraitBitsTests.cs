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
}
