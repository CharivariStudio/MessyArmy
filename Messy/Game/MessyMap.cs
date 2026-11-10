using Loum.Core;

namespace Messy.Game;

/// <summary>What a tile is (decision 412): grass and dirt are walked on, water and rock block.</summary>
public enum Terrain : byte
{
    /// <summary>Walkable.</summary>
    Grass,

    /// <summary>Walkable.</summary>
    Dirt,

    /// <summary>Blocks.</summary>
    Water,

    /// <summary>Blocks.</summary>
    Rock,
}

/// <summary>
/// The map (decision 412): a square of tiles, each with its <see cref="Terrain"/>, built with the sim and read-only for
/// now. Tile <c>(x, y)</c> is Godot's <c>TileMapLayer</c> cell <c>(x, y)</c>, and a point in milli-tiles is on tile
/// <c>(x / 1000, y / 1000)</c> ("Space and the map"). A presenter reads it from what <see cref="MessySystems.Add(Loum.Core.Sim, Loum.Authoring.GameData)"/>
/// returns, the same map the sim walks on. No save holds it: it comes again from the seed (#85 is the terrain in a save).
/// </summary>
public sealed class MessyMap
{
    /// <summary>The largest side a map can have: a point in milli-tiles then fits an int.</summary>
    public const int MaxSize = 32_768;

    /// <summary>Milli-tiles in a tile.</summary>
    public const int TileSize = 1000;

    private readonly Terrain[] _tiles; // row by row: tile (x, y) at y * Size + x

