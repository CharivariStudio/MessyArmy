using Messy.Content;

namespace Messy.Tests.Data;

/// <summary>
/// Our content as the build bakes it into Messy.Content (decisions 115, 118 and 119): the same
/// data the YAML loads, line for line of the canonical dump.
/// </summary>
public sealed class BakedContentTests
{
    [Fact]
    public void The_baked_content_is_the_YAML_content()
    {
        Assert.Equal(GameDataFileTests.Data.Dump(), BakedContent.Data.Dump());
    }
}
