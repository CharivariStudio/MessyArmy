using System.Runtime.CompilerServices;
using Loum.Core;
using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Ecs;
using Loum.Tests.Support;

namespace Loum.Tests.Core;

/// <summary>
/// A save's blocks through Blosc2 and XXH64, and the native buffers holding them (decision 385), from
/// C#: every status they can return, on every native build (CppRules T1 and T2). What C# can't reach
/// (each library's allocator, a block altered byte by byte, each SIMD path) is in
/// <c>Loum/Native/tests/save_tests.cpp</c>.
/// </summary>
public sealed class SaveBlockTests
{
    private static readonly int[] Widths = [1, 4, 8];

    // Every value different: nothing for a codec to find. Seeded, so a failure repeats.
    private static byte[] Varied(int size)
    {
        var bytes = new byte[size];
        new Random(385).NextBytes(bytes);
        return bytes;
    }

    // Close values in wide columns: mostly zero bytes, as a save's stats are.
    private static byte[] Close(int size, int width)
    {
        var bytes = new byte[size];
        for (var i = 0; i < size / width; i++)
            bytes[i * width] = (byte)(i % 17);
        return bytes;
    }

    private static byte[] Compressed(byte[] values, int width)
    {
        var target = new byte[SaveBlock.CompressBound(values.Length)];
        var written = SaveBlock.Compress(values, width, target);
        return target[..(int)written];
    }

