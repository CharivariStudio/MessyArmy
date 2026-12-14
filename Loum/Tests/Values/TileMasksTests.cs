using Loum.Values;

namespace Loum.Tests.Values;

/// <summary>
/// A block of tiles' masks (decisions 437 and 445): a tile cut into 2, 4, 5 or 8 sub-tiles a side, a bit a sub-tile,
/// written as rows of sub-tiles, N a tile, which read back as written at every size.
/// </summary>
public sealed class TileMasksTests
{
    [Fact]
    public void Rows_read_into_a_mask_a_tile_and_write_back_as_they_were()
    {
        string[] rows =
        [
            "x.......",
            "........",
            "........",
            "...x...x",
            "........",
            "........",
            "........",
            "....x...",
        ];

        var masks = TileMasks.FromRows(4, rows, out var problem);

        Assert.Null(problem);
        Assert.NotNull(masks);
        Assert.Equal((4, 2, 2), (masks.SubTiles, masks.Width, masks.Height));
        Assert.Equal(TileMasks.Bit(4, 0, 0) | TileMasks.Bit(4, 3, 3), masks[0, 0]);
        Assert.Equal(TileMasks.Bit(4, 3, 3), masks[1, 0]);
        Assert.Equal(0UL, masks[0, 1]);
        Assert.Equal(TileMasks.Bit(4, 0, 3), masks[1, 1]);
        Assert.Equal(rows, masks.ToRows());
        Assert.False(masks.Empty);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    public void Rows_of_every_size_read_and_write_back_each_sub_tile_its_own_bit(int n)
    {
        // Two tiles by one, a diagonal down each and the last sub-tile of the second: every bit at its place.
        var rows = new string[n];
        for (var y = 0; y < n; y++)
        {
            var row = new char[2 * n];
            Array.Fill(row, TileMasks.Free);
            row[y] = TileMasks.Blocked;
            row[n + y] = TileMasks.Blocked;
            rows[y] = new string(row);
        }
        rows[n - 1] = rows[n - 1][..^1] + TileMasks.Blocked;

        var masks = TileMasks.Of(n, rows);

        Assert.Equal((n, 2, 1), (masks.SubTiles, masks.Width, masks.Height));
        var diagonal = 0UL;
        for (var i = 0; i < n; i++)
            diagonal |= TileMasks.Bit(n, i, i);
        Assert.Equal(diagonal, masks[0, 0]);
        Assert.Equal(diagonal, masks[1, 0]); // the last sub-tile is on the diagonal
        Assert.Equal(rows, masks.ToRows());
        Assert.Equal(TileMasks.All(n), new TileMasks(n, 1, 1, [TileMasks.All(n)])[0, 0]);
        Assert.Equal(n * n, System.Numerics.BitOperations.PopCount(TileMasks.All(n)));
        Assert.Equal(1UL << ((n * n) - 1), TileMasks.Bit(n, n - 1, n - 1));
    }

    [Fact]
    public void A_sub_tiles_bit_is_n_a_row_from_its_tiles_corner()
    {
        Assert.Equal(1UL, TileMasks.Bit(4, 0, 0));
        Assert.Equal(1UL << 3, TileMasks.Bit(4, 3, 0));
        Assert.Equal(1UL << 4, TileMasks.Bit(4, 0, 1));
        Assert.Equal(1UL << 15, TileMasks.Bit(4, 3, 3));
        Assert.Equal(1UL << 12, TileMasks.Bit(5, 2, 2)); // a tile's centre sub-tile at five
        Assert.Equal(1UL << 63, TileMasks.Bit(8, 7, 7));
        Assert.Equal(ulong.MaxValue, TileMasks.All(8));
    }

    [Fact]
    public void Only_two_four_five_and_eight_sub_tiles_a_side_are_a_tiles()
    {
        Assert.Equal([2, 4, 5, 8], TileMasks.Sides.ToArray());
        foreach (var n in (int[])[-1, 0, 1, 3, 6, 7, 9, 16])
        {
            Assert.False(TileMasks.IsSide(n));
            Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(n, 1, 1, [0]));
            Assert.Throws<ArgumentOutOfRangeException>(() => TileMasks.FromRows(n, ["."], out _));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(4, 1, 1, [1UL << 16])); // past a tile's bits
    }

