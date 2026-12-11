using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Loum.Ecs;

namespace Loum.Interop;

/// <summary>
/// <c>loum_ecs.h</c>: our flat layer over Flecs. Worlds are checked handles (<c>ulong</c>) and
/// every function returns a <see cref="LoumStatus"/>. No pointer in any signature (decision 56):
/// a C buffer with its length is a span, and a function taking one is private behind a wrapper
/// that passes the span's own length, so the two can't disagree.
/// </summary>
internal static partial class Native
{
    // The LOUM_* constants (MaxTerms, DefaultLoops...) are generated from the headers (decision 58).

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_world_new(int maxLoops, int maxPendingDeletes, out ulong world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_world_free(ulong world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_allocations(out long count);

    /// <summary>A component named <paramref name="name"/> (UTF-8, empty for none).</summary>
    internal static LoumStatus ComponentNew(
        ulong world,
        ReadOnlySpan<byte> name,
        int size,
        int alignment,
        int onInstantiate,
        out ulong component
    ) => loum_ecs_component_new(world, name, name.Length, size, alignment, onInstantiate, out component);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_component_new(
        ulong world,
        ReadOnlySpan<byte> name,
        int nameLength,
        int size,
        int alignment,
        int onInstantiate,
        out ulong component
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_component_sparse(ulong world, ulong component);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_entity_new(ulong world, out ulong entity);

    /// <summary>An entity named <paramref name="name"/> (UTF-8, not empty).</summary>
    internal static LoumStatus EntityNewNamed(ulong world, ReadOnlySpan<byte> name, out ulong entity) =>
        loum_ecs_entity_new_named(world, name, name.Length, out entity);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_entity_new_named(
        ulong world,
        ReadOnlySpan<byte> name,
        int nameLength,
        out ulong entity
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_entity_delete(ulong world, ulong entity);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_is_alive(
        ulong world,
        ulong entity,
        [MarshalAs(UnmanagedType.U1)] out bool alive
    );

    /// <summary>A relationship named <paramref name="name"/> (UTF-8, empty for none): its pairs are read up and grouped by (decision 255).</summary>
    internal static LoumStatus RelationshipNew(
        ulong world,
        ReadOnlySpan<byte> name,
        int flags,
        out ulong relationship
    ) => loum_ecs_relationship_new(world, name, name.Length, flags, out relationship);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_relationship_new(
        ulong world,
        ReadOnlySpan<byte> name,
        int nameLength,
        int flags,
        out ulong relationship
    );

    /// <summary>A prefab named <paramref name="name"/> (UTF-8, empty for none).</summary>
    internal static LoumStatus PrefabNew(ulong world, ReadOnlySpan<byte> name, ulong @base, out ulong prefab) =>
        loum_ecs_prefab_new(world, name, name.Length, @base, out prefab);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_prefab_new(
        ulong world,
        ReadOnlySpan<byte> name,
        int nameLength,
        ulong @base,
        out ulong prefab
    );

    /// <summary>As many instances of <paramref name="prefab"/> as <paramref name="into"/> holds.</summary>
    internal static LoumStatus Spawn(ulong world, ulong prefab, Span<Entity> into) =>
        loum_ecs_spawn(world, prefab, into.Length, into, into.Length, 0, 0, default, 0);

    /// <summary>
    /// As many instances as <paramref name="into"/> holds, each with its own value of
    /// <paramref name="component"/>: <paramref name="values"/>, <paramref name="size"/> bytes each,
    /// in the instances' order (decision 140).
    /// </summary>
    internal static LoumStatus Spawn(
        ulong world,
        ulong prefab,
        Span<Entity> into,
        ulong component,
        int size,
        ReadOnlySpan<byte> values
    ) => loum_ecs_spawn(world, prefab, into.Length, into, into.Length, component, size, values, values.Length);

    /// <summary>
    /// As <see cref="Spawn(ulong, ulong, Span{Entity}, ulong, int, ReadOnlySpan{byte})"/>, each instance made without
    /// the ids of <paramref name="removes"/> and with those of <paramref name="adds"/> (#94).
    /// </summary>
    internal static LoumStatus SpawnShaped(
        ulong world,
        ulong prefab,
        Span<Entity> into,
        ulong component,
        int size,
        ReadOnlySpan<byte> values,
        ReadOnlySpan<ulong> removes,
        ReadOnlySpan<ulong> adds
    ) =>
        loum_ecs_spawn_shaped(
            world,
            prefab,
            into.Length,
            into,
            into.Length,
            component,
            size,
            values,
            values.Length,
            removes,
            removes.Length,
            adds,
            adds.Length
        );

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_spawn_shaped(
        ulong world,
        ulong prefab,
        int count,
        Span<Entity> entities,
        int outLength,
        ulong component,
        int size,
        ReadOnlySpan<byte> values,
        int valuesLength,
        ReadOnlySpan<ulong> removes,
        int removeCount,
        ReadOnlySpan<ulong> adds,
        int addCount
    );

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_spawn(
        ulong world,
        ulong prefab,
        int count,
        Span<Entity> entities,
        int outLength,
        ulong component,
        int size,
        ReadOnlySpan<byte> values,
        int valuesLength
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_pair(ulong world, ulong first, ulong second, out ulong pair);

    /// <summary>Sets <paramref name="id"/> to <paramref name="value"/>, its bytes (the native side checks the size).</summary>
    internal static LoumStatus Set(ulong world, ulong entity, ulong id, ReadOnlySpan<byte> value) =>
        loum_ecs_set(world, entity, id, value.Length, value);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_set(
        ulong world,
        ulong entity,
        ulong id,
        int size,
        ReadOnlySpan<byte> value
    );

    /// <summary>Copies <paramref name="id"/>'s value into <paramref name="value"/>, its bytes (the native side checks the size).</summary>
    internal static LoumStatus Get(ulong world, ulong entity, ulong id, Span<byte> value) =>
        loum_ecs_get(world, entity, id, value.Length, value);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_get(ulong world, ulong entity, ulong id, int size, Span<byte> value);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_has(
        ulong world,
        ulong entity,
        ulong id,
        [MarshalAs(UnmanagedType.U1)] out bool has
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_remove(ulong world, ulong entity, ulong id);

    /// <summary>What <paramref name="entity"/> itself holds (loum_ecs.h), the spans all as long; empty ones ask how many.</summary>
    internal static LoumStatus EntityType(
        ulong world,
        ulong entity,
        Span<ulong> firsts,
        Span<ulong> seconds,
        Span<int> sizes,
        out int count
    )
    {
        if (seconds.Length != firsts.Length || sizes.Length != firsts.Length)
            throw new ArgumentException("The spans of a type aren't as long as each other.", nameof(seconds));
        return loum_ecs_entity_type(world, entity, firsts, seconds, sizes, firsts.Length, out count);
    }

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_entity_type(
        ulong world,
        ulong entity,
        Span<ulong> firsts,
        Span<ulong> seconds,
        Span<int> sizes,
        int capacity,
        out int count
    );

    /// <summary>
    /// What to ask for the holders of the sparse <paramref name="component"/> (loum_ecs.h): the id alive at each index a target of
    /// it was noted at, so every live target with a pair, and perhaps a later entity at a dead target's index, with none;
    /// an empty span asks how many.
    /// </summary>
    internal static LoumStatus SparseTargets(ulong world, ulong component, Span<ulong> targets, out int count) =>
        loum_ecs_sparse_targets(world, component, targets, targets.Length, out count);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_sparse_targets(
        ulong world,
        ulong component,
        Span<ulong> targets,
        int capacity,
        out int count
    );

    /// <summary>Notes <paramref name="target"/> ahead of the sparse <paramref name="component"/>'s first pair of it.</summary>
    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_sparse_target_note(ulong world, ulong component, ulong target);

    /// <summary>Whether <paramref name="entity"/> is a plain id whose index Flecs issued and no live entity holds at that generation (loum_ecs.h).</summary>
    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_is_gone(
        ulong world,
        ulong entity,
        [MarshalAs(UnmanagedType.U1)] out bool gone
    );

    /// <summary>Every holder of a sparse id (loum_ecs.h), <paramref name="size"/> bytes a value; empty spans ask how many.</summary>
    internal static LoumStatus SparseHolders(
        ulong world,
        ulong id,
        Span<ulong> holders,
        Span<byte> values,
        int size,
        out int count
    ) => loum_ecs_sparse_holders(world, id, holders, values, values.Length, size, holders.Length, out count);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_sparse_holders(
        ulong world,
        ulong id,
        Span<ulong> holders,
        Span<byte> values,
        long valuesLength,
        int size,
        int capacity,
        out int count
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_add(ulong world, ulong entity, ulong id);

    /// <summary>A query of <paramref name="terms"/>, grouped by the relationship <paramref name="groupBy"/> (0 for none, decision 256).</summary>
    internal static LoumStatus QueryNew(ulong world, ReadOnlySpan<LoumTerm> terms, ulong groupBy, out ulong query) =>
        loum_ecs_query_new(world, terms, terms.Length, groupBy, out query);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_query_new(
        ulong world,
        ReadOnlySpan<LoumTerm> terms,
        int count,
        ulong groupBy,
        out ulong query
    );

    /// <summary>A query of <paramref name="terms"/> for one walk between two ticks: no entity, so it touches no id, and no cache.</summary>
    internal static LoumStatus QueryNewTransient(ulong world, ReadOnlySpan<LoumTerm> terms, out ulong query) =>
        loum_ecs_query_new_transient(world, terms, terms.Length, out query);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_query_new_transient(
        ulong world,
        ReadOnlySpan<LoumTerm> terms,
        int count,
        out ulong query
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_query_free(ulong world, ulong query);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_query_count(ulong world, ulong query, out int count);

    /// <summary>
    /// The query's text into <paramref name="text"/>, as much as fits, and its full length (an
    /// empty span asks the length only).
    /// </summary>
    internal static LoumStatus QueryStr(ulong world, ulong query, Span<byte> text, out int length) =>
        loum_ecs_query_str(world, query, text, text.Length, out length);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_query_str(
        ulong world,
        ulong query,
        Span<byte> text,
        int capacity,
        out int length
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_iter_begin(ulong world, ulong query);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_iter_begin_group(ulong world, ulong query, ulong group);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_iter_next(
        ulong world,
        ulong query,
        ref LoumChunk chunk,
        [MarshalAs(UnmanagedType.U1)] out bool more
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_iter_end(ulong world, ulong query);

    /// <summary>
    /// Decision 511: each of <paramref name="ids"/>' column in the chunk <paramref name="query"/>'s loop last gave, or the
    /// one value its rows share, their prefab's or their <paramref name="relationship"/> target's (loum_ecs.h); the spans
    /// as long.
    /// </summary>
    internal static LoumStatus IterColumns(
        ulong world,
        ulong query,
        ReadOnlySpan<ulong> ids,
        ulong relationship,
        Span<nint> columns,
        Span<byte> self
    )
    {
        if (columns.Length != ids.Length || self.Length != ids.Length)
            throw new ArgumentException("A chunk's columns' spans differ in length.", nameof(columns));
        return loum_ecs_iter_columns(world, query, ids, ids.Length, relationship, columns, self);
    }

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_iter_columns(
        ulong world,
        ulong query,
        ReadOnlySpan<ulong> ids,
        int count,
        ulong relationship,
        Span<nint> columns,
        Span<byte> self
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_explorer_open(ulong world, int frameUs);

    /// <summary>Answers one GET, <paramref name="request"/> its target as the client wrote it (ASCII); its body waits for <see cref="ExplorerReply"/>.</summary>
    internal static LoumStatus ExplorerRequest(ulong world, ReadOnlySpan<byte> request, out int code, out int length) =>
        loum_ecs_explorer_request(world, request, request.Length, out code, out length);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_explorer_request(
        ulong world,
        ReadOnlySpan<byte> request,
        int requestLength,
        out int code,
        out int length
    );

    /// <summary>Copies the last reply's body into <paramref name="into"/>, at least as long, and forgets it.</summary>
    internal static LoumStatus ExplorerReply(ulong world, Span<byte> into) =>
        loum_ecs_explorer_reply(world, into, into.Length);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_explorer_reply(ulong world, Span<byte> into, int capacity);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_explorer_close(ulong world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_explorer_frame_begin(ulong world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_explorer_frame_end(ulong world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_meta_primitive(ulong world, int kind, out ulong type);

    /// <summary>A flags type named <paramref name="name"/>, bit i named by the i-th of <paramref name="nameLengths"/>' slices of <paramref name="names"/>.</summary>
    internal static LoumStatus MetaBits(
        ulong world,
        ReadOnlySpan<byte> name,
        ReadOnlySpan<byte> names,
        ReadOnlySpan<int> nameLengths,
        out ulong type
    ) => loum_ecs_meta_bits(world, name, name.Length, names, names.Length, nameLengths, nameLengths.Length, out type);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_meta_bits(
        ulong world,
        ReadOnlySpan<byte> name,
        int nameLength,
        ReadOnlySpan<byte> names,
        int namesLength,
        ReadOnlySpan<int> nameLengths,
        int count,
        out ulong type
    );

    /// <summary>A struct of members, each a slice of <paramref name="names"/>, a type and a count; <paramref name="component"/> described in place, or 0 for a new type.</summary>
    internal static LoumStatus MetaStruct(
        ulong world,
        ulong component,
        ReadOnlySpan<byte> name,
        ReadOnlySpan<byte> names,
        ReadOnlySpan<int> nameLengths,
        ReadOnlySpan<ulong> types,
        ReadOnlySpan<int> counts,
        out ulong type
    ) =>
        loum_ecs_meta_struct(
            world,
            component,
            name,
            name.Length,
            names,
            names.Length,
            nameLengths,
            types,
            counts,
            types.Length,
            out type
        );

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_ecs_meta_struct(
        ulong world,
        ulong component,
        ReadOnlySpan<byte> name,
        int nameLength,
        ReadOnlySpan<byte> names,
        int namesLength,
        ReadOnlySpan<int> nameLengths,
        ReadOnlySpan<ulong> types,
        ReadOnlySpan<int> counts,
        int count,
        out ulong type
    );
}

/// <summary><c>loum_term</c>: one term of a query, 40 bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct LoumTerm
{
    public ulong First;
    public ulong Second;
    public int SecondVar; // Native.NoVar, or the variable's index
    public int InOut; // LOUM_INOUT_*: Access's values
    public int Oper; // LOUM_OPER_*
    public int Source; // LOUM_SOURCE_*
    public ulong Trav; // the relationship a LOUM_SOURCE_UP term reads up, 0 otherwise
}

/// <summary>
/// <c>loum_chunk</c>: one chunk of a running query, 224 bytes. Its addresses are Flecs' memory,
/// kept as numbers: only ChunkMemory turns them into spans, after the chunk's checks.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct LoumChunk
{
    public int Count;
    public uint SetMask; // bit i: term i matched
    public uint SelfMask; // bit i: term i is one value per row; else one shared value
    private readonly int _reserved;
    public nint Entities; // `Count` entity ids
    public ChunkFields Fields;
    public ChunkVars Vars;
    public ulong Group; // a grouped query's: its tables' target of the relationship, 0 for none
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
