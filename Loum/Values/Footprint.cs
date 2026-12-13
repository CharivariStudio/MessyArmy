namespace Loum.Values;

/// <summary>
/// A tile counted from another, in whole tiles, written <c>[x, y]</c>: where a footprint's first tile is. For the
/// footprint the data keeps, it counts from the tile its element stands at the centre of (<c>[0, 0]</c> that tile,
/// <c>[-1, 0]</c> the one before it along x); for an element placed on the map, it's a tile of the map.
/// </summary>
/// <remarks>Decisions 437 and 444.</remarks>
/// <param name="X">Tiles along the map's x.</param>
/// <param name="Y">Tiles along the map's y.</param>
public readonly record struct TileOffset(int X, int Y);

/// <summary>
/// Which sub-tiles of a block of tiles are blocked: each tile cut into <see cref="SubTiles"/> sub-tiles a side, as the
/// game's data sets it (<c>map: { sub_tiles: 5 }</c> for Messy), so a mask of as many bits squared a tile,
/// <see cref="Width"/> tiles a row and <see cref="Height"/> rows. A mask's bit <c>N × sy + sx</c> is the sub-tile
/// <c>sx</c> along x and <c>sy</c> along y, from the tile's corner at its lowest x and y; it's blocked when set
/// (<see cref="Bit"/>). Written as rows of sub-tiles, <see cref="Blocked"/> or <see cref="Free"/>, N a tile
/// (<see cref="ToRows"/>, <see cref="FromRows"/>), so a diff of the data reads. Never changed once made; two are equal
/// when their sub-tiles, sizes and masks are.
/// </summary>
/// <remarks>Decisions 437 and 445.</remarks>
public sealed class TileMasks : IEquatable<TileMasks>
{
    /// <summary>The most tiles a side a block holds: what one element covers at most.</summary>
    public const int MaxSide = 16;

    /// <summary>A blocked sub-tile, in a row of text.</summary>
    public const char Blocked = 'x';

    /// <summary>A free sub-tile, in a row of text.</summary>
    public const char Free = '.';

    // Decision 445: a sub-tile a whole number of milli-tiles, a tile's mask within 64 bits.
    private static readonly int[] AllowedSides = [2, 4, 5, 8];

    private readonly ulong[] _masks;

