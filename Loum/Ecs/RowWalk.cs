using System.ComponentModel;
using System.Runtime.CompilerServices;
using Loum.Interop;
using Loum.Values;

namespace Loum.Ecs;

/// <summary>
/// What a generated row loop steps through (decision 510): each column's reference, taken once a chunk
/// (<see cref="Query.Chunk.First{T}"/>), moved to the next row's, the address arithmetic in ChunkMemory alone (decision
/// 56, CSharpRules A3); a row's own place in a column read on demand; and a stat's row. Its bound is the generated
/// loop's count of its chunk's rows. Doors for generated code only (decision 43): code written by hand is refused
/// (LOUM2006), and loops over a query's rows with <c>foreach</c>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class RowWalk
{
    /// <summary>The next row's reference in a column written in place. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref T Next<T>(ref T current)
        where T : unmanaged => ref ChunkMemory.Next(ref current);

    /// <summary>The next row's reference in a column read only. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref readonly T NextRead<T>(ref readonly T current)
        where T : unmanaged => ref ChunkMemory.NextRead(in current);

    /// <summary>The reference <paramref name="index"/> rows past <paramref name="first"/>, read only. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref readonly T At<T>(ref readonly T first, int index)
        where T : unmanaged => ref ChunkMemory.At(in first, index);

    /// <summary>
    /// The reference <paramref name="rows"/> values on in a column written in place: a jump over rows a term held as bits
    /// filters out, or a trait's stat stepped by its chunk's step (decision 511). For generated code.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref T Skip<T>(ref T current, int rows)
        where T : unmanaged => ref ChunkMemory.Skip(ref current, rows);

    /// <summary>As <see cref="Skip{T}(ref T, int)"/>, in a column read only. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref readonly T SkipRead<T>(ref readonly T current, int rows)
        where T : unmanaged => ref ChunkMemory.SkipRead(in current, rows);

    /// <summary>A null reference: where an optional term a chunk lacks starts, stepped and never read. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref T Nothing<T>()
        where T : unmanaged => ref ChunkMemory.Nothing<T>();

    /// <summary>A row's stat, written in place within its limits, from its five columns' places. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static BoundedRef Stat(ref int value, int min, int max, int flat, int percent) =>
        new(ref value, min, max, flat, percent);

    /// <summary>A row's stat as read, its value modifiers applied (decision 152), from its five columns. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Bounded ReadStat(int value, int min, int max, int flat, int percent) =>
        new(Bounded.Read(value, flat, percent, min, max), min, max, value);
}
