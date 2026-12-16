using System.Globalization;
using Loum.Presentation;
using Loum.Presentation.Console;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// A <see cref="Position"/> typed in the console (#227): <c>x,y</c> in tiles, a point for decimals whatever the culture
/// (<c>40,30.5</c>), a sign allowed, rounded to the nearest milli-tile (<c>run --move</c> is stricter: no sign, three
/// decimals at most). Added to the console with the sim's
/// commands, before them (<c>MessySimHost</c>).
/// </summary>
[ConsoleParser(typeof(Position))]
internal sealed class PositionParser : IConsoleParser<Position>
{
    /// <inheritdoc/>
    public string TypeName => "tiles x,y";

    /// <inheritdoc/>
    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out Position value, out string? problem)
    {
        value = default;
        var comma = text.IndexOf(',');
        if (comma > 0 && Tiles(text[..comma]) is { } x && Tiles(text[(comma + 1)..]) is { } y)
        {
            value = new Position(x, y);
            problem = null;
            return true;
        }

        problem = $"'{text}' isn't a point in tiles, x,y (40,30.5)";
        return false;
    }

    /// <inheritdoc/>
    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { }

    // A number of tiles in milli-tiles, rounded to the nearest; null when it isn't one, or is beyond an int's.
    private static int? Tiles(ReadOnlySpan<char> text)
    {
        if (
            !decimal.TryParse(
                text,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var tiles
            )
        )
        {
            return null;
        }

        // Bounded first: a decimal far beyond an int's tiles would overflow the product.
        if (tiles > (decimal)int.MaxValue / Space.PerTile || tiles < (decimal)int.MinValue / Space.PerTile)
            return null;
        var milli = decimal.Round(tiles * Space.PerTile, MidpointRounding.AwayFromZero);
        // Within the bound, rounding can still go one past an int at the very edge (2147483.6475 tiles).
        return milli is >= int.MinValue and <= int.MaxValue ? (int)milli : null;
    }
}
