namespace Loum.Values;

/// <summary>
/// A tile from another, in whole tiles (decision 437): where a footprint's first tile is, from its element's own,
/// <c>[0, 0]</c> the element's tile, <c>[-1, 0]</c> the one before it along x. Written <c>[x, y]</c>.
/// </summary>
/// <param name="X">Tiles along the map's x.</param>
/// <param name="Y">Tiles along the map's y.</param>
public readonly record struct TileOffset(int X, int Y);

/// <summary>
/// The sub-tiles a block of tiles has blocked (decision 437): a 4×4 mask a tile, <see cref="Width"/> tiles a row and
/// <see cref="Height"/> rows. A mask's bit <c>4 × sy + sx</c> is the sub-tile <c>sx</c> along x and <c>sy</c> along
/// y, from the tile's corner at its lowest x and y; it's blocked when set. Written in the data as rows of sub-tiles,
/// <see cref="Blocked"/> or <see cref="Free"/>, four a tile (<see cref="ToRows"/>, <see cref="FromRows"/>), so a diff
/// of the data reads. Never changed once made.
/// </summary>
public sealed class TileMasks : IEquatable<TileMasks>
{
    /// <summary>Sub-tiles a side of a tile.</summary>
    public const int SubTiles = 4;

    /// <summary>The most tiles a side a block holds: what one element covers at most.</summary>
    public const int MaxSide = 16;

    /// <summary>A blocked sub-tile, in a row of text.</summary>
    public const char Blocked = 'x';

    /// <summary>A free sub-tile, in a row of text.</summary>
    public const char Free = '.';

    private readonly ushort[] _masks;

    /// <summary>A block of <paramref name="width"/> by <paramref name="height"/> tiles, its masks row by row.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A side isn't 1 to <see cref="MaxSide"/>, or the masks aren't one a tile.</exception>
    public TileMasks(int width, int height, ReadOnlySpan<ushort> masks)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, MaxSide);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, MaxSide);
        ArgumentOutOfRangeException.ThrowIfNotEqual(masks.Length, width * height, nameof(masks));
        Width = width;
        Height = height;
        _masks = masks.ToArray();
    }

    /// <summary>Tiles a row.</summary>
    public int Width { get; }

    /// <summary>Rows of tiles.</summary>
    public int Height { get; }

    /// <summary>Every tile's mask, row by row: tile <c>(x, y)</c> at <c>y × Width + x</c>.</summary>
    public ReadOnlySpan<ushort> Masks => _masks;

    /// <summary>Tile <c>(x, y)</c>'s mask, from the block's first tile; 0 off the block.</summary>
    public ushort this[int x, int y] =>
        (uint)x < (uint)Width && (uint)y < (uint)Height ? _masks[(y * Width) + x] : (ushort)0;

    /// <summary>True when no sub-tile is blocked.</summary>
    public bool Empty => _masks.AsSpan().IndexOfAnyExcept((ushort)0) < 0;

    /// <summary>The bit of sub-tile <c>(sx, sy)</c> in a tile's mask, each 0 to 3.</summary>
    public static ushort Bit(int sx, int sy) => (ushort)(1 << ((sy * SubTiles) + sx));

    /// <summary>
    /// The block as rows of text, the first row the sub-tiles of lowest y: <see cref="SubTiles"/> characters a tile
    /// along a row and as many rows a tile, each <see cref="Blocked"/> or <see cref="Free"/>.
    /// </summary>
    public string[] ToRows()
    {
        var rows = new string[Height * SubTiles];
        var row = new char[Width * SubTiles];
        for (var y = 0; y < rows.Length; y++)
        {
            for (var x = 0; x < row.Length; x++)
            {
                var mask = this[x / SubTiles, y / SubTiles];
                row[x] = (mask & Bit(x % SubTiles, y % SubTiles)) != 0 ? Blocked : Free;
            }
            rows[y] = new string(row);
        }
        return rows;
    }

    /// <summary>
    /// The block <paramref name="rows"/> write, as <see cref="ToRows"/> gives them; null when they aren't such rows,
    /// <paramref name="problem"/> then saying why, for a designer, after the field's name: "has 3 rows: ...".
    /// </summary>
    public static TileMasks? FromRows(IReadOnlyList<string> rows, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(rows);
        problem = null;
        if (rows.Count == 0 || rows.Count % SubTiles != 0 || rows.Count > MaxSide * SubTiles)
        {
            problem =
                $"has {rows.Count} rows: write {SubTiles} rows of sub-tiles a tile, from 1 to {MaxSide} tiles, so {SubTiles} to {MaxSide * SubTiles} rows.";
            return null;
        }
        var width = rows[0].Length;
        if (width == 0 || width % SubTiles != 0 || width > MaxSide * SubTiles)
        {
            problem =
                $"has rows {width} sub-tiles long: write {SubTiles} sub-tiles a tile, from 1 to {MaxSide} tiles, so {SubTiles} to {MaxSide * SubTiles}.";
            return null;
        }
        var masks = new ushort[width / SubTiles * (rows.Count / SubTiles)];
        for (var y = 0; y < rows.Count; y++)
        {
            var row = rows[y];
            if (row.Length != width)
            {
                problem =
                    $"has row {y + 1} {row.Length} sub-tiles long where the first is {width}: write every row as long.";
                return null;
            }
            for (var x = 0; x < width; x++)
            {
                if (row[x] == Free)
                    continue;
                if (row[x] != Blocked)
                {
                    problem =
                        $"has `{row[x]}` in row {y + 1}: write each sub-tile `{Blocked}`, blocked, or `{Free}`, free.";
                    return null;
                }
                masks[(y / SubTiles * (width / SubTiles)) + (x / SubTiles)] |= Bit(x % SubTiles, y % SubTiles);
            }
        }
        return new TileMasks(width / SubTiles, rows.Count / SubTiles, masks);
    }

    /// <summary>The block <paramref name="rows"/> write, as <see cref="FromRows"/> reads them: what the bake writes.</summary>
    /// <exception cref="ArgumentException">They aren't such rows.</exception>
    public static TileMasks Of(params string[] rows) =>
        FromRows(rows, out var problem) ?? throw new ArgumentException($"The block {problem}", nameof(rows));

    /// <inheritdoc/>
    public bool Equals(TileMasks? other) =>
        other is not null
        && Width == other.Width
        && Height == other.Height
        && _masks.AsSpan().SequenceEqual(other._masks);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as TileMasks);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Width);
        hash.Add(Height);
        foreach (var mask in _masks)
            hash.Add(mask);
        return hash.ToHashCode();
    }
}

/// <summary>
/// What an element of the map blocks (decision 437): the sub-tiles of the tiles its shape touches, a 4×4 mask a tile,
/// placed from its own tile. Made from the artist's collision shape by <c>Loum.Presentation.Footprints.Of</c> and
/// written into the data as the element's <c>footprint</c>: the sim reads the data, never an engine.
/// </summary>
/// <param name="From">The block's first tile, from the element's own.</param>
/// <param name="Masks">The block's masks.</param>
public sealed record Footprint(TileOffset From, TileMasks Masks)
{
    /// <summary>
    /// The mask of tile <c>(x, y)</c>, from the element's own tile, <c>(0, 0)</c> being it: 0 for a tile the
    /// footprint doesn't touch.
    /// </summary>
    public ushort Mask(int x, int y) => Masks[x - From.X, y - From.Y];
}
