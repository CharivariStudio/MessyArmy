using Loum.Presentation;
using Messy.Game;

namespace Messy.Snippets;

/// <summary>The sim's milli-tiles to the map's pixels and back, through the one projection.</summary>
internal sealed class IsometricSnippets(int tileWidth)
{
    #region ClickAndBack
    // As wide as the tile set's tiles, set there and nowhere else (Godot: TileSet.TileSize.X).
    private readonly Isometric _projection = new(tileWidth);

    // A click, in the map's pixels (after the camera's transform): the milli-tile a command names, floored once.
    public Position Clicked(double x, double y)
    {
        var (milliX, milliY) = _projection.ScreenToMilliTiles(x, y);
        return new Position(milliX, milliY);
    }

    // And back: where a unit at that point is drawn. A point drawn and clicked gives the same milli-tile.
    public ScreenPoint Drawn(Position at) => _projection.MilliTilesToScreen(at.X, at.Y);
    #endregion
}