    /// <summary>
    /// A block of <paramref name="width"/> by <paramref name="height"/> tiles, each cut into <paramref name="subTiles"/>
    /// a side, its masks row by row, copied.
    /// </summary>
    /// <param name="subTiles">Sub-tiles a side of each tile: one of <see cref="Sides"/>.</param>
    /// <param name="width">Tiles a row, 1 to <see cref="MaxSide"/>.</param>
    /// <param name="height">Rows of tiles, 1 to <see cref="MaxSide"/>.</param>
    /// <param name="masks">Each tile's mask, row by row: tile <c>(x, y)</c> at <c>y × width + x</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="subTiles"/> isn't one of <see cref="Sides"/>, a side isn't 1 to <see cref="MaxSide"/>, the masks
    /// aren't one a tile, or one has a bit past the tile's sub-tiles.
    /// </exception>
    public TileMasks(int subTiles, int width, int height, ReadOnlySpan<ulong> masks)
    {
        ThrowIfNoSide(subTiles);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, MaxSide);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, MaxSide);
        ArgumentOutOfRangeException.ThrowIfNotEqual(masks.Length, width * height, nameof(masks));
        var all = All(subTiles);
        foreach (var mask in masks)
        {
            if ((mask & ~all) != 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(masks),
                    mask,
                    $"A tile of {subTiles} sub-tiles a side has {subTiles * subTiles} bits."
                );
            }
        }
        SubTiles = subTiles;
        Width = width;
        Height = height;
        _masks = masks.ToArray();
    }

    /// <summary>
    /// The sub-tiles a side a tile may be cut into: 2, 4, 5 and 8, so a sub-tile is a whole number of milli-tiles and
    /// a tile's mask fits in 64 bits.
    /// </summary>
    /// <remarks>Decision 445.</remarks>
    public static ReadOnlySpan<int> Sides => AllowedSides;

    /// <summary>True when a tile may be cut into <paramref name="subTiles"/> a side: one of <see cref="Sides"/>.</summary>
    /// <param name="subTiles">The sub-tiles a side, as the data gives them.</param>
    public static bool IsSide(long subTiles) =>
        subTiles is > 0 and <= 8 && AllowedSides.AsSpan().Contains((int)subTiles);

    /// <summary>The sides allowed, said for a designer: "2, 4, 5 or 8".</summary>
    public static string SidesSaid { get; } = $"{string.Join(", ", AllowedSides[..^1])} or {AllowedSides[^1]}";

    /// <summary>Refuses a number of sub-tiles a side that isn't one of <see cref="Sides"/>.</summary>
    /// <param name="subTiles">The sub-tiles a side to check.</param>
    /// <param name="name">The argument's name the exception gives; null for <c>subTiles</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="subTiles"/> isn't one of <see cref="Sides"/>.
    /// </exception>
    public static void ThrowIfNoSide(int subTiles, string? name = null)
    {
        if (!IsSide(subTiles))
        {
            throw new ArgumentOutOfRangeException(
                name ?? nameof(subTiles),
                subTiles,
                $"A tile is cut into {SidesSaid} sub-tiles a side (decision 445)."
            );
        }
    }

    /// <summary>Sub-tiles a side of each tile.</summary>
    public int SubTiles { get; }

    /// <summary>Tiles a row.</summary>
    public int Width { get; }

    /// <summary>Rows of tiles.</summary>
    public int Height { get; }

    /// <summary>Every tile's mask, row by row: tile <c>(x, y)</c> at <c>y × Width + x</c>.</summary>
    public ReadOnlySpan<ulong> Masks => _masks;

    /// <summary>Tile <c>(x, y)</c>'s mask, counted from the block's first tile; 0 off the block.</summary>
    /// <param name="x">The tile along x, from 0.</param>
    /// <param name="y">The tile along y, from 0.</param>
    public ulong this[int x, int y] => (uint)x < (uint)Width && (uint)y < (uint)Height ? _masks[(y * Width) + x] : 0UL;

    /// <summary>True when no sub-tile is blocked.</summary>
    public bool Empty => _masks.AsSpan().IndexOfAnyExcept(0UL) < 0;

    /// <summary>
    /// The bit of sub-tile <c>(sx, sy)</c> in the mask of a tile cut into <paramref name="subTiles"/> a side: test a
    /// mask against it to know whether that sub-tile is blocked.
    /// </summary>
    /// <param name="subTiles">Sub-tiles a side of the tile, N.</param>
    /// <param name="sx">The sub-tile along x, 0 to N − 1.</param>
    /// <param name="sy">The sub-tile along y, 0 to N − 1.</param>
    public static ulong Bit(int subTiles, int sx, int sy) => 1UL << ((sy * subTiles) + sx);

    /// <summary>
    /// Every bit of a tile cut into <paramref name="subTiles"/> a side: the mask of a tile blocked whole.
    /// </summary>
    /// <param name="subTiles">Sub-tiles a side of the tile.</param>
    public static ulong All(int subTiles) =>
        subTiles * subTiles >= 64 ? ulong.MaxValue : (1UL << (subTiles * subTiles)) - 1;

    /// <summary>
    /// The block as rows of text, the first row the sub-tiles of lowest y: <see cref="SubTiles"/> characters a tile
    /// along a row and as many rows a tile, each <see cref="Blocked"/> or <see cref="Free"/>.
    /// </summary>
    public string[] ToRows()
    {
        var n = SubTiles;
        var rows = new string[Height * n];
        var row = new char[Width * n];
        for (var y = 0; y < rows.Length; y++)
        {
            for (var x = 0; x < row.Length; x++)
            {
                var mask = this[x / n, y / n];
                row[x] = (mask & Bit(n, x % n, y % n)) != 0 ? Blocked : Free;
            }
            rows[y] = new string(row);
        }
        return rows;
    }

    /// <summary>
    /// The block <paramref name="rows"/> write, as <see cref="ToRows"/> gives them, each tile cut into
    /// <paramref name="subTiles"/> a side; null when they aren't such rows, <paramref name="problem"/> then saying why.
    /// </summary>
    /// <param name="subTiles">Sub-tiles a side of each tile: one of <see cref="Sides"/>.</param>
    /// <param name="rows">The rows, the first of lowest y, each <see cref="Blocked"/> or <see cref="Free"/>.</param>
    /// <param name="problem">
    /// Null when they're such rows; otherwise why not, for a designer, to follow the field's name: "has 3 rows: ...".
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="subTiles"/> isn't one of <see cref="Sides"/>.
    /// </exception>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> or one of them is null.</exception>
    public static TileMasks? FromRows(int subTiles, IReadOnlyList<string> rows, out string? problem)
    {
        ThrowIfNoSide(subTiles);
        RowsLegend.ThrowIfNull(rows);
        var n = subTiles;
        problem = null;
        if (rows.Count == 0 || rows.Count % n != 0 || rows.Count > MaxSide * n)
        {
            problem =
                $"has {rows.Count} rows: write {n} rows of sub-tiles a tile, from 1 to {MaxSide} tiles, so {n} to {MaxSide * n} rows.";
            return null;
        }
        var width = rows[0].Length;
        if (width == 0 || width % n != 0 || width > MaxSide * n)
        {
            problem =
                $"has rows {width} sub-tiles long: write {n} sub-tiles a tile, from 1 to {MaxSide} tiles, so {n} to {MaxSide * n}.";
            return null;
        }
        var masks = new ulong[width / n * (rows.Count / n)];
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
                masks[(y / n * (width / n)) + (x / n)] |= Bit(n, x % n, y % n);
            }
        }
        return new TileMasks(n, width / n, rows.Count / n, masks);
    }

    /// <summary>
    /// The block <paramref name="rows"/> write, as <see cref="FromRows"/> reads them, for a block written out in code:
    /// <c>TileMasks.Of(2, "x.", "..")</c> is one tile with its first sub-tile blocked.
    /// </summary>
    /// <param name="subTiles">Sub-tiles a side of each tile: one of <see cref="Sides"/>.</param>
    /// <param name="rows">The rows, the first of lowest y, each <see cref="Blocked"/> or <see cref="Free"/>.</param>
    /// <exception cref="ArgumentException">They aren't such rows.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="subTiles"/> isn't one of <see cref="Sides"/>.
    /// </exception>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> or one of them is null.</exception>
    public static TileMasks Of(int subTiles, params string[] rows) =>
        FromRows(subTiles, rows, out var problem) ?? throw new ArgumentException($"The block {problem}", nameof(rows));

    /// <summary>Whether <paramref name="other"/> is the same block: the same sub-tiles, size and masks.</summary>
    /// <param name="other">The block to compare with.</param>
    public bool Equals(TileMasks? other) =>
        other is not null
        && SubTiles == other.SubTiles
        && Width == other.Width
        && Height == other.Height
        && _masks.AsSpan().SequenceEqual(other._masks);

    /// <summary>Whether <paramref name="obj"/> is a <see cref="TileMasks"/> of the same block.</summary>
    /// <param name="obj">The object to compare with.</param>
    public override bool Equals(object? obj) => Equals(obj as TileMasks);

    /// <summary>A hash of the block's sub-tiles, size and masks, the same for two equal blocks.</summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(SubTiles);
        hash.Add(Width);
        hash.Add(Height);
        foreach (var mask in _masks)
            hash.Add(mask);
        return hash.ToHashCode();
    }
}

