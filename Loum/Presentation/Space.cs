namespace Loum.Presentation;

/// <summary>
/// The sim's space in presenter units ("Space and the map" in Docs/Architecture.md, #104): the sim holds positions in
/// milli-tiles, integers; a presenter draws fractional tiles, as doubles, so a milli-tile of the largest map
/// (32768 tiles) is still far above their precision. A click is converted once, on the clicking machine, with
/// <see cref="MilliTiles"/>, and only that integer goes into a command.
/// </summary>
public static class Space
{
    /// <summary>Milli-tiles a tile.</summary>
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
    public static int MilliTiles(double tiles) =>
        (int)Math.Clamp(Math.Floor((tiles * PerTile) + Slack), int.MinValue, int.MaxValue);

    /// <summary>A coordinate in milli-tiles, in fractional tiles.</summary>
    public static double Tiles(int milliTiles) => (double)milliTiles / PerTile;

    /// <summary>
    /// A coordinate between its value at the tick before (<paramref name="previous"/>) and at the last tick
    /// (<paramref name="current"/>), <paramref name="alpha"/> of the way, in fractional tiles: what a presenter draws.
    /// </summary>
    public static double Tiles(int previous, int current, float alpha) =>
        (previous + (((double)current - previous) * alpha)) / PerTile;
}
