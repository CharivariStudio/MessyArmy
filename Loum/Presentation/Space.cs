namespace Loum.Presentation;

/// <summary>
/// The sim's space in presenter units ("Space and the map" in Docs/Architecture.md, #104): the sim holds positions in
/// milli-tiles, integers; a presenter draws fractional tiles. A click is converted once, on the clicking machine, with
/// <see cref="MilliTiles"/>, and only that integer goes into a command.
/// </summary>
public static class Space
{
    /// <summary>Milli-tiles a tile.</summary>
    public const int PerTile = 1000;

    /// <summary>A coordinate in fractional tiles, as a command holds it: <c>floor(tiles × 1000)</c>.</summary>
    public static int MilliTiles(float tiles) => (int)MathF.Floor(tiles * PerTile);

    /// <summary>A coordinate in milli-tiles, in fractional tiles.</summary>
    public static float Tiles(int milliTiles) => (float)milliTiles / PerTile;

    /// <summary>
    /// A coordinate between its value at the tick before (<paramref name="previous"/>) and at the last tick
    /// (<paramref name="current"/>), <paramref name="alpha"/> of the way, in fractional tiles: what a presenter draws.
    /// </summary>
    public static float Tiles(int previous, int current, float alpha) =>
        (previous + ((current - previous) * alpha)) / PerTile;
}
