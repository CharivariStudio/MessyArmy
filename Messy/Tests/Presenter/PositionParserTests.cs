using System.Globalization;
using Loum.Presentation.Console;
using Messy.Game;
using Messy.Presenter;

namespace Messy.Tests.Presenter;

/// <summary>
/// A <see cref="Position"/> typed in the console (#227): <c>x,y</c> in tiles, a point for decimals whatever the
/// culture, read to the nearest milli-tile; anything else refused saying how to write one.
/// </summary>
public sealed class PositionParserTests
{
    private static readonly ConsoleContext Context = new CommandConsole().Context;

    [Theory]
    [InlineData("40,30.5", 40_000, 30_500)]
    [InlineData("0,0", 0, 0)]
    [InlineData("-1.5,2.0004", -1_500, 2_000)]
    [InlineData("3.0005,7", 3_001, 7_000)]
    public void A_point_in_tiles_is_read_to_the_nearest_milli_tile(string text, int x, int y)
    {
        Assert.True(new PositionParser().TryParse(text, Context, out var position, out var problem));
        Assert.Equal((new Position(x, y), null), (position, problem));
    }

    [Fact]
    public void A_decimal_point_is_a_point_whatever_the_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        try
        {
            Assert.True(new PositionParser().TryParse("1.5,2", Context, out var position, out _));
            Assert.Equal(new Position(1_500, 2_000), position);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Theory]
    [InlineData("40")]
    [InlineData(",3")]
    [InlineData("4,")]
    [InlineData("a,b")]
    [InlineData("1e3,2")]
    [InlineData("3000000,0")]
    [InlineData("100000000000000000000000000,0")]
    [InlineData("0,-79228162514264337593543950335")]
    public void Anything_else_is_refused_saying_how_a_point_is_written(string text)
    {
        Assert.False(new PositionParser().TryParse(text, Context, out _, out var problem));
        Assert.Equal($"'{text}' isn't a point in tiles, x,y (40,30.5)", problem);
    }

    [Fact]
    public void Its_type_is_named_tiles_x_y_in_a_hint() => Assert.Equal("tiles x,y", new PositionParser().TypeName);

    [Fact]
    public void It_completes_nothing()
    {
        var into = new List<string>();

        new PositionParser().Complete("", Context, into);

        Assert.Empty(into);
    }
}
