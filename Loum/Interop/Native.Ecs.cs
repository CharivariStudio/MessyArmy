using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Loum.Interop;

/// <summary>
/// <c>loum_ecs.h</c>: our flat layer over Flecs. Worlds are checked handles (<c>ulong</c>), every
/// function returns a <see cref="LoumStatus"/>, and C's one-byte <c>bool</c> arrives as a <c>byte</c>.
/// </summary>
internal static unsafe partial class Native
{
    internal const int InstantiateOverride = 0;
    internal const int InstantiateInherit = 1;

    internal const int DefaultLoops = 16;
    internal const int MaxLoops = 256;
    internal const int DefaultPendingDeletes = 1024;
    internal const int MaxPendingDeletes = 65536;
    internal const int MaxComponentSize = 65536;
    internal const int MaxComponentAlignment = 16;

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_world_new(int maxLoops, int maxPendingDeletes, ulong* world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_world_free(ulong world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_allocations(long* count);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_component_new(ulong world, byte* name, int nameLength, int size,
                                                              int alignment, int onInstantiate, ulong* component);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_entity_new(ulong world, ulong* entity);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_entity_delete(ulong world, ulong entity);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_is_alive(ulong world, ulong entity, byte* alive);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_prefab_new(ulong world, byte* name, int nameLength, ulong @base,
                                                           ulong* prefab);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_spawn(ulong world, ulong prefab, int count, ulong* entities,
                                                      int entitiesLength);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_pair(ulong world, ulong first, ulong second, ulong* pair);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_set(ulong world, ulong entity, ulong id, int size, void* value);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_get(ulong world, ulong entity, ulong id, int size, void* value);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_has(ulong world, ulong entity, ulong id, byte* has);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_remove(ulong world, ulong entity, ulong id);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_add(ulong world, ulong entity, ulong id);

    internal const int MaxTerms = 16;
    internal const int MaxVars = 8;
    internal const int NoVar = -1;

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_query_new(ulong world, LoumTerm* terms, int count, ulong* query);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_query_free(ulong world, ulong query);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_query_count(ulong world, ulong query, int* count);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_query_str(ulong world, ulong query, byte* text, int capacity,
                                                          int* length);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_iter_begin(ulong world, ulong query);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_iter_next(ulong world, ulong query, LoumChunk* chunk, byte* more);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_iter_end(ulong world, ulong query);
}

/// <summary><c>loum_term</c>: one term of a query, 32 bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct LoumTerm
{
    public ulong First;
    public ulong Second;
    public int SecondVar;   // Native.NoVar, or the variable's index
    public int InOut;       // LOUM_INOUT_*: Access's values
    public int Oper;        // LOUM_OPER_*
    public int Source;      // LOUM_SOURCE_*
}

/// <summary><c>loum_chunk</c>: one chunk of a running query, 216 bytes; its pointers are Flecs' memory.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct LoumChunk
{
    public int Count;
    public uint SetMask;      // bit i: term i matched
    public uint SelfMask;     // bit i: term i is one value per row; else one shared value
    private int _reserved;
    public ulong* Entities;
    public ChunkFields Fields;
    public ChunkVars Vars;
}

[InlineArray(Native.MaxTerms)]
internal struct ChunkFields
{
    private nint _element;
}

[InlineArray(Native.MaxVars)]
internal struct ChunkVars
{
    private ulong _element;
}
