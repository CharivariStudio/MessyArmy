using Loum.Values;

namespace Loum.Tests.Values;

/// <summary>
/// A block of tiles' 4×4 masks (decision 437): a bit a sub-tile, written as rows of sub-tiles, four a tile, which
/// read back as written.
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

        var masks = TileMasks.FromRows(rows, out var problem);

        Assert.Null(problem);
        Assert.NotNull(masks);
        Assert.Equal((2, 2), (masks.Width, masks.Height));
        Assert.Equal((ushort)(TileMasks.Bit(0, 0) | TileMasks.Bit(3, 3)), masks[0, 0]);
        Assert.Equal(TileMasks.Bit(3, 3), masks[1, 0]);
        Assert.Equal(0, masks[0, 1]);
        Assert.Equal(TileMasks.Bit(0, 3), masks[1, 1]);
        Assert.Equal(rows, masks.ToRows());
        Assert.False(masks.Empty);
    }

    [Fact]
    public void A_sub_tiles_bit_is_four_a_row_from_its_tiles_corner()
    {
        Assert.Equal(1, TileMasks.Bit(0, 0));
        Assert.Equal(1 << 3, TileMasks.Bit(3, 0));
        Assert.Equal(1 << 4, TileMasks.Bit(0, 1));
        Assert.Equal(1 << 15, TileMasks.Bit(3, 3));
    }

    [Fact]
    public void A_tile_off_the_block_has_no_mask()
    {
        var masks = new TileMasks(1, 1, [ushort.MaxValue]);

        Assert.Equal((ushort.MaxValue, 0, 0, 0), (masks[0, 0], masks[-1, 0], masks[1, 0], masks[0, 1]));
    }

    [Fact]
    public void Free_rows_are_an_empty_block()
    {
        Assert.True(TileMasks.FromRows(["....", "....", "....", "...."], out _)?.Empty);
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
        Assert.Null(TileMasks.FromRows(rows, out var said));
        Assert.StartsWith(problem, said, StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_given_in_code_are_read_as_written_and_refused_when_they_arent_a_blocks()
    {
        Assert.Equal(new TileMasks(1, 1, [TileMasks.Bit(1, 2)]), TileMasks.Of("....", "....", ".x..", "...."));
        var error = Assert.Throws<ArgumentException>(() => TileMasks.Of("....", "...."));
        Assert.StartsWith("The block has 2 rows", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_past_the_largest_block_are_refused()
    {
        var wide = new string('.', (TileMasks.MaxSide + 1) * TileMasks.SubTiles);

        Assert.Null(TileMasks.FromRows([wide, wide, wide, wide], out var problem));
        Assert.StartsWith("has rows 68 sub-tiles long", problem, StringComparison.Ordinal);
        var tall = new string[(TileMasks.MaxSide + 1) * TileMasks.SubTiles];
        Array.Fill(tall, "....");
        Assert.Null(TileMasks.FromRows(tall, out problem));
        Assert.StartsWith("has 68 rows", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_block_is_one_to_sixteen_tiles_a_side_with_a_mask_each()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(0, 1, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(17, 1, new ushort[17]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(1, 0, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(1, 17, new ushort[17]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TileMasks(2, 2, new ushort[3]));
        Assert.Throws<ArgumentNullException>(() => TileMasks.FromRows(null!, out _)); // !: what's tested
    }

    [Fact]
    public void Two_blocks_of_the_same_masks_are_equal()
    {
        var one = new TileMasks(2, 1, [1, 2]);
        var same = new TileMasks(2, 1, [1, 2]);

        Assert.Equal(one, same);
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.True(one.Equals((object)same));
        Assert.NotEqual(one, new TileMasks(2, 1, [1, 3]));
        Assert.NotEqual(one, new TileMasks(1, 2, [1, 2]));
        Assert.False(one.Equals(null));
        Assert.Equal(new Footprint(new TileOffset(-1, 0), one), new Footprint(new TileOffset(-1, 0), same));
    }

    [Fact]
    public void A_footprints_mask_is_placed_from_its_first_tile()
    {
        var footprint = new Footprint(new TileOffset(-1, 2), new TileMasks(2, 1, [1, 2]));

        Assert.Equal(
            (1, 2, 0, 0),
            (footprint.Mask(-1, 2), footprint.Mask(0, 2), footprint.Mask(0, 0), footprint.Mask(1, 2))
        );
    }
}
