using System.Runtime.InteropServices;
using Loum.Interop;

namespace Loum.Tests.Support;

/// <summary>
/// loum_native's C ABI exactly as the headers declare it, raw pointers included, for the tests
/// that call it the way C# never does: NULL out-parameters, lengths that disagree with their
/// buffers, stale chunks (CppRules T1). Loum itself only has safe signatures (decision 56); this
/// mirror lives in the tests, and NativeSignatureTests checks it against the headers too.
/// </summary>
// A3: the raw mirror of the C ABI, its imports and pointers, for the tests that provoke what the
// safe imports can't express (CppRules T1). Test code: it never ships.
internal static unsafe partial class RawNative
{
    static RawNative() => LoumNative.InstallResolver(typeof(RawNative).Assembly);

    [LibraryImport(LoumNative.Library)]
    internal static partial int loum_abi_version();

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_native_allocations(long* count);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_world_new(int maxLoops, int maxPendingDeletes, ulong* world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_world_free(ulong world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_entity_type(
        ulong world,
        ulong entity,
        ulong* firsts,
        ulong* seconds,
        int* sizes,
        int capacity,
        int* count
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_sparse_holders(
        ulong world,
        ulong id,
        ulong* holders,
        void* values,
        long valuesLength,
        int size,
        int capacity,
        int* count
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_allocations(long* count);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_component_new(
        ulong world,
        byte* name,
        int nameLength,
        int size,
        int alignment,
        int onInstantiate,
        ulong* component
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_component_sparse(ulong world, ulong component);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_entity_new(ulong world, ulong* entity);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_entity_new_named(
        ulong world,
        byte* name,
        int nameLength,
        ulong* entity
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_entity_delete(ulong world, ulong entity);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_is_alive(ulong world, ulong entity, byte* alive);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_prefab_new(
        ulong world,
        byte* name,
        int nameLength,
        ulong @base,
        ulong* prefab
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_spawn(
        ulong world,
        ulong prefab,
        int count,
        ulong* entities,
        int outLength,
        ulong component,
        int size,
        void* values,
        int valuesLength
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_spawn_shaped(
        ulong world,
        ulong prefab,
        int count,
        ulong* entities,
        int outLength,
        ulong component,
        int size,
        void* values,
        int valuesLength,
        ulong* removes,
        int removeCount,
        ulong* adds,
        int addCount
    );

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

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_query_new_transient(
        ulong world,
        LoumTerm* terms,
        int count,
        ulong* query
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_sparse_targets(
        ulong world,
        ulong component,
        ulong* targets,
        int capacity,
        int* count
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_sparse_target_note(ulong world, ulong component, ulong target);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_block_check(void* source, long size, long expected);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_is_regular_file(byte* path, int pathLength, byte* regular);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_is_gone(ulong world, ulong entity, byte* gone);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_query_new(
        ulong world,
        LoumTerm* terms,
        int count,
        ulong groupBy,
        ulong* query
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_relationship_new(
        ulong world,
        byte* name,
        int nameLength,
        int flags,
        ulong* relationship
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_iter_begin_group(ulong world, ulong query, ulong group);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_query_free(ulong world, ulong query);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_query_count(ulong world, ulong query, int* count);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_query_str(
        ulong world,
        ulong query,
        byte* text,
        int capacity,
        int* length
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_iter_begin(ulong world, ulong query);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_iter_next(ulong world, ulong query, LoumChunk* chunk, byte* more);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_iter_end(ulong world, ulong query);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_explorer_open(ulong world, int frameUs);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_explorer_request(
        ulong world,
        byte* request,
        int requestLength,
        int* code,
        int* length
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_explorer_reply(ulong world, byte* into, int capacity);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_explorer_close(ulong world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_explorer_frame_begin(ulong world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_explorer_frame_end(ulong world);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_location(byte* name, int nameLength, ulong* location);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_zone_begin(ulong location);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_zone_end();

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_frame();

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_plot(ulong location, long value);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_thread_name(byte* name, int nameLength);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_profile_stop();

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_compress_bound(long size, long* bound);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_compress(
        void* source,
        long size,
        int width,
        void* target,
        long capacity,
        long* written
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_decompress(void* source, long size, void* target, long expected);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_hash(void* data, long size, ulong seed, ulong* hash);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_buffer_new(long capacity, ulong* buffer);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_buffer_free(ulong buffer);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_buffer_write(ulong buffer, long offset, void* source, long size);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_buffer_read(ulong buffer, long offset, void* target, long size);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_save_buffer_compress(
        ulong source,
        long offset,
        long size,
        int width,
        ulong target,
        long targetOffset,
        long* written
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
        ulong* hash
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_meta_primitive(ulong world, int kind, ulong* type);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_meta_bits(
        ulong world,
        byte* name,
        int nameLength,
        byte* names,
        int namesLength,
        int* nameLengths,
        int count,
        ulong* type
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_ecs_meta_struct(
        ulong world,
        ulong component,
        byte* name,
        int nameLength,
        byte* names,
        int namesLength,
        int* nameLengths,
        ulong* types,
        int* counts,
        int count,
        ulong* type
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_path_grid_new(
        int width,
        int height,
        byte* costs,
        long length,
        int searches,
        ulong* grid
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_path_grid_free(ulong grid);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_path_route(
        ulong grid,
        int from,
        int goal,
        int* tiles,
        int capacity,
        int* count,
        long* cost
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_path_next_waypoint(ulong grid, int from, int goal, int* next);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_new(
        int width,
        int height,
        int kinds,
        byte* costs,
        long length,
        int subTiles,
        ulong* masks,
        long masksLength,
        int objectKinds,
        int* shapes,
        long shapesLength,
        int* objects,
        long objectsLength,
        int* radii,
        int searches,
        ulong* mosaic
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_free(ulong mosaic);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_edit(
        ulong mosaic,
        int left,
        int top,
        int width,
        int height,
        byte* costs,
        long length,
        ulong* masks,
        long masksLength,
        int* objects,
        long objectsLength
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_clear(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int toX,
        int toY,
        int* clear
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_masks(ulong mosaic, ulong* masks, long length);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_objects(ulong mosaic, int* objects, int capacity, int* count);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_leaf_pieces(
        ulong mosaic,
        int kind,
        int x,
        int y,
        int* pieces,
        byte* costs,
        int capacity,
        int* count
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_rebuilt(
        ulong mosaic,
        int kind,
        int* tiles,
        long* tilesNs,
        long* wholeNs
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_way_on(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        int* turns,
        int capacity,
        int* count
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_route(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        int* points,
        int capacity,
        int* count,
        long* cost
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_box(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        int* left,
        int* top,
        int* right,
        int* bottom
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_reaches(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        int* reaches
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_tables_hash(ulong mosaic, int kind, ulong* hash);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_storage_hashes(
        ulong mosaic,
        int kind,
        ulong* hashes,
        int capacity,
        int* count
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_costs(ulong mosaic, int kind, byte* costs, long length);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_pieces(
        ulong mosaic,
        int kind,
        int* pieces,
        byte* costs,
        long length
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic_portals(
        ulong mosaic,
        int kind,
        long* leaves,
        int capacity,
        int* count
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_new(
        int width,
        int height,
        int movements,
        byte* costs,
        long length,
        int kinds,
        int* kindMovements,
        int* radii,
        int subTiles,
        ulong* masks,
        long masksLength,
        int objectKinds,
        int* shapes,
        long shapesLength,
        int* objects,
        long objectsLength,
        int searches,
        ulong* mosaic
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_free(ulong mosaic);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_edit(
        ulong mosaic,
        int left,
        int top,
        int width,
        int height,
        byte* costs,
        long length,
        ulong* masks,
        long masksLength,
        int* objects,
        long objectsLength
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_clear(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int toX,
        int toY,
        int* clear
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_masks(ulong mosaic, ulong* masks, long length);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_objects(ulong mosaic, int* objects, int capacity, int* count);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_leaf_pieces(
        ulong mosaic,
        int kind,
        int x,
        int y,
        int* pieces,
        byte* costs,
        int capacity,
        int* count
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_rebuilt(
        ulong mosaic,
        int kind,
        int* tiles,
        long* tilesNs,
        long* wholeNs
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_way_on(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        int* turns,
        int capacity,
        int* count
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_route(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        int* points,
        int capacity,
        int* count,
        long* cost
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_box(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        int* left,
        int* top,
        int* right,
        int* bottom
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_reaches(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        int* reaches
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_tables_hash(ulong mosaic, int kind, ulong* hash);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_storage_hashes(
        ulong mosaic,
        int kind,
        ulong* hashes,
        int capacity,
        int* count
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_costs(ulong mosaic, int movement, byte* costs, long length);

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_pieces(
        ulong mosaic,
        int kind,
        int* pieces,
        byte* costs,
        long length
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_portals(
        ulong mosaic,
        int kind,
        long* leaves,
        int capacity,
        int* count
    );
}
