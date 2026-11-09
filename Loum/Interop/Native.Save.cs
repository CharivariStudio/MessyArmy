using System.Runtime.InteropServices;

namespace Loum.Interop;

/// <summary>
/// <c>loum_save.h</c>: a save's blocks through Blosc2 and XXH64, and the native buffers holding them
/// (decision 385). Loum calls them through <c>SaveBlock</c> and <c>SaveBuffer</c>, in Loum.Core.
/// </summary>
internal static partial class Native
{
    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_compress_bound(long size, out long bound);

    /// <summary>Compresses <paramref name="source"/>, a whole number of values, into <paramref name="target"/>.</summary>
    internal static LoumStatus SaveCompress(
        ReadOnlySpan<byte> source,
        int width,
        Span<byte> target,
        out long written
    ) => loum_save_compress(source, source.Length, width, target, target.Length, out written);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_save_compress(
        ReadOnlySpan<byte> source,
        long size,
        int width,
        Span<byte> target,
        long capacity,
        out long written
    );

    /// <summary>What decompressing the block <paramref name="source"/> checks first, that it says <paramref name="expected"/> bytes.</summary>
    internal static LoumStatus SaveBlockCheck(ReadOnlySpan<byte> source, long expected) =>
        loum_save_block_check(source, source.Length, expected);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_save_block_check(ReadOnlySpan<byte> source, long size, long expected);

    /// <summary>Whether <paramref name="path"/>, as UTF-8, names a regular file (loum_save.h).</summary>
    internal static LoumStatus SaveIsRegularFile(ReadOnlySpan<byte> path, out bool regular) =>
        loum_save_is_regular_file(path, path.Length, out regular);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_save_is_regular_file(
        ReadOnlySpan<byte> path,
        int pathLength,
        [MarshalAs(UnmanagedType.U1)] out bool regular
    );

    /// <summary>Decompresses the block <paramref name="source"/> into <paramref name="target"/>, whose size it must hold.</summary>
    internal static LoumStatus SaveDecompress(ReadOnlySpan<byte> source, Span<byte> target) =>
        loum_save_decompress(source, source.Length, target, target.Length);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_save_decompress(
        ReadOnlySpan<byte> source,
        long size,
        Span<byte> target,
        long expected
    );

    /// <summary>XXH64 of <paramref name="data"/>.</summary>
    internal static LoumStatus SaveHash(ReadOnlySpan<byte> data, ulong seed, out ulong hash) =>
        loum_save_hash(data, data.Length, seed, out hash);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_save_hash(ReadOnlySpan<byte> data, long size, ulong seed, out ulong hash);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_buffer_new(long capacity, out ulong buffer);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_buffer_free(ulong buffer);

    /// <summary>Copies <paramref name="source"/> into the buffer at <paramref name="offset"/>.</summary>
    internal static LoumStatus SaveBufferWrite(ulong buffer, long offset, ReadOnlySpan<byte> source) =>
        loum_save_buffer_write(buffer, offset, source, source.Length);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_save_buffer_write(
        ulong buffer,
        long offset,
        ReadOnlySpan<byte> source,
        long size
    );

    /// <summary>Copies the buffer's bytes at <paramref name="offset"/> into <paramref name="target"/>.</summary>
    internal static LoumStatus SaveBufferRead(ulong buffer, long offset, Span<byte> target) =>
        loum_save_buffer_read(buffer, offset, target, target.Length);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_save_buffer_read(ulong buffer, long offset, Span<byte> target, long size);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_buffer_compress(
        ulong source,
        long offset,
        long size,
        int width,
        ulong target,
        long targetOffset,
        out long written
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_buffer_decompress(
        ulong source,
        long offset,
        long size,
        ulong target,
        long targetOffset,
        long expected
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_buffer_hash(
        ulong buffer,
        long offset,
        long size,
        ulong seed,
        out ulong hash
    );
}
