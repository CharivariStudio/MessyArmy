using Loum.Authoring;
using Loum.Values;
using Messy.Game.Traits;

namespace Messy.Game.Tables;

/// <summary>
/// The data's buildings as the placement check reads them (decisions 497, 500 and 503): which can be built, and the
/// tiles each covers, numbered as <see cref="EntryIndex{TEntry}"/> numbers them. Made once from the data, so a check,
/// asked on every tile a pointer enters, reads neither the traits nor the grids' text. Read-only once made.
/// </summary>
internal sealed class BuildingIndices
{
    private readonly bool[] _constructible; // by number
    private readonly long[] _points; // by number: constructible.points, 0 without it
    private readonly IdQuota<FamilyEntry>?[] _families; // by number: constructible.requires.families, null for none

    // By number: its covered tiles from its center tile, none without a footprint.
    private readonly (int Dx, int Dy)[][] _tiles;

    // By number: what it blocks standing on its center tile's centre, its covered tiles' outline; null without a footprint.
    private readonly Shapes?[] _shapes;

    // By number: the rectangle of tiles its covered tiles fill, from its center tile; empty without a footprint.
    private readonly (int Dx, int Dy, int Width, int Height)[] _bounds;

    private BuildingIndices(
        EntryIndex<BuildingEntry> index,
        bool[] constructible,
        (int Dx, int Dy)[][] tiles,
        long[] points,
        IdQuota<FamilyEntry>?[] families
    )
    {
        Index = index;
        _constructible = constructible;
        _points = points;
        _tiles = tiles;
        _shapes = new Shapes?[tiles.Length];
        _bounds = new (int, int, int, int)[tiles.Length];
        var most = 1; // never an empty buffer, whatever the data
        for (var i = 0; i < tiles.Length; i++)
        {
            most = Math.Max(most, tiles[i].Length);
            if (tiles[i].Length == 0)
                continue;
            _shapes[i] = Outline(tiles[i]);
            _bounds[i] = Bounds(tiles[i]);
        }
        MostTiles = most;
        _families = families;
    }

    /// <summary>
    /// The buildings of <paramref name="data"/>, each as its traits hold it: its own, what it includes, its section's
    /// block and its <c>is</c> chain (decisions 285, 294 and 503).
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> is null.</exception>
    internal static BuildingIndices Of(GameData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var index = EntryIndex<BuildingEntry>.Of(data);
        var ids = data.Ids<BuildingEntry>(); // the index's order: number i is ids[i]
        var constructible = new bool[ids.Length];
        var tiles = new (int Dx, int Dy)[ids.Length][];
        var points = new long[ids.Length];
        var families = new IdQuota<FamilyEntry>?[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            var traits = data.Entry(ids[i]).Traits;
            constructible[i] = traits.Has<ConstructibleData>();
            // A constructible building always has one: `check` refuses it otherwise (decision 503).
            tiles[i] = traits.TryGet<FootprintData>(out var footprint) ? Offsets(footprint.Tiles) : [];
            if (traits.TryGet<ConstructibleData>(out var site))
                (points[i], families[i]) = (site.Points, site.Requires?.Families);
        }
        return new BuildingIndices(index, constructible, tiles, points, families);
    }

    /// <summary>
    /// A test's own buildings, numbered in the order given, each constructible or not, with its grid or none: no entry
    /// of the data, so a command's value names none of them (<see cref="EntryIndex{TEntry}.Own"/>); none takes points
    /// to build, built as it's placed, nor waits for families, a quota naming the data's.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="buildings"/> or a key is null.</exception>
    /// <exception cref="ArgumentException">
    /// A key is given twice, or a building is constructible with no grid, which decision 503 refuses.
    /// </exception>
    internal static BuildingIndices Own(params (string Key, bool Constructible, TileGrid? Grid)[] buildings)
    {
        ArgumentNullException.ThrowIfNull(buildings);
        var keys = new string[buildings.Length];
        var constructible = new bool[buildings.Length];
        var tiles = new (int Dx, int Dy)[buildings.Length][];
        var families = new IdQuota<FamilyEntry>?[buildings.Length];
        for (var i = 0; i < buildings.Length; i++)
        {
            if (buildings[i].Constructible && buildings[i].Grid is null)
            {
                throw new ArgumentException(
                    $"`{buildings[i].Key}` is constructible with no grid: decision 503 refuses it, give it one.",
                    nameof(buildings)
                );
            }
            keys[i] = buildings[i].Key;
            constructible[i] = buildings[i].Constructible;
            tiles[i] = buildings[i].Grid is { } grid ? Offsets(grid) : [];
        }
        return new BuildingIndices(
            EntryIndex<BuildingEntry>.Own(keys),
            constructible,
            tiles,
            new long[buildings.Length],
            families
        );
    }

