using Loum.Values;

namespace Loum.Presentation;

/// <summary>
/// The 2:1 isometric projection (#116, "Space and the map" in Docs/Architecture.md): the one conversion between the
/// sim's square grid, in milli-tiles, and a presenter's map space, in pixels, x right and y down, before the camera.
/// A tile is a diamond <see cref="TileWidth"/> wide and <see cref="TileHeight"/> (half that) tall; the sim's tile
/// <c>(x, y)</c> has its top corner at <c>((x − y) × W/2, (x + y) × H/2)</c>, so the sim's x runs down to the right,
/// its y down to the left, and tile <c>(0, 0)</c>'s top corner is the origin. Every value is a double: a milli-tile
/// of the largest map stays far above their precision, so a point drawn and clicked back is the same milli-tile.
/// </summary>
/// <example>
/// A click to the milli-tile a command names, and a unit's point back to the map's pixels:
/// <code source="Docs/Presenter/Snippets/IsometricView.cs" region="ClickAndBack" lang="csharp"/>
/// </example>
public sealed class Isometric
{
    /// <summary>A projection for tiles <paramref name="tileWidth"/> pixels wide and half that tall.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The width isn't positive and even, so the height isn't whole.</exception>
    public Isometric(int tileWidth)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tileWidth);
        if (tileWidth % 2 != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tileWidth),
                tileWidth,
                "A 2:1 tile's width is even, so its height, half of it, is a whole number of pixels."
            );
        }
        TileWidth = tileWidth;
    }

    /// <summary>A tile's width on screen, from its left corner to its right, in pixels: W.</summary>
    public int TileWidth { get; }

    /// <summary>A tile's height on screen, from its top corner to its bottom, in pixels: H = W/2.</summary>
    public int TileHeight => TileWidth / 2;

    /// <summary>A point in fractional tiles, in pixels: <c>((x − y) × W/2, (x + y) × H/2)</c>.</summary>
    public ScreenPoint TilesToScreen(double x, double y) => new((x - y) * TileWidth / 2, (x + y) * TileHeight / 2);

    /// <summary>
    /// A sim point in milli-tiles, in pixels: <see cref="TilesToScreen"/> of it, each coordinate rounded once, from
    /// its exact integer product (<c>(x − y) × W</c> over 2000).
    /// </summary>
    public ScreenPoint MilliTilesToScreen(int x, int y) =>
        new(((long)x - y) * TileWidth / (2.0 * Space.PerTile), ((long)x + y) * TileHeight / (2.0 * Space.PerTile));

    /// <summary>The centre of tile <c>(x, y)</c>, in pixels: where a map's cell <c>(x, y)</c> is to be centred.</summary>
    public ScreenPoint TileCentre(int x, int y) => TilesToScreen(x + 0.5, y + 0.5);

    /// <summary>
    /// The exact inverse of <see cref="TilesToScreen"/>: a point in pixels, in fractional tiles, <c>x = X/W + Y/H</c>
    /// and <c>y = Y/H − X/W</c>, worked out as <c>(X + 2Y) / W</c> and <c>(2Y − X) / W</c> (H being W/2).
    /// </summary>
    public (double X, double Y) ScreenToTiles(double x, double y) =>
        ((x + (2 * y)) / TileWidth, ((2 * y) - x) / TileWidth);

    /// <summary>
    /// A point in pixels as a command holds it, in milli-tiles: <see cref="ScreenToTiles"/>, then floored once
    /// (<see cref="Space.MilliTiles"/>). A sim point's own pixels give it back.
    /// </summary>
    public (int X, int Y) ScreenToMilliTiles(double x, double y)
    {
        var (tilesX, tilesY) = ScreenToTiles(x, y);
        return (Space.MilliTiles(tilesX), Space.MilliTiles(tilesY));
    }

    /// <summary>
    /// A point of an element's collision shape, in pixels from the element's origin, the point it stands on, as a
    /// footprint's vertex (decisions 437 and 444, <see cref="Footprints.Of(int, Shapes, ValueTuple{int, int})"/>): in
    /// milli-tiles from that origin, <see cref="ScreenToTiles"/> of it, each coordinate rounded once to the nearest whole
    /// milli-tile, a half to the even one, so a shape drawn round its scene's origin lands round <c>(0, 0)</c>. Clamped
    /// to an <see cref="int"/>'s range, which a footprint's shapes then refuse.
    /// </summary>
    public (int X, int Y) ShapeVertex(double x, double y)
    {
        var (tilesX, tilesY) = ScreenToTiles(x, y);
        return (Whole(tilesX), Whole(tilesY));

        static int Whole(double tiles) =>
            (int)Math.Clamp(Math.Round(tiles * Space.PerTile, MidpointRounding.ToEven), int.MinValue, int.MaxValue);
    }

    /// <summary>
    /// The nearest of the eight screen directions to a move of (<paramref name="x"/>, <paramref name="y"/>) in the
    /// sim, in milli-tiles: the way a sprite faces. The move's direction on screen is <c>(2(x − y), x + y)</c>, so the
    /// sim's eight directions are the screen's eight, one each: its x south-east, its y south-west, (1, 1) south,
    /// (1, −1) east. No move of whole milli-tiles lies on a border between two (their slopes are irrational).
    /// </summary>
    /// <exception cref="ArgumentException">The move is none: a unit standing still keeps the facing it had.</exception>
    public static ScreenDirection Facing(long x, long y)
    {
        if (x == 0 && y == 0)
            throw new ArgumentException("No move has no direction: a unit standing still keeps the facing it had.");
        var angle = Math.Atan2(x + y, 2.0 * (x - y)); // clockwise from east, the screen's y pointing down
        var octant = (int)Math.Round(angle / (Math.PI / 4));
        return (ScreenDirection)(((octant % 8) + 8) % 8);
    }
}

/// <summary>A point of a presenter's map space, in pixels, x right and y down, before the camera.</summary>
public readonly record struct ScreenPoint(double X, double Y);

/// <summary>The eight directions on screen, clockwise from east, the screen's y pointing down: what a sprite faces.</summary>
public enum ScreenDirection
{
    /// <summary>Right.</summary>
    East,

    /// <summary>Down and right: the sim's x.</summary>
    SouthEast,

    /// <summary>Down, toward the viewer.</summary>
    South,

    /// <summary>Down and left: the sim's y.</summary>
    SouthWest,

    /// <summary>Left.</summary>
    West,

    /// <summary>Up and left.</summary>
    NorthWest,

    /// <summary>Up, away from the viewer.</summary>
    North,

    /// <summary>Up and right.</summary>
    NorthEast,
}
