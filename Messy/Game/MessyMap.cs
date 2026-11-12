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
    /// The largest side the data's <c>map.size</c> can give, so the map's routes fit in a player's memory under
    /// either search (decision 433, <c>SystemSetup.Map</c>). JPSW's is the bound: a grid for each kind of movement,
    /// about 35 bytes a tile and 60 more for each search of it at once, the sim's path workers and one more for its
    /// own thread, each searching on a state of its own (decision 415); at 2,048 a side that's about 650 MB a kind
    /// at the default of one path worker, and 1.1 GB at three. The Mosaic's tables are a few bytes a tile and what
    /// its portals take, and a search's state is sized to a storage tile and the portals, never to the map.
    /// </summary>
    public const int MaxDataSize = 2_048;

    /// <summary>Milli-tiles in a tile.</summary>
    public const int TileSize = 1000;

    private readonly byte[] _tiles; // row by row: tile (x, y) at y * Size + x, each a terrain's place
    private readonly bool[] _crossable; // by kind of movement: whether it crosses some tile of the map (#108)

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
        var present = new bool[terrains.Count]; // which terrains the map has a tile of
        foreach (var tile in tiles)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(tile, terrains.Count, nameof(tiles));
            present[tile] = true;
        }
        Terrains = terrains;
        Size = size;
        _tiles = tiles;
        // Once, here: an order for a kind that crosses nothing is refused without a search of the whole map (#108).
        _crossable = new bool[terrains.Moves.Count];
        for (var moves = 0; moves < _crossable.Length; moves++)
        {
            for (var terrain = 0; terrain < present.Length; terrain++)
                _crossable[moves] |= present[terrain] && terrains.Cost(moves, terrain) != 0;
        }
    }

    /// <summary>
    /// True when the kind of movement at place <paramref name="moves"/> crosses some tile of the map: where an order
    /// for a unit of it can lead, and a unit of it stand. False for a place that's no kind's.
    /// </summary>
    internal bool Crossable(int moves) => (uint)moves < (uint)_crossable.Length && _crossable[moves];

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
        var keys = new long[walkable];
        var at = 0;
        for (var i = 0; i < _tiles.Length; i++)
        {
            if (AnyoneStands(i))
                keys[at++] = StartKey(i);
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
            starts[i] = Centre(TileOfKey(keys[i]));
        return starts;
    }

    // A tile any unit can stand on, by its distance to the centre tile, then its place row by row: one key each, so a
    // sort breaks every tie (D5), the nearest the centre first.
    private long StartKey(int tile)
    {
        var centre = Size / 2;
        long dx = (tile % Size) - centre,
            dy = (tile / Size) - centre;
        return (((dx * dx) + (dy * dy)) * _tiles.Length) + tile;
    }

    private int TileOfKey(long key) => (int)(key % _tiles.Length);

    private Position Centre(int tile) => Centre(tile % Size, tile / Size);

    /// <summary>
    /// Where a mobile unit spawned in play is placed among (#108): the centres of the two tiles any unit can stand on
    /// nearest the centre, by distance then row then column, as one starting unit's are drawn among
    /// (<see cref="Starts"/>); one when the map has one such tile, none when it has none, where such a unit stays
    /// nowhere. Found in one pass, no sort: a start sorts every such tile, once.
    /// </summary>
    internal Position[] SpawnPlaces()
    {
        long first = long.MaxValue,
            second = long.MaxValue;
        for (var i = 0; i < _tiles.Length; i++)
        {
            if (!AnyoneStands(i))
                continue;
            var key = StartKey(i);
            if (key < first)
                (first, second) = (key, first);
            else if (key < second)
                second = key;
        }
        return first == long.MaxValue ? []
            : second == long.MaxValue ? [Centre(TileOfKey(first))]
            : [Centre(TileOfKey(first)), Centre(TileOfKey(second))];
    }

    /// <summary>The centre point of tile <c>(x, y)</c>, in milli-tiles.</summary>
    public static Position Centre(int x, int y) =>
        new((x * TileSize) + (TileSize / 2), (y * TileSize) + (TileSize / 2));

    /// <summary>The place row by row of the tile <paramref name="point"/> is on, which is on the map.</summary>
    internal int TileOf(Position point) => ((point.Y / TileSize) * Size) + (point.X / TileSize);

    /// <summary>
    /// What crossing each tile costs the kind of movement at place <paramref name="moves"/> (decision 425), row by
    /// row, 0 for a tile it can't cross: a presenter's overlay, and a test's reference.
    /// </summary>
    internal byte[] Costs(int moves)
    {
        var costs = new byte[_tiles.Length];
        for (var i = 0; i < costs.Length; i++)
            costs[i] = (byte)Terrains.Cost(moves, _tiles[i]);
        return costs;
    }

    /// <summary>
    /// What the map's routes are made from (decision 429, <c>SystemSetup.Map</c>): what crossing each tile costs
    /// each kind of movement, a kind's tiles after another's in <see cref="MessyTerrains.Moves"/>' order, each
    /// kind's row by row; 0 for a tile it can't cross, and on every tile for a kind no unit moves by, which then
    /// costs the routes next to nothing.
    /// </summary>
    internal byte[] Costs()
    {
        var kinds = Terrains.Moves.Count;
        var costs = new byte[(long)kinds * _tiles.Length];
        for (var moves = 0; moves < kinds; moves++)
        {
            if (!Terrains.Used(moves))
                continue;
            var first = (long)moves * _tiles.Length;
            for (var i = 0; i < _tiles.Length; i++)
                costs[first + i] = (byte)Terrains.Cost(moves, _tiles[i]);
        }
        return costs;
    }

    /// <summary>
    /// Where a unit moving by the kind at place <paramref name="moves"/>, sent to <paramref name="point"/>, goes
    /// (decision 374, "Exact destinations"; decision 416's note, #108): the point itself on a tile of the map it can
    /// cross; anywhere else, the nearest point of the tile it can cross whose nearest point is nearest the point, in
    /// milli-tiles, ties to the lower row, then the lower column. So a click at x = 10.999 on a blocked tile 10 goes
    /// to tile 11, a milli-tile away, not to tile 9. Null when it can cross no tile. The point may be off the map,
    /// where a load onto a smaller one leaves a unit (<see cref="Walking.Repair"/>).
    /// </summary>
    internal Position? Reachable(int moves, Position point)
    {
        if (!Crossable(moves))
            return null; // nowhere to go, known at once: no search of the whole map for each order
        int x = TileAlong(point.X),
            y = TileAlong(point.Y);
        if (Holds(point) && Terrains.Cost(moves, _tiles[(y * Size) + x]) != 0)
            return point;
        // How far outside the map the point's tile is, in tiles along x or y, 0 on it: no tile of the map is nearer,
        // and every one is less than that and a side away.
        var outside = Math.Max(Math.Max(-x, x - (Size - 1)), Math.Max(-y, y - (Size - 1)));
        outside = Math.Max(0, outside);
        // Ring by ring round the point's tile: a tile at ring r is r tiles away along one axis at least, so its
        // nearest point is r − 1 tiles and a milli-tile off at the least, and once that's past the best found, no
        // later ring beats it.
        var best = -1;
        var bestDistance = long.MaxValue;
        for (var ring = Math.Max(1, outside); ring < Size + outside; ring++)
        {
            var least = ((long)(ring - 1) * TileSize) + 1;
            if (least * least > bestDistance)
                break;
            for (var ty = Math.Max(0, y - ring); ty <= Math.Min(Size - 1, y + ring); ty++)
            {
                if (Math.Abs(ty - y) == ring)
                {
                    // The ring's top or bottom row, whole, as far as the map goes.
                    for (var tx = Math.Max(0, x - ring); tx <= Math.Min(Size - 1, x + ring); tx++)
                        Nearer(moves, point, tx, ty, ref best, ref bestDistance);
                }
                else
                {
                    // Its other rows at its two ends only: inside was searched already.
                    if (x - ring >= 0 && x - ring < Size)
                        Nearer(moves, point, x - ring, ty, ref best, ref bestDistance);
                    if (x + ring >= 0 && x + ring < Size)
                        Nearer(moves, point, x + ring, ty, ref best, ref bestDistance);
                }
            }
        }
        return best < 0 ? null : NearestPoint(best, point);
    }

    // The point of tile `tile` nearest `point`: each coordinate held within the tile's milli-tiles.
    private Position NearestPoint(int tile, Position point)
    {
        int x = tile % Size,
            y = tile / Size;
        return new Position(
            Math.Clamp(point.X, x * TileSize, (x * TileSize) + TileSize - 1),
            Math.Clamp(point.Y, y * TileSize, (y * TileSize) + TileSize - 1)
        );
    }

    // Tile (tx, ty) of the map kept as the best when the kind at `moves` crosses it and its nearest point is nearer
    // `point` than the best so far's, in milli-tiles, or as near and before it row by row.
    private void Nearer(int moves, Position point, int tx, int ty, ref int best, ref long bestDistance)
    {
        var index = (ty * Size) + tx;
        if (Terrains.Cost(moves, _tiles[index]) == 0)
            return;
        var nearest = NearestPoint(index, point);
        long dx = (long)nearest.X - point.X,
            dy = (long)nearest.Y - point.Y;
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
