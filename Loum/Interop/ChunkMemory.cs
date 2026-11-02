using System.Runtime.CompilerServices;

namespace Loum.Interop;

/// <summary>
/// The one place Loum's C# reads native memory by address (decision 56): a chunk's columns, its
/// entity ids and its shared values, which point into Flecs' tables. Everything else crosses the
/// boundary through spans and out-parameters that [LibraryImport] pins. A test keeps
/// <c>unsafe</c> out of every other file of the Loum assembly (UnsafeSurfaceTests).
/// </summary>
/// <remarks>
/// Each function checks what it can see (a null address, a negative count); what it can't (that
/// the address really holds <c>count</c> values of <c>T</c>) is the caller's
/// check: Query.Chunk compares the term's component and set mask first, and the native side
/// fills the chunk. The spans live as long as the loop's iteration (LOUM2001).
/// <para>
/// Both functions are inlined on purpose: when Value isn't, the JIT can't see where the shared
/// value lives and reloads it for every row a loop writes, which measured +33% on the needs tick
/// at 1M units (1.48 ms against 1.11; Loum.Benchmarks, TickBenchmarks.Needs).
/// </para>
/// </remarks>
internal static unsafe class ChunkMemory
{
    /// <summary><paramref name="count"/> values of <typeparamref name="T"/> at <paramref name="address"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Span<T> Column<T>(nint address, int count)
        where T : unmanaged
    {
        if (count < 0)
            throw new InvalidOperationException($"A chunk column can't have {count} rows.");
        if (count > 0 && address == 0)
            throw new InvalidOperationException("A chunk column with rows has no address.");
        return new Span<T>((void*)address, count);
    }

    /// <summary>The one value of <typeparamref name="T"/> at <paramref name="address"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref T Value<T>(nint address)
        where T : unmanaged
    {
        if (address == 0)
            throw new InvalidOperationException("A chunk's shared value has no address.");
        return ref *(T*)address;
    }
}