    // Which status a call was refused with, from the message Status.Check gives it.
    private static LoumStatus StatusOf(Action call)
    {
        try
        {
            call();
            return LoumStatus.Ok;
        }
        catch (LoumNativeException error)
        {
            return Enum.GetValues<LoumStatus>()
                .AsValueEnumerable()
                .First(status => error.Message.EndsWith(Status.Describe(status), StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Blocks_round_trip_at_each_width_empty_small_and_with_every_value_varied()
    {
        foreach (var width in Widths)
        {
            byte[][] columns =
            [
                [],
                new byte[width],
                Varied(width * 1_000),
                Close(width * 100_000, width),
                new byte[width * 100_000],
            ];
            foreach (var column in columns)
            {
                var back = new byte[column.Length];
                SaveBlock.Decompress(Compressed(column, width), back);
                Assert.Equal(column, back);
            }
        }
    }

    [Fact]
    public void A_column_of_close_values_takes_much_less_room()
    {
        var column = Close(800_000, 8);

        Assert.True(Compressed(column, 8).Length < column.Length / 10);
    }

    [Fact]
    public void What_cant_be_compressed_takes_no_more_than_its_bound_however_much_room_there_is()
    {
        var column = Varied(100_000);

        var written = SaveBlock.Compress(column, 8, new byte[column.Length * 2]);

        Assert.InRange(written, 0, SaveBlock.CompressBound(column.Length));
    }

    [Fact]
    public void A_buffer_sized_as_the_sum_of_its_columns_bounds_holds_them()
    {
        var column = Varied(100_000);
        using var values = new SaveBuffer(column.Length);
        using var blocks = new SaveBuffer(2 * SaveBlock.CompressBound(column.Length));
        values.Write(0, column);

        var first = values.Compress(0, column.Length, 8, blocks, 0);
        var second = values.Compress(0, column.Length, 8, blocks, first);

        Assert.Equal(first, second);
    }

    [Fact]
    public void Compressing_over_its_own_values_is_refused()
    {
        var bytes = new byte[1_024];

        Assert.Equal(
            LoumStatus.BadArgument,
            StatusOf(() => SaveBlock.Compress(bytes.AsSpan(0, 64), 8, bytes.AsSpan(32)))
        );
    }

    [Fact]
    public void Decompressing_over_its_own_block_is_refused()
    {
        var column = Close(8_000, 8);
        var block = Compressed(column, 8);
        var bytes = new byte[column.Length + block.Length];
        block.CopyTo(bytes, 0);

        Assert.Equal(
            LoumStatus.BadArgument,
            StatusOf(() => SaveBlock.Decompress(bytes.AsSpan(0, block.Length), bytes.AsSpan(1, column.Length)))
        );
    }

    [Fact]
    public void A_target_too_small_is_refused()
    {
        var column = Varied(8_000);
        var block = Compressed(column, 8);

        foreach (var size in new[] { 0, 16, block.Length - 1 })
            Assert.Equal(LoumStatus.TooSmall, StatusOf(() => SaveBlock.Compress(column, 8, new byte[size])));
    }

    [Fact]
    public void A_truncated_block_is_refused()
    {
        var column = Close(8_000, 8);
        var block = Compressed(column, 8);

        foreach (var length in new[] { 0, 1, 15, 16, 31, 32, block.Length - 1 })
        {
            Assert.Equal(
                LoumStatus.Corrupt,
                StatusOf(() => SaveBlock.Decompress(block.AsSpan(0, length), new byte[column.Length]))
            );
        }
    }

    [Fact]
    public void A_block_followed_by_more_bytes_is_refused()
    {
        var column = Close(8_000, 8);
        var block = Compressed(column, 8);

        Assert.Equal(LoumStatus.Corrupt, StatusOf(() => SaveBlock.Decompress([.. block, 0], new byte[column.Length])));
    }

    [Fact]
    public void A_flipped_byte_is_refused_or_changes_the_checksum()
    {
        var column = Close(8_000, 8);
        var block = Compressed(column, 8);
        var checksum = SaveBlock.Hash(column, 0);
        var refused = 0;

        for (var i = 0; i < block.Length; i++)
        {
            var altered = (byte[])block.Clone();
            altered[i] ^= 0xFF;
            var back = new byte[column.Length];
            var status = StatusOf(() => SaveBlock.Decompress(altered, back));
            Assert.True(status is LoumStatus.Ok or LoumStatus.Corrupt, $"byte {i}: {status}");
            if (status == LoumStatus.Corrupt)
                refused++;
            else if (!back.AsSpan().SequenceEqual(column))
                Assert.NotEqual(checksum, SaveBlock.Hash(back, 0));
        }

        Assert.True(refused > 0, "no flipped byte was refused at all");
    }

    [Fact]
    public void A_block_holding_another_size_than_expected_is_refused()
    {
        var column = Close(8_000, 8);
        var block = Compressed(column, 8);

        foreach (var expected in new[] { 0, column.Length - 1, column.Length + 1 })
            Assert.Equal(LoumStatus.Corrupt, StatusOf(() => SaveBlock.Decompress(block, new byte[expected])));
    }

    [Fact]
    public void A_width_out_of_range_is_refused()
    {
        var column = new byte[64];
        var target = new byte[SaveBlock.CompressBound(column.Length)];

        foreach (var width in new[] { 0, -1, SaveBlock.MaxWidth + 1 })
            Assert.Equal(LoumStatus.BadArgument, StatusOf(() => SaveBlock.Compress(column, width, target)));
    }

    [Fact]
    public void A_size_not_made_of_whole_values_is_refused()
    {
        var column = new byte[64];
        var target = new byte[SaveBlock.CompressBound(column.Length)];

        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => SaveBlock.Compress(column, 3, target)));
    }

    [Fact]
    public void The_largest_block_has_a_bound()
    {
        const int Overhead = 32; // BLOSC2_MAX_OVERHEAD

        Assert.Equal(SaveBlock.MaxSize + Overhead, SaveBlock.CompressBound(SaveBlock.MaxSize));
    }

    [Fact]
    public void A_size_past_the_limit_or_negative_has_no_bound()
    {
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => SaveBlock.CompressBound(SaveBlock.MaxSize + 1)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => SaveBlock.CompressBound(-1)));
    }

    // XXH64's vectors, published with xxHash (cli/xsum_sanity_check.c), over its published buffer.
    [Theory]
    [InlineData(0, 0UL, 0xEF46DB3751D8E999UL)]
    [InlineData(0, 2654435761UL, 0xAC75FDA2929B17EFUL)]
    [InlineData(1, 0UL, 0xE934A84ADB052768UL)]
    [InlineData(1, 2654435761UL, 0x5014607643A9B4C3UL)]
    [InlineData(4, 0UL, 0x9136A0DCA57457EEUL)]
    [InlineData(14, 0UL, 0x8282DCC4994E35C8UL)]
    [InlineData(14, 2654435761UL, 0xC3BD6BF63DEB6DF0UL)]
    [InlineData(222, 0UL, 0xB641AE8CB691C174UL)]
    [InlineData(222, 2654435761UL, 0x20CB8AB7AE10C14AUL)]
    public void Xxh64_gives_its_published_values(int size, ulong seed, ulong expected)
    {
        var buffer = new byte[size];
        var generator = 2654435761UL;
        for (var i = 0; i < size; i++)
        {
            buffer[i] = (byte)(generator >> 56);
            generator *= 11400714785074694797UL;
        }

        Assert.Equal(expected, SaveBlock.Hash(buffer, seed));
    }