    /// <summary>The buildings' numbers: a command's value, a key or a handle turned into the number the rest takes.</summary>
    internal EntryIndex<BuildingEntry> Index { get; }

    /// <summary>The most tiles a building covers, 1 at least: what a placement answer's buffer holds, sized once.</summary>
    internal int MostTiles { get; }

    /// <summary>
    /// True when the building numbered <paramref name="number"/> can be built: it holds <c>constructible</c>. False for a
    /// number that's no building's.
    /// </summary>
    internal bool Constructible(int number) => (uint)number < (uint)_constructible.Length && _constructible[number];

    /// <summary>
    /// The points a site of building <paramref name="number"/> takes to build, its <c>constructible.points</c>: 0 for
    /// one built as it's placed, without <c>constructible</c>, or for a number that's no building's.
    /// </summary>
    internal long Points(int number) => (uint)number < (uint)_points.Length ? _points[number] : 0;

    /// <summary>The families a site of building <paramref name="number"/> waits for before it starts (decision 502), or null for none.</summary>
    internal IdQuota<FamilyEntry>? Families(int number) =>
        (uint)number < (uint)_families.Length ? _families[number] : null;

    /// <summary>
    /// The tiles the building numbered <paramref name="number"/> covers, each from its center tile, the tile it stands
    /// on (decision 500): in tiles along the map's x and y, rows from the lowest y; for an even size, the center is the
    /// middle tile of lower x and of lower y. In a fixed order, row by row. None for a building with no footprint.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="number"/> is no building's: take it from <see cref="Index"/>.
    /// </exception>
    internal ReadOnlySpan<(int Dx, int Dy)> Tiles(int number) =>
        (uint)number < (uint)_tiles.Length
            ? _tiles[number]
            : throw new ArgumentOutOfRangeException(
                nameof(number),
                number,
                $"A building's number is 0 to {_tiles.Length - 1}: take it from Index, which gives -1 for none."
            );

    /// <summary>
    /// What the building numbered <paramref name="number"/> blocks standing on the centre of its center tile (decision
    /// 498): one shape whose rings are the outline of its covered tiles, in milli-tiles from that point, so every
    /// sub-tile of a covered tile is blocked and none of another's. The map places it as an object kind
    /// (<see cref="MessyObjects.BuildingKind"/>). Null for a building with no footprint, or a number that's no building's.
    /// </summary>
    internal Shapes? Shapes(int number) => (uint)number < (uint)_shapes.Length ? _shapes[number] : null;

    /// <summary>
    /// The rectangle of tiles holding the center tile and the covered tiles of the building numbered
    /// <paramref name="number"/>, its first tile from its center tile: what placing it edits of the map, its point and
    /// every tile it covers inside. Empty, 0 by 0, for a building with no footprint.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="number"/> is no building's: take it from <see cref="Index"/>.
    /// </exception>
    internal (int Dx, int Dy, int Width, int Height) Bounds(int number) =>
        (uint)number < (uint)_bounds.Length
            ? _bounds[number]
            : throw new ArgumentOutOfRangeException(
                nameof(number),
                number,
                $"A building's number is 0 to {_bounds.Length - 1}: take it from Index, which gives -1 for none."
            );

