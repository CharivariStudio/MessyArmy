using Loum.Values;

namespace Loum.Presentation;

/// <summary>
/// The 2:1 isometric projection: the one conversion between the sim's square grid, in milli-tiles, and a presenter's
/// map, in pixels, x right and y down, before the camera. Make one for the tiles' width, and convert every point
/// through it, both ways: a unit's position to where it's drawn, a click to the point a command names. A tile is a
/// diamond <see cref="TileWidth"/> wide and <see cref="TileHeight"/>, half that, tall; the sim's tile <c>(x, y)</c> has
/// its top corner at <c>((x − y) × W/2, (x + y) × H/2)</c>, so the sim's x runs down to the right, its y down to the
/// left, and tile <c>(0, 0)</c>'s top corner is the origin. A point drawn, then clicked back, is the same milli-tile.
/// </summary>
/// <remarks>
/// #116, "Space and the map" in Docs/Architecture.md. Every value is a double: a milli-tile of the largest map stays
/// far above their precision.
/// </remarks>
/// <example>
/// A click to the milli-tile a command names, and a unit's point back to the map's pixels:
/// <code source="Docs/Presenter/Snippets/IsometricView.cs" region="ClickAndBack" lang="csharp"/>
/// </example>
public sealed class Isometric
{
    /// <summary>A projection for tiles <paramref name="tileWidth"/> pixels wide and half that tall.</summary>
    /// <param name="tileWidth">A tile's width in pixels, from its left corner to its right: the tile art's.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The width isn't positive and even, so the height isn't whole.
    /// </exception>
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
    /// <param name="x">The point along the sim's x, in tiles.</param>
    /// <param name="y">The point along the sim's y, in tiles.</param>
    public ScreenPoint TilesToScreen(double x, double y) => new((x - y) * TileWidth / 2, (x + y) * TileHeight / 2);

    /// <summary>
    /// A sim point in milli-tiles, in pixels: <see cref="TilesToScreen"/> of it, each coordinate rounded once, from
    /// its exact integer product (<c>(x − y) × W</c> over 2000). Where a unit's position is drawn.
    /// </summary>
    /// <param name="x">The point along the sim's x, in milli-tiles.</param>
    /// <param name="y">The point along the sim's y, in milli-tiles.</param>
    public ScreenPoint MilliTilesToScreen(int x, int y) =>
        new(((long)x - y) * TileWidth / (2.0 * Space.PerTile), ((long)x + y) * TileHeight / (2.0 * Space.PerTile));

    /// <summary>A tile's centre, in pixels: where the map's cell for that tile is to be centred.</summary>
    /// <param name="x">The tile's column, from 0.</param>
    /// <param name="y">The tile's row, from 0.</param>
    public ScreenPoint TileCentre(int x, int y) => TilesToScreen(x + 0.5, y + 0.5);

    /// <summary>
    /// The exact inverse of <see cref="TilesToScreen"/>: a point in pixels, in fractional tiles, <c>x = X/W + Y/H</c>
    /// and <c>y = Y/H − X/W</c>, worked out as <c>(X + 2Y) / W</c> and <c>(2Y − X) / W</c> (H being W/2).
    /// </summary>
    /// <param name="x">The point along the map's x, in pixels, right.</param>
    /// <param name="y">The point along the map's y, in pixels, down.</param>
    public (double X, double Y) ScreenToTiles(double x, double y) =>
        ((x + (2 * y)) / TileWidth, ((2 * y) - x) / TileWidth);

    /// <summary>
    /// A point in pixels as a command holds it, in milli-tiles: <see cref="ScreenToTiles"/>, then floored once
    /// (<see cref="Space.MilliTiles"/>). Where a click lands, for a command. A sim point's own pixels give it back.
    /// </summary>
    /// <param name="x">The point along the map's x, in pixels, right: a click's, after the camera is undone.</param>
    /// <param name="y">The point along the map's y, in pixels, down.</param>
    public (int X, int Y) ScreenToMilliTiles(double x, double y)
    {
        var (tilesX, tilesY) = ScreenToTiles(x, y);
        return (Space.MilliTiles(tilesX), Space.MilliTiles(tilesY));
    }

    /// <summary>
    /// A point of a map object's collision shape, in pixels from the object's origin, the point it stands on, as a
    /// footprint's vertex (<see cref="Footprints.Of(int, Shapes, ValueTuple{int, int})"/>): in milli-tiles from that
    /// origin, <see cref="ScreenToTiles"/> of it, each coordinate rounded once to the nearest whole milli-tile, a half
    /// to the even one, so a shape drawn round its scene's origin lands round <c>(0, 0)</c>. Clamped to an
    /// <see cref="int"/>'s range, which a footprint's shapes then refuse. <see cref="ShapeOutlines.Vertices"/> takes a
    /// whole ring through it.
    /// </summary>
    /// <remarks>Decisions 437 and 444.</remarks>
    /// <param name="x">The point along the map's x, in pixels right of the object's origin.</param>
    /// <param name="y">The point along the map's y, in pixels below the object's origin.</param>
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
    /// <param name="x">
    /// The move along the sim's x, in milli-tiles: from a channel's previous position to its current.
    /// </param>
    /// <param name="y">The move along the sim's y, in milli-tiles.</param>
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

/// <summary>
/// A point in a presenter's pixels, x right and y down, before the camera: a point of the map, or of a shape round
/// its object's origin.
/// </summary>
/// <param name="X">
/// Pixels right of the origin: the map's, the top corner of tile <c>(0, 0)</c>, for a point of the map; the object's
/// or the node's for a point of a shape (<see cref="ShapeOutlines"/>).
/// </param>
/// <param name="Y">Pixels below the origin, the same one as <paramref name="X"/>'s.</param>
public readonly record struct ScreenPoint(double X, double Y);

/// <summary>
/// The eight directions on screen, clockwise from east, the screen's y pointing down: what a sprite faces, from
/// <see cref="Isometric.Facing"/>.
/// </summary>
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
