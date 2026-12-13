using Loum.Presentation;
using Messy.Game;

namespace Messy.Snippets;

/// <summary>The sim's milli-tiles to the map's pixels and back, through the one projection.</summary>
internal static class IsometricSnippets
{
    #region ClickAndBack
    // Tiles 256 pixels wide and 128 tall: the tile set's size, set in one place.
    private static readonly Isometric Projection = new(tileWidth: 256);

    // A click, in the map's pixels (after the camera's transform): the milli-tile a command names, floored once.
    public static Position Clicked(double x, double y)
    {
        var (milliX, milliY) = Projection.ScreenToMilliTiles(x, y);
        return new Position(milliX, milliY);
    }

    // And back: where a unit at that point is drawn. A point drawn and clicked gives the same milli-tile.
    public static ScreenPoint Drawn(Position at) => Projection.MilliTilesToScreen(at.X, at.Y);
    #endregion
}