    [Fact]
    public void A_tile_off_the_block_has_no_mask()
    {
        var masks = new TileMasks(4, 1, 1, [ushort.MaxValue]);

        Assert.Equal((ushort.MaxValue, 0UL, 0UL, 0UL), (masks[0, 0], masks[-1, 0], masks[1, 0], masks[0, 1]));
    }

    [Fact]
    public void Free_rows_are_an_empty_block()
    {
        Assert.True(TileMasks.FromRows(4, ["....", "....", "....", "...."], out _)?.Empty);
    }

    [Theory]
    [InlineData(new string[0], "has 0 rows")]
    [InlineData(new[] { "....", "....", "...." }, "has 3 rows")]
    [InlineData(new[] { "...", "...", "...", "..." }, "has rows 3 sub-tiles long")]
    [InlineData(new[] { "", "", "", "" }, "has rows 0 sub-tiles long")]
    [InlineData(new[] { "....", "....", "........", "...." }, "has row 3 8 sub-tiles long where the first is 4")]
    [InlineData(new[] { "....", ".#..", "....", "...." }, "has `#` in row 2")]
    public void Rows_that_arent_a_blocks_say_why(string[] rows, string problem)
    {
        Assert.Null(TileMasks.FromRows(4, rows, out var said));
        Assert.StartsWith(problem, said, StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_given_in_code_are_read_as_written_and_refused_when_they_arent_a_blocks()
    {
        Assert.Equal(new TileMasks(4, 1, 1, [TileMasks.Bit(4, 1, 2)]), TileMasks.Of(4, "....", "....", ".x..", "...."));
        var error = Assert.Throws<ArgumentException>(() => TileMasks.Of(4, "....", "...."));
        Assert.StartsWith("The block has 2 rows", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_past_the_largest_block_are_refused()
    {
        var wide = new string('.', (TileMasks.MaxSide + 1) * 4);

        Assert.Null(TileMasks.FromRows(4, [wide, wide, wide, wide], out var problem));
        Assert.StartsWith("has rows 68 sub-tiles long", problem, StringComparison.Ordinal);
        var tall = new string[(TileMasks.MaxSide + 1) * 4];
        Array.Fill(tall, "....");
        Assert.Null(TileMasks.FromRows(4, tall, out problem));
        Assert.StartsWith("has 68 rows", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_block_is_one_to_sixteen_tiles_a_side_with_a_mask_each()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(4, 0, 1, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(4, 17, 1, new ulong[17]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(4, 1, 0, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(4, 1, 17, new ulong[17]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(4, 2, 2, new ulong[3]));
        Assert.Throws<ArgumentNullException>(() => TileMasks.FromRows(4, null!, out _)); // !: what's tested
    }

    [Fact]
    public void A_null_row_is_refused_naming_the_rows()
    {
        string[] rows = ["..", null!]; // !: what's tested

        var error = Assert.Throws<ArgumentNullException>(() => TileMasks.FromRows(2, rows, out _));

        Assert.Equal("rows", error.ParamName);
    }

    [Fact]
    public void Two_blocks_of_the_same_masks_are_equal()
    {
        var one = new TileMasks(4, 2, 1, [1, 2]);
        var same = new TileMasks(4, 2, 1, [1, 2]);

        Assert.Equal(one, same);
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.True(one.Equals((object)same));
        Assert.NotEqual(one, new TileMasks(4, 2, 1, [1, 3]));
        Assert.NotEqual(one, new TileMasks(4, 1, 2, [1, 2]));
        Assert.NotEqual(one, new TileMasks(5, 2, 1, [1, 2])); // the same bits, of another size of sub-tile
        Assert.False(one.Equals(null));
        Assert.Equal(new Footprint(new TileOffset(-1, 0), one), new Footprint(new TileOffset(-1, 0), same));
    }

    [Fact]
    public void A_footprints_mask_is_placed_from_its_first_tile()
    {
        var footprint = new Footprint(new TileOffset(-1, 2), new TileMasks(4, 2, 1, [1, 2]));

        Assert.Equal(
            (1UL, 2UL, 0UL, 0UL),
            (footprint.Mask(-1, 2), footprint.Mask(0, 2), footprint.Mask(0, 0), footprint.Mask(1, 2))
        );
    }

    [Fact]
    public void Rows_of_text_are_read_whatever_size_a_tile_is_and_refused_when_they_arent_rows()
    {
        var rows = TileRows.Of(".....", "..x..");

        Assert.Equal([".....", "..x.."], rows.Rows);
        Assert.Equal("..... ..x..", rows.ToString());
        Assert.Equal(rows, TileRows.Of(".....", "..x.."));
        Assert.Equal(rows.GetHashCode(), TileRows.Of(".....", "..x..").GetHashCode());
        Assert.True(rows.Equals((object)TileRows.Of(".....", "..x..")));
        Assert.NotEqual(rows, TileRows.Of(".....", "....."));
        Assert.False(rows.Equals(null));
        Assert.Equal(TileRows.Of("..", "x."), TileRows.Of(TileMasks.Of(2, "..", "x.")));
        Assert.Null(TileRows.FromRows([], out var problem));
        Assert.StartsWith("has no sub-tile", problem, StringComparison.Ordinal);
        Assert.Null(TileRows.FromRows([""], out problem));
        Assert.StartsWith("has no sub-tile", problem, StringComparison.Ordinal);
        Assert.Null(TileRows.FromRows(["...", ".."], out problem));
        Assert.StartsWith("has row 2 2 sub-tiles long where the first is 3", problem, StringComparison.Ordinal);
        Assert.Null(TileRows.FromRows(["...", ".o."], out problem));
        Assert.StartsWith("has `o` in row 2", problem, StringComparison.Ordinal);
        var error = Assert.Throws<ArgumentException>(() => TileRows.Of("x", ".."));
        Assert.StartsWith("The block has row 2", error.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => TileRows.FromRows(null!, out _)); // !: what's tested
        Assert.Throws<ArgumentNullException>(() => TileRows.Of((TileMasks)null!)); // !: what's tested
    }

    // Decision 500: a footprint of whole tiles, read as rows are, with a tile covered and at most TileGrid.MaxSide a
    // side.
    [Fact]
    public void A_grid_of_tiles_is_read_as_written_and_refused_when_it_isnt_a_footprint()
    {
        var grid = TileGrid.Of("##.", "#..");

        Assert.Equal(["##.", "#.."], grid.Rows);
        Assert.Equal("##. #..", grid.ToString());
        Assert.Equal(grid, TileGrid.Of("##.", "#.."));
        Assert.Equal(grid.GetHashCode(), TileGrid.Of("##.", "#..").GetHashCode());
        Assert.True(grid.Equals((object)TileGrid.Of("##.", "#..")));
        Assert.NotEqual(grid, TileGrid.Of("##.", "##."));
        Assert.False(grid.Equals(null));
        Assert.Null(TileGrid.FromRows([], out var problem));
        Assert.Equal("has no tile: write a row of tiles at least.", problem);
        Assert.Null(TileGrid.FromRows(["#.", "#"], out problem));
        Assert.Equal("has row 2 1 tile long where the first is 2: write every row as long.", problem);
        Assert.Null(TileGrid.FromRows(["#x"], out problem));
        Assert.Equal("has `x` in row 1: write each tile `#`, covered, or `.`, free.", problem);
        Assert.Null(TileGrid.FromRows(["..", ".."], out problem));
        Assert.Equal("covers no tile: write `#` on the tiles it covers.", problem);
        Assert.Null(TileGrid.FromRows([new string('#', TileGrid.MaxSide + 1)], out problem));
        Assert.Equal("is 15 tiles wide and 1 high: write at most 14 each way, its `.` tiles among them.", problem);
        var error = Assert.Throws<ArgumentException>(() => TileGrid.Of(".."));
        Assert.StartsWith("The grid covers no tile", error.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => TileGrid.FromRows(null!, out _)); // !: what's tested
    }
}