/// <summary>
/// The legend of a grid written as rows of text (<see cref="TileRows"/>, <see cref="TileGrid"/>): each row a line of
/// one character a <paramref name="Cell"/>, <paramref name="On"/> or <paramref name="Off"/>, every one as long, at
/// least one. One reading and one set of messages for both, each grid giving its own words.
/// </summary>
/// <param name="Cell">What one character is, for the messages: <c>sub-tile</c>, <c>tile</c>.</param>
/// <param name="On">The character of a cell the grid holds: <c>x</c>, <c>#</c>.</param>
/// <param name="OnWord">What <paramref name="On"/> means: <c>blocked</c>, <c>covered</c>.</param>
/// <param name="Off">The character of a cell it doesn't: <c>.</c>.</param>
/// <param name="OffWord">What <paramref name="Off"/> means: <c>free</c>.</param>
/// <param name="EmptyRow">
/// Why a row can read as nothing, said to the designer, or null: YAML reads a <c>#</c> after a space as a comment, so
/// <c>- ##</c> is an empty row unless quoted.
/// </param>
internal readonly record struct RowsLegend(
    string Cell,
    char On,
    string OnWord,
    char Off,
    string OffWord,
    string? EmptyRow = null
)
{
    /// <summary>
    /// Null when <paramref name="rows"/> are such rows; otherwise why not, for a designer, after the field's name:
    /// "has row 2 3 sub-tiles long ...".
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> or one of them is null.</exception>
    internal string? Problem(IReadOnlyList<string> rows)
    {
        ThrowIfNull(rows);
        if (rows.Count == 0 || rows[0].Length == 0)
            return $"has no {Cell}: write a row of {Cell}s at least.";
        for (var y = 0; y < rows.Count; y++)
        {
            var row = rows[y];
            if (row.Length != rows[0].Length)
            {
                return $"has row {y + 1} {Cells(row.Length)} long where the first is {rows[0].Length}: write every row as long.";
            }
            foreach (var at in row)
            {
                if (at != On && at != Off)
                    return $"has `{at}` in row {y + 1}: write each {Cell} `{On}`, {OnWord}, or `{Off}`, {OffWord}.";
            }
        }
        return null;
    }

    /// <summary>Refuses <paramref name="rows"/> when it, or one of its rows, is null.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> or one of them is null.</exception>
    internal static void ThrowIfNull(IReadOnlyList<string> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var row in rows)
            ArgumentNullException.ThrowIfNull(row, nameof(rows));
    }

    /// <summary><paramref name="count"/> cells, for a message: "1 tile", "3 tiles".</summary>
    internal string Cells(int count) => count == 1 ? $"1 {Cell}" : $"{count} {Cell}s";

    /// <summary>True when two grids hold the same rows, compared ordinally.</summary>
    internal static bool Same(string[] rows, string[] other) => rows.AsSpan().SequenceEqual(other);

    /// <summary>A hash of <paramref name="rows"/>, equal for equal rows.</summary>
    internal static int Hash(string[] rows)
    {
        var hash = new HashCode();
        foreach (var row in rows)
            hash.Add(row, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

/// <summary>
/// A grid the data writes as rows of text, as its field reads it (<c>TextRowsField</c> in Loum.Authoring): its words
/// and its own reading, beyond <see cref="RowsLegend.Problem"/>.
/// </summary>
/// <typeparam name="TSelf">The grid itself.</typeparam>
internal interface ITextRows<TSelf>
    where TSelf : class, ITextRows<TSelf>
{
    /// <summary>Its characters and the words its messages use.</summary>
    static abstract RowsLegend Legend { get; }

    /// <summary>The rows, the first of lowest y.</summary>
    IReadOnlyList<string> Rows { get; }

    /// <summary>
    /// The grid <paramref name="rows"/> are; null when they aren't one, <paramref name="problem"/> saying why.
    /// </summary>
    static abstract TSelf? FromRows(IReadOnlyList<string> rows, out string? problem);
}

/// <summary>
/// Rows of sub-tiles as the data writes them: each a line of <see cref="TileMasks.Blocked"/> and
/// <see cref="TileMasks.Free"/>, every one as long, at least one. What a footprint's shapes block standing at a tile's
/// centre, kept beside them in the data for a readable diff. How many sub-tiles a tile has is the map's, so the tiles
/// the rows make are read against it (<see cref="TileMasks.FromRows"/>), never here. Never changed once made; two are
/// equal when their rows are.
/// </summary>
/// <remarks>Decision 444.</remarks>
public sealed class TileRows : IEquatable<TileRows>, ITextRows<TileRows>
{
    private static readonly RowsLegend Legend = new("sub-tile", TileMasks.Blocked, "blocked", TileMasks.Free, "free");

    private readonly string[] _rows;

    private TileRows(string[] rows)
    {
        _rows = rows;
        Rows = Array.AsReadOnly(rows);
    }

    static RowsLegend ITextRows<TileRows>.Legend => Legend;

    /// <summary>The rows, the first of lowest y.</summary>
    public IReadOnlyList<string> Rows { get; }

    /// <summary>
    /// The rows <paramref name="rows"/> are; null when they aren't such rows, <paramref name="problem"/> then saying
    /// why.
    /// </summary>
    /// <param name="rows">The rows, the first of lowest y.</param>
    /// <param name="problem">
    /// Null when they're such rows; otherwise why not, for a designer, to follow the field's name: "has row 2 3
    /// sub-tiles long ...".
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> or one of them is null.</exception>
    public static TileRows? FromRows(IReadOnlyList<string> rows, out string? problem)
    {
        problem = Legend.Problem(rows);
        return problem is null ? new TileRows([.. rows]) : null;
    }

    /// <summary>
    /// The rows <paramref name="rows"/> are, as <see cref="FromRows"/> reads them: what the baked content calls.
    /// </summary>
    /// <param name="rows">The rows, the first of lowest y.</param>
    /// <exception cref="ArgumentException">They aren't such rows.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> or one of them is null.</exception>
    public static TileRows Of(params string[] rows) =>
        FromRows(rows, out var problem) ?? throw new ArgumentException($"The block {problem}", nameof(rows));

    /// <summary>The rows of <paramref name="masks"/>, as <see cref="TileMasks.ToRows"/> writes them.</summary>
    /// <param name="masks">The block to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="masks"/> is null.</exception>
    public static TileRows Of(TileMasks masks)
    {
        ArgumentNullException.ThrowIfNull(masks);
        return new TileRows(masks.ToRows());
    }

    /// <summary>Whether <paramref name="other"/> holds the same rows, compared ordinally.</summary>
    /// <param name="other">The rows to compare with.</param>
    public bool Equals(TileRows? other) => other is not null && RowsLegend.Same(_rows, other._rows);

    /// <summary>Whether <paramref name="obj"/> is a <see cref="TileRows"/> holding the same rows.</summary>
    /// <param name="obj">The object to compare with.</param>
    public override bool Equals(object? obj) => Equals(obj as TileRows);

    /// <summary>A hash of the rows, the same for two equal <see cref="TileRows"/>.</summary>
    public override int GetHashCode() => RowsLegend.Hash(_rows);

    /// <summary>The rows on one line, a space between two: <c>xx... xx...</c>.</summary>
    public override string ToString() => string.Join(' ', _rows);
}

/// <summary>
/// A footprint drawn as whole tiles (decision 500), as a building's data writes it: rows of tiles, each
/// <see cref="Covered"/> or <see cref="Free"/>, every one as long, at least one tile covered and at most
/// <see cref="MaxSide"/> a side. A tile left free is no part of it: not blocked, not checked when placed. The rows are
/// read from the lowest y, as <see cref="TileRows"/>' are; where it stands, its centre tile, is the game's. Never
/// changed once made.
/// </summary>
public sealed class TileGrid : IEquatable<TileGrid>, ITextRows<TileGrid>
{
    /// <summary>A tile the footprint covers, in a row of text.</summary>
    public const char Covered = '#';

    /// <summary>A tile that is no part of it, in a row of text.</summary>
    public const char Free = '.';

    /// <summary>
    /// The most tiles a side, its free ones among them: a grid spans its tiles whole, under
    /// <see cref="Footprints.MaxSpan"/> as a map object's shapes do (decisions 446 and 500), so 14.
    /// </summary>
    public const int MaxSide = (Footprints.MaxSpan - 1) / Footprints.PerTile;

    private static readonly RowsLegend Legend = new(
        "tile",
        Covered,
        "covered",
        Free,
        "free",
        $"quote each row, `\"{Covered}{Free}\"`: YAML reads a `{Covered}` after a space as a comment"
    );

    private readonly string[] _rows;

    private TileGrid(string[] rows)
    {
        _rows = rows;
        Rows = Array.AsReadOnly(rows);
    }

    static RowsLegend ITextRows<TileGrid>.Legend => Legend;

    /// <summary>The rows, the first of lowest y.</summary>
    public IReadOnlyList<string> Rows { get; }

    /// <summary>
    /// The grid <paramref name="rows"/> are; null when they aren't one, <paramref name="problem"/> then saying why, for
    /// a designer, after the field's name: "has row 2 3 tiles long ...", "covers no tile ...".
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> or one of them is null.</exception>
    public static TileGrid? FromRows(IReadOnlyList<string> rows, out string? problem)
    {
        problem = Legend.Problem(rows) ?? FootprintProblem(rows);
        return problem is null ? new TileGrid([.. rows]) : null;
    }

    /// <summary>The grid <paramref name="rows"/> are, as <see cref="FromRows"/> reads them: what the bake writes.</summary>
    /// <exception cref="ArgumentException">They aren't one.</exception>
    public static TileGrid Of(params string[] rows) =>
        FromRows(rows, out var problem) ?? throw new ArgumentException($"The grid {problem}", nameof(rows));

    /// <inheritdoc/>
    public bool Equals(TileGrid? other) => other is not null && RowsLegend.Same(_rows, other._rows);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as TileGrid);

    /// <inheritdoc/>
    public override int GetHashCode() => RowsLegend.Hash(_rows);

    /// <inheritdoc/>
    public override string ToString() => string.Join(' ', _rows);

    // What rows already read as rows still need to be a footprint (decision 500): no more than MaxSide a side, and a
    // tile covered.
    private static string? FootprintProblem(IReadOnlyList<string> rows)
    {
        if (rows.Count > MaxSide || rows[0].Length > MaxSide)
        {
            return $"is {Legend.Cells(rows[0].Length)} wide and {rows.Count} high: write at most {MaxSide} each way, its `{Free}` tiles among them.";
        }
        foreach (var row in rows)
        {
            if (row.Contains(Covered, StringComparison.Ordinal))
                return null;
        }
        return $"covers no tile: write `{Covered}` on the tiles it covers.";
    }
}

/// <summary>
/// What an element of the map blocks where it stands: the block round the tiles it cuts into their sub-tiles
/// (<see cref="Cuts"/>), those with a sub-tile blocked and those whose centre a shape covers, from its first tile
/// (<see cref="From"/>), each tile's blocked sub-tiles a mask (<see cref="Masks"/>). A tile a shape only grazes,
/// covering no centre, isn't cut. Made by
/// <see cref="Footprints.Of(int, Shapes, ValueTuple{int, int})"/>. Two are equal when their blocks, masks and cut tiles
/// are.
/// </summary>
/// <remarks>Decisions 437 and 444; the cut tiles, decisions 462 and 465.</remarks>
/// <param name="From">
/// The block's first tile: counted from the element's own tile, or from the map's first, as the position it was made
/// at.
/// </param>
/// <param name="Masks">The block's masks.</param>
public sealed record Footprint(TileOffset From, TileMasks Masks)
{
    private readonly bool[] _bare = []; // each tile of the block, row by row: cut with no sub-tile blocked; none: no such tile

    /// <summary>The block's first tile. Read-only, so no <c>with</c> moves the block from under its cut tiles.</summary>
    public TileOffset From { get; } = From;

    /// <summary>The block's masks. Read-only, as <see cref="From"/>.</summary>
    public TileMasks Masks { get; } = Masks ?? throw new ArgumentNullException(nameof(Masks));

    /// <summary>
    /// As <see cref="Footprint(TileOffset, TileMasks)"/>, cutting too the tiles of the block <paramref name="bare"/>
    /// says, none of whose sub-tiles is blocked: the tiles a shape covers the centre of and no sub-tile's centre, which
    /// only 2, 4 and 8 sub-tiles a side can give.
    /// </summary>
    /// <remarks>Decision 465.</remarks>
    /// <param name="from">The block's first tile, as <see cref="From"/>.</param>
    /// <param name="masks">The block's masks.</param>
    /// <param name="bare">Each tile of the block, row by row: true for a tile cut with no sub-tile blocked.</param>
    /// <exception cref="ArgumentNullException"><paramref name="masks"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="bare"/> isn't one a tile of the block, or says a tile with a blocked sub-tile is bare.
    /// </exception>
    public Footprint(TileOffset from, TileMasks masks, ReadOnlySpan<bool> bare)
        : this(from, masks)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(bare.Length, masks.Width * masks.Height, nameof(bare));
        for (var tile = 0; tile < bare.Length; tile++)
        {
            if (bare[tile] && masks.Masks[tile] != 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(bare),
                    $"Tile {tile} of the block has a blocked sub-tile: it's cut already, and isn't bare."
                );
            }
        }
        if (bare.Contains(true))
            _bare = bare.ToArray();
    }

    /// <summary>
    /// The mask of tile <c>(x, y)</c>, its blocked sub-tiles (<see cref="TileMasks.Bit"/>): 0 for a tile the footprint
    /// doesn't touch.
    /// </summary>
    /// <param name="x">
    /// The tile along x, counted as <see cref="From"/> is: a tile of the map for a placed element.
    /// </param>
    /// <param name="y">The tile along y, counted as <see cref="From"/> is.</param>
    public ulong Mask(int x, int y) => Masks[x - From.X, y - From.Y];

    /// <summary>
    /// True when the footprint cuts tile <c>(x, y)</c> into its sub-tiles: a sub-tile of it blocked, or its centre
    /// covered by a shape, every sub-tile then open.
    /// </summary>
    /// <remarks>Decisions 462 and 465.</remarks>
    /// <param name="x">
    /// The tile along x, counted as <see cref="From"/> is: a tile of the map for a placed element.
    /// </param>
    /// <param name="y">The tile along y, counted as <see cref="From"/> is.</param>
    public bool Cuts(int x, int y)
    {
        if (Mask(x, y) != 0)
            return true;
        int across = x - From.X,
            down = y - From.Y;
        return _bare.Length > 0
            && (uint)across < (uint)Masks.Width
            && (uint)down < (uint)Masks.Height
            && _bare[(down * Masks.Width) + across];
    }

    /// <summary>
    /// Whether <paramref name="other"/> is the same footprint: the same first tile, masks and cut tiles.
    /// </summary>
    /// <param name="other">The footprint to compare with.</param>
    public bool Equals(Footprint? other) =>
        other is not null
        && From == other.From
        && Masks.Equals(other.Masks)
        && _bare.AsSpan().SequenceEqual(other._bare);

    /// <summary>A hash of the footprint's first tile, masks and cut tiles, the same for two equal footprints.</summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(From);
        hash.Add(Masks);
        foreach (var bare in _bare)
            hash.Add(bare);
        return hash.ToHashCode();
    }
}
