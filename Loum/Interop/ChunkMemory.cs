using System.Runtime.CompilerServices;

namespace Loum.Interop;

/// <summary>
/// The one place Loum's C# reads native memory by address (decision 56): a chunk's columns, its
/// entity ids and its shared values, which point into Flecs' tables, and a generated row loop's
/// step from one row's references to the next (decision 510), reached through <c>Loum.Ecs.RowWalk</c>.
/// Everything else crosses the boundary through spans and out-parameters that [LibraryImport] pins.
/// A test keeps <c>unsafe</c> out of every other file of the Loum assembly (UnsafeSurfaceTests).
/// </summary>
/// <remarks>
/// Column and Value check what they can see (a null address, a negative count); what they can't
/// (that the address really holds <c>count</c> values of <c>T</c>) is the caller's
/// check: Query.Chunk compares the term's component and set mask first, and the native side
/// fills the chunk. The spans live as long as the loop's iteration (LOUM2001). The row loop's
/// four steps check nothing: the generated loop bounds them by its chunk's row count, from first
/// references Query.Chunk took after those same checks.
/// <para>
/// Column and Value are inlined on purpose: when Value isn't, the JIT can't see where the shared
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

    /// <summary>
    /// The reference one <typeparamref name="T"/> past <paramref name="current"/>: a generated row loop's step from a
    /// row to the next (decision 510). Its bound isn't checked here: the loop takes it at most its chunk's row count
    /// less one times from the chunk's first row, which <c>Query.Chunk</c> checked once. An optional term a chunk lacks
    /// starts from <see cref="Nothing{T}"/> and is stepped too, never read: its row's <c>Has</c> is the one test.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref T Next<T>(ref T current)
        where T : unmanaged => ref Unsafe.Add(ref current, 1);

    /// <summary>As <see cref="Next{T}(ref T)"/>, for a column read only.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref readonly T NextRead<T>(ref readonly T current)
        where T : unmanaged => ref Unsafe.Add(ref Unsafe.AsRef(in current), 1);

    /// <summary>
    /// The reference <paramref name="index"/> values past <paramref name="first"/>: a generated row's own place in a
    /// column it reads on demand, as its entity (decision 510), the index below the chunk's row count.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref readonly T At<T>(ref readonly T first, int index)
        where T : unmanaged => ref Unsafe.Add(ref Unsafe.AsRef(in first), index);

    /// <summary>
    /// The reference <paramref name="rows"/> values past <paramref name="current"/>: a generated row loop's jump over
    /// rows a term held as bits filters out (decision 511), and a trait's stat stepped by its chunk's step, 1 in its
    /// table, 0 on its type's companion. Its bound is the loop's: past its chunk's rows only from a reference never
    /// read, as <see cref="Next{T}(ref T)"/>'s.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref T Skip<T>(ref T current, int rows)
        where T : unmanaged => ref Unsafe.Add(ref current, rows);

    /// <summary>As <see cref="Skip{T}(ref T, int)"/>, for a column read only.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref readonly T SkipRead<T>(ref readonly T current, int rows)
        where T : unmanaged => ref Unsafe.Add(ref Unsafe.AsRef(in current), rows);

    /// <summary>
    /// A null reference: where a generated row loop starts an optional term its chunk lacks (decision 510), stepped
    /// with the rest and never read, its row's <c>Has</c> saying so; and every reference past a loop's last chunk.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref T Nothing<T>()
        where T : unmanaged => ref Unsafe.NullRef<T>();
}
