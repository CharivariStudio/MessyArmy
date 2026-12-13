using System.Globalization;
using Loum.Presentation;
using Loum.Presentation.Console;
using Messy.Game;

namespace Messy.Snippets;

#region Command
/// <summary>The map's commands in the console, over a session's copy of the map, for as long as it's held.</summary>
internal sealed partial class MapCommands : IDisposable
{
    private readonly IConsole _console;
    private readonly ClientMap _map;

    public MapCommands(IConsole console, ClientMap map)
    {
        (_console, _map) = (console, map);
        console.Add(this); // its Position parameter needs its parser added first
    }

    public void Dispose() => _console.Remove(this); // a command lives as long as its owner

    /// <summary>Says a tile's terrain.</summary>
    /// <param name="at">A point on the tile, in tiles: <c>40,30.5</c>.</param>
    [ConsoleCommand("map.terrain")]
    public ConsoleResult Terrain(Position at)
    {
        var (x, y) = (at.X / Space.PerTile, at.Y / Space.PerTile);
        if (at.X < 0 || at.Y < 0 || x >= _map.Width || y >= _map.Height)
            return ConsoleResult.Failed("off the map");
        return _map.Terrains[_map.At(x, y)]; // "terrains.grass": a string is said as it is
    }
}
#endregion

#region Parser
/// <summary>A <see cref="Position"/> typed in the console: <c>x,y</c> in tiles, <c>40,30.5</c>.</summary>
[ConsoleParser(typeof(Position))]
internal sealed class TilesParser : IConsoleParser<Position>
{
    public string TypeName => "tiles x,y"; // what help shows for the parameter

    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out Position value, out string? problem)
    {
        var comma = text.IndexOf(',');
        if (comma > 0 && Tiles(text[..comma]) is { } x && Tiles(text[(comma + 1)..]) is { } y)
        {
            (value, problem) = (new Position(x, y), null);
            return true;
        }

        (value, problem) = (default, $"'{text}' isn't a point in tiles, x,y (40,30.5)");
        return false;
    }

    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { } // nothing to offer

    // Milli-tiles, the sim's unit, from tiles typed with a point whatever the culture; null for no number, or one
    // beyond the largest map (NaN and the infinities among them, which double reads whatever the styles).
    private static int? Tiles(ReadOnlySpan<char> text) =>
        double.TryParse(
            text,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out var tiles
        )
        && Math.Abs(tiles) <= MostTiles
            ? Space.MilliTiles(tiles)
            : null;

    private const double MostTiles = 32768; // the largest map's side
}
#endregion
