using Loum.Core;

namespace Messy.Game;

/// <summary>
/// The map (decisions 412 and 425): a square of tiles, each holding its terrain by its place in the data's
/// <c>terrains:</c> (<see cref="Terrains"/>), built with the sim and read-only for now. Tile <c>(x, y)</c> is Godot's
/// <c>TileMapLayer</c> cell <c>(x, y)</c>, and a point in milli-tiles is on tile <c>(x / 1000, y / 1000)</c> ("Space
/// and the map"). A presenter reads it from what <see cref="MessySystems.Add(Loum.Core.Sim, Loum.Authoring.GameData)"/>
/// returns, the same map the sim walks on. No save holds it: it comes again from the seed (#85 is the terrain in a save).
/// </summary>
public sealed class MessyMap
{
    /// <summary>The largest side a map can have: a point in milli-tiles then fits an int.</summary>
    public const int MaxSize = 32_768;

    /// <summary>
    /// The largest side the data's <c>map.size</c> can give, so the path grids fit in a player's memory: one for each
    /// kind of movement some unit moves by, about 35 bytes a tile and 60 more for each thread of the sim, which each
    /// searches on a state of its own (decision 415). At 2,048 a side that's about 380 MB a kind at one thread, and
    /// 1.1 GB at four.
    /// </summary>
    public const int MaxDataSize = 2_048;

    /// <summary>Milli-tiles in a tile.</summary>
    public const int TileSize = 1000;

    private readonly byte[] _tiles; // row by row: tile (x, y) at y * Size + x, each a terrain's place