    [Fact]
    public void A_buffer_starts_zeroed()
    {
        using var buffer = new SaveBuffer(1_024);
        var seen = new byte[16];
        seen.AsSpan().Fill(0xFF);

        buffer.Read(1_000, seen);

        Assert.Equal(new byte[16], seen);
    }

    [Fact]
    public void A_buffer_holds_what_is_written()
    {
        using var buffer = new SaveBuffer(1_024);
        byte[] written = [1, 2, 3, 4];
        var back = new byte[4];

        buffer.Write(100, written);
        buffer.Read(100, back);

        Assert.Equal(written, back);
    }

    [Fact]
    public void A_buffer_says_how_many_bytes_it_holds()
    {
        using var buffer = new SaveBuffer(1_024);

        Assert.Equal(1_024, buffer.Capacity);
    }

    [Fact]
    public void A_column_round_trips_through_buffers()
    {
        var column = Close(800_000, 8);
        using var values = new SaveBuffer(column.Length);
        using var blocks = new SaveBuffer(SaveBlock.CompressBound(column.Length));
        using var restored = new SaveBuffer(column.Length);
        values.Write(0, column);

        var written = values.Compress(0, column.Length, 8, blocks, 0);
        blocks.Decompress(0, written, restored, 0, column.Length);

        var back = new byte[column.Length];
        restored.Read(0, back);
        Assert.Equal(column, back);
    }

    [Fact]
    public void A_buffers_bytes_hash_as_a_spans_do()
    {
        var column = Varied(8_000);
        using var buffer = new SaveBuffer(column.Length);
        buffer.Write(0, column);

        Assert.Equal(SaveBlock.Hash(column, 9), buffer.Hash(0, column.Length, 9));
    }

    [Fact]
    public void A_corrupt_block_in_a_buffer_is_refused()
    {
        var column = Close(8_000, 8);
        var block = Compressed(column, 8);
        using var blocks = new SaveBuffer(block.Length);
        using var restored = new SaveBuffer(column.Length);
        blocks.Write(0, block);

        Assert.Equal(
            LoumStatus.Corrupt,
            StatusOf(() => blocks.Decompress(0, block.Length - 1, restored, 0, column.Length))
        );
    }

    [Fact]
    public void A_buffers_block_reads_like_a_spans_block()
    {
        var column = Close(8_000, 8);
        using var blocks = new SaveBuffer(SaveBlock.CompressBound(column.Length));
        using var values = new SaveBuffer(column.Length);
        values.Write(0, column);
        var written = values.Compress(0, column.Length, 8, blocks, 0);

        var block = new byte[written];
        blocks.Read(0, block);
        var back = new byte[column.Length];
        SaveBlock.Decompress(block, back);

        Assert.Equal(column, back);
    }

    [Fact]
    public void A_buffers_ranges_are_checked()
    {
        using var buffer = new SaveBuffer(64);
        using var other = new SaveBuffer(64);
        var bytes = new byte[8];

        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => buffer.Write(60, bytes)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => buffer.Write(-1, bytes)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => buffer.Read(60, bytes)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => buffer.Hash(60, 8, 0)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => buffer.Compress(60, 8, 1, other, 0)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => buffer.Decompress(60, 8, other, 0, 8)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => buffer.Decompress(0, 8, other, 60, 8)));
    }

    [Fact]
    public void A_range_overlapping_what_its_made_from_is_refused()
    {
        using var buffer = new SaveBuffer(1_024);

        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => buffer.Compress(0, 64, 1, buffer, 32)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => buffer.Decompress(0, 64, buffer, 32, 64)));
    }

    [Fact]
    public void One_buffer_can_hold_a_column_and_its_block_apart()
    {
        var column = Close(8_000, 8);
        const int BlockAt = 8_000;
        const int RestoredAt = 20_000;
        using var buffer = new SaveBuffer(RestoredAt + column.Length);
        buffer.Write(0, column);

        var written = buffer.Compress(0, column.Length, 8, buffer, BlockAt);
        buffer.Decompress(BlockAt, written, buffer, RestoredAt, column.Length);

        var back = new byte[column.Length];
        buffer.Read(RestoredAt, back);
        Assert.Equal(column, back);
    }

    [Fact]
    public void A_buffer_too_small_for_the_compressed_block_is_refused()
    {
        var column = Varied(8_000);
        using var values = new SaveBuffer(column.Length);
        using var blocks = new SaveBuffer(100);
        values.Write(0, column);

        Assert.Equal(LoumStatus.TooSmall, StatusOf(() => values.Compress(0, column.Length, 8, blocks, 0)));
    }

    [Fact]
    public void A_buffer_too_big_for_any_machine_is_out_of_memory()
    {
        // Status.Check's own exception for it: what a catch of the runtime's out of memory takes too.
        Assert.Throws<InsufficientMemoryException>(() => new SaveBuffer(long.MaxValue));
    }

    [Fact]
    public void A_disposed_buffer_refuses_every_call()
    {
        var buffer = new SaveBuffer(64);
        using var other = new SaveBuffer(64);
        buffer.Dispose();

        var bytes = new byte[8];
        Assert.Equal(LoumStatus.BadBuffer, StatusOf(() => buffer.Write(0, bytes)));
        Assert.Equal(LoumStatus.BadBuffer, StatusOf(() => buffer.Read(0, bytes)));
        Assert.Equal(LoumStatus.BadBuffer, StatusOf(() => buffer.Hash(0, 8, 0)));
        Assert.Equal(LoumStatus.BadBuffer, StatusOf(() => buffer.Compress(0, 8, 1, other, 0)));
        Assert.Equal(LoumStatus.BadBuffer, StatusOf(() => other.Compress(0, 8, 1, buffer, 0)));
        Assert.Equal(LoumStatus.BadBuffer, StatusOf(() => buffer.Decompress(0, 8, other, 0, 8)));
        Assert.Equal(LoumStatus.BadBuffer, StatusOf(() => other.Decompress(0, 8, buffer, 0, 8)));
    }

    [Fact]
    public void A_buffer_can_be_disposed_twice()
    {
        var buffer = new SaveBuffer(64);

        buffer.Dispose();

        var second = Record.Exception(buffer.Dispose);
        Assert.Null(second);
    }
}