    /// <summary>A map of <paramref name="size"/> tiles a side, <paramref name="tiles"/> row by row: a test's exact grid, no word of the data (decision 412).</summary>
    /// <exception cref="ArgumentOutOfRangeException">The size isn't 1 to <see cref="MaxSize"/>, or the tiles aren't its square.</exception>
    internal MessyMap(int size, Terrain[] tiles)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxSize);
        ArgumentNullException.ThrowIfNull(tiles);
        ArgumentOutOfRangeException.ThrowIfNotEqual(tiles.LongLength, (long)size * size, nameof(tiles));
        Size = size;
        _tiles = tiles;
    }

    /// <summary>Tiles a side.</summary>
    public int Size { get; }

    /// <summary>Every tile's terrain, row by row: tile <c>(x, y)</c> at <c>y * Size + x</c>. What a presenter builds its tile map from.</summary>
    public ReadOnlySpan<Terrain> Tiles => _tiles;

    /// <summary>Tile <c>(x, y)</c>'s terrain.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public Terrain At(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Size);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Size);
        return _tiles[(y * Size) + x];
    }

    /// <summary>True for a terrain a unit walks on: grass and dirt.</summary>
    public static bool IsWalkable(Terrain terrain) => terrain is Terrain.Grass or Terrain.Dirt;

    /// <summary>True when the point, in milli-tiles, is on the map.</summary>
    public bool Holds(Position point) =>
        point.X >= 0 && point.Y >= 0 && point.X < Size * TileSize && point.Y < Size * TileSize;

    // Out of every 100 tiles: what the throwaway generator gives each (decision 412).
    private const int GrassShare = 60,
        DirtShare = 25,
        WaterShare = 8;

    /// <summary>
    /// The throwaway generator (decision 412): each tile, row by row, a terrain drawn from <paramref name="random"/>, 60 %
    /// grass, 25 % dirt, 8 % water and 7 % rock. The camp's Wave Function Collapse kernel replaces it.
    /// </summary>
    internal static MessyMap Generate(int size, SimRandom random)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxSize);
        var tiles = new Terrain[(long)size * size];
        for (var i = 0L; i < tiles.LongLength; i++)
        {
            var roll = random.Next(100);
            tiles[i] =
                roll < GrassShare ? Terrain.Grass
                : roll < GrassShare + DirtShare ? Terrain.Dirt
                : roll < GrassShare + DirtShare + WaterShare ? Terrain.Water
                : Terrain.Rock;
        }
        return new MessyMap(size, tiles);
    }

    /// <summary>
    /// Where <paramref name="count"/> units start (Messy's rule, as <see cref="MessyStart"/> is): on walkable tiles near the
    /// centre, one a tile. The <c>2 × count</c> walkable tiles nearest the centre tile, by distance then row then column,
    /// shuffled with <paramref name="random"/>; the first <paramref name="count"/> of them, each tile's centre point.
    /// </summary>
    /// <exception cref="InvalidOperationException">The map has fewer walkable tiles than units.</exception>
    internal Position[] Starts(int count, SimRandom random)
    {
        var centre = Size / 2;
        var walkable = 0;
        foreach (var tile in _tiles)
        {
            if (IsWalkable(tile))
                walkable++;
        }
        if (walkable < count)
        {
            throw new InvalidOperationException(
                $"The map has {walkable} walkable tiles for {count} units: make `map.size` bigger."
            );
        }
        // Each walkable tile by its distance to the centre, then its place row by row: one key each, so the sort breaks every tie (D5).
        var keys = new long[walkable];
        var at = 0;
        for (var i = 0; i < _tiles.Length; i++)
        {
            if (!IsWalkable(_tiles[i]))
                continue;
            long dx = (i % Size) - centre,
                dy = (i / Size) - centre;
            keys[at++] = (((dx * dx) + (dy * dy)) * _tiles.Length) + i;
        }
        Array.Sort(keys);
        var near = (int)Math.Min(walkable, 2L * count);
        for (var i = near - 1; i > 0; i--) // Fisher-Yates, from the last
        {
            var j = random.Next(i + 1);
            (keys[i], keys[j]) = (keys[j], keys[i]);
        }
        var starts = new Position[count];
        for (var i = 0; i < count; i++)
        {
            var tile = (int)(keys[i] % _tiles.Length);
            starts[i] = Centre(tile % Size, tile / Size);
        }
        return starts;
    }

    /// <summary>The centre point of tile <c>(x, y)</c>, in milli-tiles.</summary>
    public static Position Centre(int x, int y) =>
        new((x * TileSize) + (TileSize / 2), (y * TileSize) + (TileSize / 2));

    /// <summary>
    /// Where a unit sent to <paramref name="point"/> goes (decision 374, "Exact destinations"): the point itself on a
    /// walkable tile; on a blocked one, the nearest point of the nearest walkable tile, by distance in tiles, ties to the
    /// lower row, then the lower column. Null when no tile is walkable. The point is on the map.
    /// </summary>
    internal Position? Reachable(Position point)
    {
        int x = point.X / TileSize,
            y = point.Y / TileSize;
        if (IsWalkable(_tiles[(y * Size) + x]))
            return point;
        // Ring by ring: a tile at ring r is at least r away, and at most r√2, so rings up to r√2 are searched before one is kept.
        var best = -1;
        var bestDistance = long.MaxValue;
        for (var ring = 1; ring < Size; ring++)
        {
            if ((long)ring * ring > bestDistance)
                break;
            for (var ty = Math.Max(0, y - ring); ty <= Math.Min(Size - 1, y + ring); ty++)
            {
                // The ring's top and bottom rows whole, its other rows at its two ends only: inside was searched already.
                var step = Math.Abs(ty - y) == ring ? 1 : 2 * ring;
                for (var tx = x - ring; tx <= x + ring; tx += step)
                {
                    if (tx < 0 || tx >= Size)
                        continue;
                    var index = (ty * Size) + tx;
                    if (!IsWalkable(_tiles[index]))
                        continue;
                    long dx = tx - x,
                        dy = ty - y;
                    var distance = (dx * dx) + (dy * dy);
                    if (distance < bestDistance || (distance == bestDistance && index < best))
                    {
                        best = index;
                        bestDistance = distance;
                    }
                }
            }
        }
        if (best < 0)
            return null;
        int bx = best % Size,
            by = best / Size;
        return new Position(
            Math.Clamp(point.X, bx * TileSize, (bx * TileSize) + TileSize - 1),
            Math.Clamp(point.Y, by * TileSize, (by * TileSize) + TileSize - 1)
        );
    }
}