    /// <summary>
    /// A map of <paramref name="size"/> tiles a side, <paramref name="tiles"/> row by row, each a place in
    /// <paramref name="terrains"/>: a test's exact grid, no word of the data (decision 412).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The size isn't 1 to <see cref="MaxSize"/>, the tiles aren't its square, or one isn't a terrain's place.</exception>
    internal MessyMap(MessyTerrains terrains, int size, byte[] tiles)
    {
        ArgumentNullException.ThrowIfNull(terrains);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxSize);
        ArgumentNullException.ThrowIfNull(tiles);
        ArgumentOutOfRangeException.ThrowIfNotEqual(tiles.LongLength, (long)size * size, nameof(tiles));
        foreach (var tile in tiles)
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(tile, terrains.Count, nameof(tiles));
        Terrains = terrains;
        Size = size;
        _tiles = tiles;
    }

    /// <summary>Tiles a side.</summary>
    public int Size { get; }

    /// <summary>The terrains a tile can be, and what crossing each costs each kind of movement.</summary>
    public MessyTerrains Terrains { get; }

    /// <summary>
    /// Every tile's terrain, row by row: tile <c>(x, y)</c> at <c>y * Size + x</c>, each a place in
    /// <see cref="Terrains"/>, whose <see cref="MessyTerrains.Keys"/> gives its key. What a presenter builds its tile
    /// map from.
    /// </summary>
    public ReadOnlySpan<byte> Tiles => _tiles;

    /// <summary>Tile <c>(x, y)</c>'s terrain: its place in <see cref="Terrains"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public int At(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Size);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Size);
        return _tiles[(y * Size) + x];
    }

    /// <summary>
    /// What crossing tile <c>(x, y)</c> costs the kind of movement at place <paramref name="moves"/> among
    /// <see cref="MessyTerrains.Moves"/> (decision 425); 0 when it can't cross it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public int Cost(int moves, int x, int y) => Terrains.Cost(moves, At(x, y));

    /// <summary>What crossing the tile <paramref name="point"/> is on, a point of the map, costs the kind at place <paramref name="moves"/>; 0 when it can't cross it.</summary>
    internal int Cost(int moves, Position point) => Terrains.Cost(moves, _tiles[TileOf(point)]);

    /// <summary>True when the point, in milli-tiles, is on the map.</summary>
    public bool Holds(Position point) =>
        point.X >= 0 && point.Y >= 0 && point.X < Size * TileSize && point.Y < Size * TileSize;

    /// <summary>
    /// Out of every 100 tiles, what the throwaway generator gives each terrain, by its key (decisions 412 and 425),
    /// in the order it draws them: tuning for a generator the camp's own replaces, so kept here and not in the data.
    /// </summary>
    internal static ReadOnlySpan<(string Terrain, int Share)> Shares => GeneratorShares;

    private static readonly (string Terrain, int Share)[] GeneratorShares =
    [
        ("grass", 60),
        ("dirt", 25),
        ("water", 8),
        ("rock", 7),
    ];

    /// <summary>
    /// The throwaway generator (decision 412): each tile, row by row, a terrain drawn from <paramref name="random"/>, 60 %
    /// grass, 25 % dirt, 8 % water and 7 % rock. The camp's Wave Function Collapse kernel replaces it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The data has no terrain of one of those keys, or more terrains than a tile tells apart: its <c>check</c> says so first.</exception>
    internal static MessyMap Generate(MessyTerrains terrains, int size, SimRandom random)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxSize);
        if (terrains.Count > MessyTerrains.MaxCount)
        {
            throw new InvalidOperationException(
                $"The data has {terrains.Count} terrains: a map tells at most {MessyTerrains.MaxCount} apart."
            );
        }
        // Each share's upper bound among the 100, and its terrain's place.
        var drawn = new (int Below, byte Place)[Shares.Length];
        var below = 0;
        for (var i = 0; i < Shares.Length; i++)
        {
            var place = terrains.Place(Shares[i].Terrain);
            if (place < 0)
            {
                throw new InvalidOperationException(
                    $"The map's generator gives tiles `{Shares[i].Terrain}` (decision 412), which the data's `terrains:` doesn't have."
                );
            }
            below += Shares[i].Share;
            drawn[i] = (below, (byte)place);
        }
        var tiles = new byte[(long)size * size];
        for (var i = 0L; i < tiles.LongLength; i++)
        {
            var roll = random.Next(100);
            var pick = 0;
            while (pick < drawn.Length - 1 && roll >= drawn[pick].Below)
                pick++;
            tiles[i] = drawn[pick].Place;
        }
        return new MessyMap(terrains, size, tiles);
    }

    // True for a tile every kind of movement some unit moves by can cross: where any unit can stand.
    private bool AnyoneStands(int tile)
    {
        var stands = false;
        for (var moves = 0; moves < Terrains.Moves.Count; moves++)
        {
            if (!Terrains.Used(moves))
                continue;
            if (Terrains.Cost(moves, _tiles[tile]) == 0)
                return false;
            stands = true;
        }
        return stands;
    }

    /// <summary>
    /// Where <paramref name="count"/> units start (Messy's rule, as <see cref="MessyStart"/> is): on tiles any of them
    /// can stand on, those every kind of movement in use crosses, near the centre, one a tile. The <c>2 × count</c>
    /// such tiles nearest the centre tile, by distance then row then column, shuffled with <paramref name="random"/>;
    /// the first <paramref name="count"/> of them, each tile's centre point.
    /// </summary>
    /// <exception cref="InvalidOperationException">The map has fewer such tiles than units.</exception>
    internal Position[] Starts(int count, SimRandom random)
    {
        var centre = Size / 2;
        var walkable = 0;
        for (var i = 0; i < _tiles.Length; i++)
        {
            if (AnyoneStands(i))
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
            if (!AnyoneStands(i))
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

    /// <summary>The place row by row of the tile <paramref name="point"/> is on, which is on the map: what a path grid names it by.</summary>
    internal int TileOf(Position point) => ((point.Y / TileSize) * Size) + (point.X / TileSize);

    /// <summary>
    /// What a path grid is made from, for the kind of movement at place <paramref name="moves"/> (decision 425): what
    /// crossing each tile costs it, row by row, 0 for a tile it can't cross.
    /// </summary>
    internal byte[] Costs(int moves)
    {
        var costs = new byte[_tiles.Length];
        for (var i = 0; i < costs.Length; i++)
            costs[i] = (byte)Terrains.Cost(moves, _tiles[i]);
        return costs;
    }

    /// <summary>
    /// Where a unit moving by the kind at place <paramref name="moves"/>, sent to <paramref name="point"/>, goes
    /// (decision 374, "Exact destinations"): the point itself on a tile of the map it can cross; anywhere else, the
    /// nearest point of the nearest tile it can cross, by distance in tiles, ties to the lower row, then the lower
    /// column. Null when it can cross no tile. The point may be off the map, where a load onto a smaller one leaves a
    /// unit (<see cref="Walking.Repair"/>).
    /// </summary>
    internal Position? Reachable(int moves, Position point)
    {
        int x = TileAlong(point.X),
            y = TileAlong(point.Y);
        if (Holds(point) && Terrains.Cost(moves, _tiles[(y * Size) + x]) != 0)
            return point;
        // How far outside the map the point's tile is, in tiles along x or y, 0 on it: no tile of the map is nearer,
        // and every one is less than that and a side away.
        var outside = Math.Max(Math.Max(-x, x - (Size - 1)), Math.Max(-y, y - (Size - 1)));
        outside = Math.Max(0, outside);
        // Ring by ring: a tile at ring r is at least r away, and at most r√2, so rings up to r√2 are searched before one is kept.
        var best = -1;
        var bestDistance = long.MaxValue;
        for (var ring = Math.Max(1, outside); ring < Size + outside; ring++)
        {
            if ((long)ring * ring > bestDistance)
                break;
            for (var ty = Math.Max(0, y - ring); ty <= Math.Min(Size - 1, y + ring); ty++)
            {
                if (Math.Abs(ty - y) == ring)
                {
                    // The ring's top or bottom row, whole, as far as the map goes.
                    for (var tx = Math.Max(0, x - ring); tx <= Math.Min(Size - 1, x + ring); tx++)
                        Nearer(moves, x, y, tx, ty, ref best, ref bestDistance);
                }
                else
                {
                    // Its other rows at its two ends only: inside was searched already.
                    if (x - ring >= 0 && x - ring < Size)
                        Nearer(moves, x, y, x - ring, ty, ref best, ref bestDistance);
                    if (x + ring >= 0 && x + ring < Size)
                        Nearer(moves, x, y, x + ring, ty, ref best, ref bestDistance);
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

    // Tile (tx, ty) of the map kept as the best when the kind at `moves` crosses it and it's nearer (x, y) than the
    // best so far, or as near and before it row by row.
    private void Nearer(int moves, int x, int y, int tx, int ty, ref int best, ref long bestDistance)
    {
        var index = (ty * Size) + tx;
        if (Terrains.Cost(moves, _tiles[index]) == 0)
            return;
        long dx = tx - x,
            dy = ty - y;
        var distance = (dx * dx) + (dy * dy);
        if (distance < bestDistance || (distance == bestDistance && index < best))
        {
            best = index;
            bestDistance = distance;
        }
    }

    // The tile a coordinate in milli-tiles is on along its axis, floored: below 0 off the map's start.
    private static int TileAlong(int milliTiles) =>
        milliTiles >= 0 ? milliTiles / TileSize : ((milliTiles + 1) / TileSize) - 1;
}