/// <summary>
/// The report of a save buffer nobody disposed (debug builds), read from <see cref="Console.Error"/>
/// with the finalizers run, alone with the world's: no other test's object is finalized in the window.
/// </summary>
[Collection(nameof(UndisposedWorlds))]
public sealed class UndisposedSaveBuffers
{
    [Fact]
    public void Only_a_buffer_that_was_made_is_reported_undisposed()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers(); // the other tests' undisposed objects: before the window
        var previous = Console.Error;
        using var error = new StringWriter();
        Console.SetError(error);
        try
        {
            Abandon(); // made, never disposed: reported
            Assert.Throws<LoumNativeException>(() => new SaveBuffer(-1)); // never made
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        finally
        {
            Console.SetError(previous);
        }

        var lines = error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
#if DEBUG
        Assert.Single(lines, line => line.Contains("SaveBuffer was never disposed", StringComparison.Ordinal));
#else
        Assert.Empty(lines); // the report exists in debug builds only
#endif
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // so the buffer is out of reach once it returns
    private static void Abandon() => _ = new SaveBuffer(64);
}

/// <summary>The raw ABI's checks that the safe imports can't reach: null pointers and lengths that disagree.</summary>
public sealed unsafe class SaveBlockRawTests
{
    [Fact]
    public void Null_pointers_and_negative_sizes_are_refused()
    {
        var bytes = new byte[64];
        var room = new byte[128];
        long number = 0;
        ulong hash = 0;
        fixed (
            byte* data = bytes,
                target = room
        )
        {
            LoumStatus[] statuses =
            [
                RawNative.loum_save_compress_bound(64, null),
                RawNative.loum_save_compress(null, 64, 1, target, 128, &number),
                RawNative.loum_save_compress(data, -1, 1, target, 128, &number),
                RawNative.loum_save_compress(data, 64, 1, null, 128, &number),
                RawNative.loum_save_compress(data, 64, 1, target, -1, &number),
                RawNative.loum_save_compress(data, 64, 1, target, 128, null),
                RawNative.loum_save_decompress(null, 64, target, 128),
                RawNative.loum_save_decompress(data, -1, target, 128),
                RawNative.loum_save_decompress(data, 64, null, 128),
                RawNative.loum_save_decompress(data, 64, target, -1),
                RawNative.loum_save_decompress(data, 64, target, SaveBlock.MaxSize + 1),
                RawNative.loum_save_block_check(null, 64, 128),
                RawNative.loum_save_block_check(data, -1, 128),
                RawNative.loum_save_block_check(data, 64, -1),
                RawNative.loum_save_block_check(data, 64, SaveBlock.MaxSize + 1),
                RawNative.loum_save_hash(null, 64, 0, &hash),
                RawNative.loum_save_hash(data, -1, 0, &hash),
                RawNative.loum_save_hash(data, 64, 0, null),
                RawNative.loum_save_buffer_new(-1, &hash),
                RawNative.loum_save_buffer_new(64, null),
            ];

            Assert.All(statuses, status => Assert.Equal(LoumStatus.BadArgument, status));
        }
    }

