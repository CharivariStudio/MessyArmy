using System.Text;
using Loum.Interop;

namespace Loum.Core;

/// <summary>
/// A save's blocks, one column each, compressed with Blosc2 at the column's value width, and XXH64
/// (decision 385). The writer works block by block through this and <see cref="SaveBuffer"/>, so moving
/// serialization to native later changes no caller. A refused call throws
/// <see cref="LoumNativeException"/>, and native memory running out <see cref="InsufficientMemoryException"/>.
/// Any thread may call these at any time: each call shares nothing.
/// </summary>
internal static class SaveBlock
{
    /// <summary>The most bytes one block holds: a longer column is split by the writer.</summary>
    internal const long MaxSize = Native.SaveMaxBlock;

    /// <summary>The widest value, in bytes.</summary>
    internal const int MaxWidth = Native.SaveMaxWidth;

    /// <summary>The fewest bytes a block takes: its header.</summary>
    internal const long MinSize = Native.SaveMinBlock;

    /// <summary>The room a block of <paramref name="size"/> bytes takes at most, once compressed: always enough.</summary>
    internal static long CompressBound(long size)
    {
        LoumNative.EnsureCompatible();
        Status.Check(Native.loum_save_compress_bound(size, out var bound), "Sizing a save block");
        return bound;
    }

    /// <summary>
    /// Compresses <paramref name="source"/>, a whole number of values <paramref name="width"/> bytes
    /// wide, into <paramref name="target"/>; returns how many bytes that took.
    /// </summary>
    internal static long Compress(ReadOnlySpan<byte> source, int width, Span<byte> target)
    {
        LoumNative.EnsureCompatible();
        Status.Check(Native.SaveCompress(source, width, target, out var written), "Compressing a save block");
        return written;
    }

    /// <summary>
    /// What <see cref="Decompress"/> checks of a block first: of a form this writes, saying <paramref name="expected"/>
    /// bytes. So a reader makes the memory for them only for a block that can fill it. A block that isn't one throws.
    /// </summary>
    internal static void Check(ReadOnlySpan<byte> block, long expected)
    {
        LoumNative.EnsureCompatible();
        Status.Check(Native.SaveBlockCheck(block, expected), "Checking a save block");
    }

    /// <summary>
    /// Decompresses one whole block into <paramref name="target"/>, whose length is the size the
    /// save's header gives: a block holding any other size is refused before anything is allocated.
    /// A block found corrupt partway through may leave <paramref name="target"/> partly written.
    /// </summary>
    internal static void Decompress(ReadOnlySpan<byte> block, Span<byte> target)
    {
        LoumNative.EnsureCompatible();
        Status.Check(Native.SaveDecompress(block, target), "Decompressing a save block");
    }

    /// <summary>
    /// Whether <paramref name="path"/> names a regular file, asked natively since .NET can't tell a pipe from one
    /// without opening it, and opening a pipe with no writer waits for one for good. On Windows, where no opening
    /// waits so, .NET answers: it takes a path past 260 characters, which the native call finds nothing at. Memory
    /// running out copying the path is <see cref="InsufficientMemoryException"/>, which a reader refuses as unreadable.
    /// </summary>
    internal static bool IsRegularFile(string path)
    {
        if (OperatingSystem.IsWindows())
            return File.Exists(path);
        LoumNative.EnsureCompatible();
        Status.Check(Native.SaveIsRegularFile(Encoding.UTF8.GetBytes(path), out var regular), "Asking what a path is");
        return regular;
    }

    /// <summary>XXH64 of <paramref name="data"/>; a result as the next block's seed checks several.</summary>
    internal static ulong Hash(ReadOnlySpan<byte> data, ulong seed)
    {
        LoumNative.EnsureCompatible();
        Status.Check(Native.SaveHash(data, seed, out var hash), "Hashing a save block");
        return hash;
    }
}

/// <summary>
/// Native memory for a capture's columns and for compressed blocks, so a capture's 108 MB is never an
/// array for the GC (decision 385). All zero when made. Reached by copies and by what Blosc2 and XXH64
/// do with it, never by address. Any thread may call it: its own lock lets any number read at once,
/// and a call writing has it alone.
/// </summary>
internal sealed class SaveBuffer : IDisposable
{
    private ulong _handle;

    /// <summary>A buffer of <paramref name="capacity"/> bytes.</summary>
    internal SaveBuffer(long capacity)
    {
        LoumNative.EnsureCompatible();
        Status.Check(Native.loum_save_buffer_new(capacity, out _handle), "Making a save buffer");
        Capacity = capacity;
    }

    /// <summary>How many bytes it holds.</summary>
    internal long Capacity { get; }

    /// <summary>Copies <paramref name="source"/> in, at <paramref name="offset"/>.</summary>
    internal void Write(long offset, ReadOnlySpan<byte> source) =>
        Status.Check(Native.SaveBufferWrite(_handle, offset, source), "Writing to a save buffer");

    /// <summary>Copies bytes out, from <paramref name="offset"/>, as many as <paramref name="target"/> holds.</summary>
    internal void Read(long offset, Span<byte> target) =>
        Status.Check(Native.SaveBufferRead(_handle, offset, target), "Reading from a save buffer");

    /// <summary>
    /// Compresses <paramref name="size"/> bytes at <paramref name="offset"/>, a whole number of values,
    /// into <paramref name="target"/> from <paramref name="targetOffset"/>; returns how many bytes that took.
    /// </summary>
    internal long Compress(long offset, long size, int width, SaveBuffer target, long targetOffset)
    {
        Status.Check(
            Native.loum_save_buffer_compress(
                _handle,
                offset,
                size,
                width,
                target._handle,
                targetOffset,
                out var written
            ),
            "Compressing a save buffer's block"
        );
        return written;
    }

    /// <summary>
    /// Decompresses the block of <paramref name="size"/> bytes at <paramref name="offset"/> into
    /// <paramref name="target"/> from <paramref name="targetOffset"/>, taking exactly
    /// <paramref name="expected"/> bytes, the size the save's header gives.
    /// </summary>
    internal void Decompress(long offset, long size, SaveBuffer target, long targetOffset, long expected) =>
        Status.Check(
            Native.loum_save_buffer_decompress(_handle, offset, size, target._handle, targetOffset, expected),
            "Decompressing a save buffer's block"
        );

    /// <summary>XXH64 of <paramref name="size"/> bytes at <paramref name="offset"/>.</summary>
    internal ulong Hash(long offset, long size, ulong seed)
    {
        Status.Check(Native.loum_save_buffer_hash(_handle, offset, size, seed, out var hash), "Hashing a save buffer");
        return hash;
    }

    /// <summary>Frees the memory; any later call is refused. Calling it again does nothing.</summary>
    public void Dispose()
    {
        Free();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// A buffer nobody disposed is still freed, but in debug builds it's reported: it may hold 108 MB
    /// the GC can't see, and every buffer has an owner that should have disposed it.
    /// </summary>
    ~SaveBuffer()
    {
#if DEBUG
        // .NET finalizes an object whose constructor threw too: no handle, no buffer to report.
        if (_handle != 0)
            Console.Error.WriteLine("Loum: a SaveBuffer was never disposed. Dispose it (`using var buffer = ...`).");
#endif
        Free();
    }

    private void Free()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0)
            _ = Native.loum_save_buffer_free(handle); // B1: can only fail on a handle that's already gone
    }
}