    // The rectangle `tiles` fill, its first tile from the center tile.
    private static (int Dx, int Dy, int Width, int Height) Bounds((int Dx, int Dy)[] tiles)
    {
        // From the center tile, which it stands on: its point is the object the routes are handed by the rectangle they
        // edit (decision 457), so the rectangle holds it, covered or not (decision 500 lets a grid leave it free).
        int left = 0,
            top = 0,
            right = 0,
            bottom = 0;
        foreach (var (dx, dy) in tiles)
        {
            (left, right) = (Math.Min(left, dx), Math.Max(right, dx));
            (top, bottom) = (Math.Min(top, dy), Math.Max(bottom, dy));
        }
        return (left, top, right - left + 1, bottom - top + 1);
    }

    // The outline of `tiles` as one shape (decision 498): each side of a covered tile that no covered tile shares is
    // an edge, chained into rings, straight runs joined. Inside by the even-odd rule, a ring round a free tile a hole,
    // so the shape covers the covered tiles whatever way the edges are chained; one outline, not a square a tile, so
    // a turn's wrap (decision 470) finds the building's own corners and none inside it. A corner (c, r) of the tiles,
    // c and r from the center tile's lower one, lies at (c × 1000 − 500, r × 1000 − 500) from the center tile's centre.
    private static Shapes Outline((int Dx, int Dy)[] tiles)
    {
        var covered = new HashSet<(int, int)>(tiles);
        var edges = new SortedDictionary<(int Y, int X), List<(int X, int Y)>>(); // from a corner, by row then column
        void Edge(int x0, int y0, int x1, int y1)
        {
            if (!edges.TryGetValue((y0, x0), out var to))
                edges[(y0, x0)] = to = [];
            to.Add((x1, y1));
        }
        foreach (var (x, y) in tiles)
        {
            if (!covered.Contains((x, y - 1)))
                Edge(x, y, x + 1, y);
            if (!covered.Contains((x + 1, y)))
                Edge(x + 1, y, x + 1, y + 1);
            if (!covered.Contains((x, y + 1)))
                Edge(x + 1, y + 1, x, y + 1);
            if (!covered.Contains((x - 1, y)))
                Edge(x, y + 1, x, y);
        }
        const int Half = Footprints.PerTile / 2;
        var rings = new List<IReadOnlyList<(int X, int Y)>>();
        while (edges.Count > 0)
        {
            // The lowest row's first corner, the same on every run: the first ring's is the outline's lowest corner, so the
            // first ring is the outer one, which MessyMap.Bends reads its holes against.
            var (startY, startX) = edges.Keys.AsValueEnumerable().First();
            var corners = new List<(int X, int Y)>();
            var at = (X: startX, Y: startY);
            do
            {
                corners.Add(at);
                var to = edges[(at.Y, at.X)];
                var next = to[0];
                to.RemoveAt(0);
                if (to.Count == 0)
                    edges.Remove((at.Y, at.X));
                at = next;
            } while (at != (startX, startY));
            var ring = new List<(int X, int Y)>();
            for (var i = 0; i < corners.Count; i++)
            {
                var (before, here, after) = (
                    corners[(i + corners.Count - 1) % corners.Count],
                    corners[i],
                    corners[(i + 1) % corners.Count]
                );
                var straight = (before.X == here.X && here.X == after.X) || (before.Y == here.Y && here.Y == after.Y);
                if (!straight)
                    ring.Add(((here.X * Footprints.PerTile) - Half, (here.Y * Footprints.PerTile) - Half));
            }
            rings.Add(ring);
        }
        return new Shapes([rings]);
    }

    // Decision 500: a grid's covered tiles from its center tile, column (w − 1) / 2 and row (h − 1) / 2 rounded down,
    // the first row the lowest y; row by row, then column by column, so the order is the same on every run.
    private static (int Dx, int Dy)[] Offsets(TileGrid grid)
    {
        var rows = grid.Rows;
        int height = rows.Count,
            width = rows[0].Length;
        int cx = (width - 1) / 2,
            cy = (height - 1) / 2;
        var offsets = new List<(int Dx, int Dy)>();
        for (var r = 0; r < height; r++)
        {
            for (var c = 0; c < width; c++)
            {
                if (rows[r][c] == TileGrid.Covered)
                    offsets.Add((c - cx, r - cy));
            }
        }
        return [.. offsets];
    }
}