    [Fact]
    public void A_block_is_checked_for_its_form_and_the_size_it_says_alone()
    {
        var rows = new byte[256];
        Random.Shared.NextBytes(rows);
        var room = new byte[SaveBlock.CompressBound(rows.Length)];
        var size = (int)SaveBlock.Compress(rows, 1, room);
        fixed (byte* block = room)
        {
            Assert.Equal(LoumStatus.Ok, RawNative.loum_save_block_check(block, size, 256));
            Assert.Equal(LoumStatus.Corrupt, RawNative.loum_save_block_check(block, size, 255)); // it says another size
            Assert.Equal(LoumStatus.Corrupt, RawNative.loum_save_block_check(block, size - 1, 256)); // cut short
            Assert.Equal(LoumStatus.Corrupt, RawNative.loum_save_block_check(block, 16, 256)); // shorter than a header
        }
        var garbage = new byte[64];
        fixed (byte* block = garbage)
            Assert.Equal(LoumStatus.Corrupt, RawNative.loum_save_block_check(block, 64, 1L << 30));
        var zeros = new byte[256];
        var taken = (int)SaveBlock.Compress(zeros, 1, room);
        Assert.Equal(SaveBlock.MinSize, taken); // all a column of zeros takes, however long
        fixed (byte* block = room)
            Assert.Equal(LoumStatus.Ok, RawNative.loum_save_block_check(block, taken, 256));
    }

    [Fact]
    public void A_live_buffer_refuses_null_pointers_and_missing_outs()
    {
        ulong buffer = 0;
        Assert.Equal(LoumStatus.Ok, RawNative.loum_save_buffer_new(64, &buffer));
        long number = 0;

        LoumStatus[] statuses =
        [
            RawNative.loum_save_buffer_write(buffer, 0, null, 8),
            RawNative.loum_save_buffer_write(buffer, 0, &number, -1),
            RawNative.loum_save_buffer_read(buffer, 0, null, 8),
            RawNative.loum_save_buffer_read(buffer, 0, &number, -1),
            RawNative.loum_save_buffer_hash(buffer, 0, 8, 0, null),
            RawNative.loum_save_buffer_compress(buffer, 0, 8, 1, buffer, 32, null),
        ];

        Assert.All(statuses, status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_save_buffer_free(buffer));
    }

    [Fact]
    public void A_handle_never_made_is_refused()
    {
        Assert.Equal(LoumStatus.BadBuffer, RawNative.loum_save_buffer_free(0));
        Assert.Equal(LoumStatus.BadBuffer, RawNative.loum_save_buffer_free(ulong.MaxValue));
    }
}

/// <summary>Reads the process-wide native count, so it runs alone (<see cref="AllocationGuardCollection"/>).</summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class SaveBlockAllocationTests
{
    [Fact]
    public void Blosc2s_and_zstds_allocations_are_in_the_native_count()
    {
        var column = new byte[8_000];
        var target = new byte[SaveBlock.CompressBound(column.Length)];
        var before = Allocations.OwnNative;

        SaveBlock.Compress(column, 8, target);

        // A compression context, its thread's buffers, and zstd's own: all through ours (decision 385).
        Assert.True(Allocations.OwnNative - before >= 3, "a compression allocated nothing we can see");
    }

    [Fact]
    public void A_block_claiming_a_huge_size_is_refused_before_it_can_ask_for_memory()
    {
        var column = new byte[8_000];
        var block = new byte[SaveBlock.CompressBound(column.Length)];
        var written = SaveBlock.Compress(column, 8, block);
        const int HoldsAt = 4; // the chunk header's uncompressed size (Blosc2's README_CHUNK_FORMAT.rst)
        BitConverter.TryWriteBytes(block.AsSpan(HoldsAt), (int)SaveBlock.MaxSize);
        var target = new byte[column.Length];
        var before = Allocations.OwnNative;

        var refused = Assert.Throws<LoumNativeException>(() =>
            SaveBlock.Decompress(block.AsSpan(0, (int)written), target)
        );

        Assert.Equal(before, Allocations.OwnNative);
        Assert.EndsWith(Status.Describe(LoumStatus.Corrupt), refused.Message, StringComparison.Ordinal);
    }
}
