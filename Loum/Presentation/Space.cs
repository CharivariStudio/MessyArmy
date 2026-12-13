namespace Loum.Presentation;

/// <summary>
/// Conversions between the sim's coordinates and a presenter's: the sim holds a position in milli-tiles, whole numbers,
/// a thousand to a tile; a presenter draws in fractional tiles, as doubles. Turn a click into milli-tiles once, with
/// <see cref="MilliTiles"/>, on the machine that clicked, and put only that integer into a command. To draw on an
/// isometric map, <see cref="Isometric"/> converts to pixels.
/// </summary>
/// <remarks>
/// #104, "Space and the map" in Docs/Architecture.md. A milli-tile of the largest map (32768 tiles) is still far above
/// a double's precision.
/// </remarks>
public static class Space
{
    /// <summary>How many milli-tiles make a tile.</summary>
    public const int PerTile = 1000;

    // What MilliTiles adds before flooring, in milli-tiles: more than the rounding error a few double operations leave
    // on any coordinate a map can hold (below 1e-7 milli-tiles at 32768 tiles), far less than any point a pointer can
    // name (a millionth of a milli-tile is 3e-8 pixels at 64 pixels a tile).
    private const double Slack = 1e-6;

    /// <summary>
    /// A coordinate in fractional tiles, as a command holds it: <c>floor(tiles × 1000)</c>, the one rounding a point
    /// goes through. A value within a millionth of a milli-tile below a whole one counts as it, so the rounding of the
    /// doubles that brought it here (from milli-tiles to the screen and back, say) never drops it to the one below.
    /// Clamped to an <see cref="int"/>'s range.
    /// </summary>
    /// <param name="tiles">The coordinate, in fractional tiles.</param>
    /// <returns>The coordinate in milli-tiles.</returns>
    public static int MilliTiles(double tiles) =>
        (int)Math.Clamp(Math.Floor((tiles * PerTile) + Slack), int.MinValue, int.MaxValue);

    /// <summary>A coordinate in milli-tiles, in fractional tiles.</summary>
    /// <param name="milliTiles">The coordinate, in milli-tiles.</param>
    public static double Tiles(int milliTiles) => (double)milliTiles / PerTile;

    /// <summary>
    /// A coordinate drawn between two ticks, in fractional tiles: <paramref name="alpha"/> of the way from its value at
    /// the tick before to its value at the last tick. Take the two from a channel's <see cref="Channel{T}.Previous"/>
    /// and <see cref="Channel{T}.Current"/>, and the fraction from the frame's <see cref="TickClock.Alpha"/>.
    /// </summary>
    /// <param name="previous">Its value at the tick before the last, in milli-tiles.</param>
    /// <param name="current">Its value at the last tick, in milli-tiles.</param>
    /// <param name="alpha">How far between the two, from 0, the tick before, to 1, the last.</param>
    public static double Tiles(int previous, int current, float alpha) =>
        (previous + (((double)current - previous) * alpha)) / PerTile;
}
