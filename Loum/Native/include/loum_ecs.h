/* loum_ecs.h: our flat layer over Flecs. Flecs' own structs never cross it; worlds are checked
 * handles, entities and components plain 64-bit ids. Values come back through out-parameters;
 * no pointer into Flecs' memory is ever returned but a loop's, its chunk's fields and columns (loum_ecs_iter_next,
 * loum_ecs_iter_columns), valid while the loop runs. Nothing here finds an entity by its name: names
 * are for debugging only and may be empty (see "Names exist in dev builds only"). */

#ifndef LOUM_ECS_H
#define LOUM_ECS_H

#include <stdbool.h>
#include "loum_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/* A world handle: a slot and a generation. A freed world's handle never matches again. 0 is no world. */
typedef uint64_t loum_world;

/* `max_loops`: how many query loops may run at once in the world (see loum_ecs_iter_begin), from
 * 1 to LOUM_MAX_LOOPS, or 0 for LOUM_DEFAULT_LOOPS. `max_pending_deletes`: how many deletes may
 * wait for the loops to end (see loum_ecs_entity_delete), from 1 to LOUM_MAX_PENDING_DELETES, or 0
 * for LOUM_DEFAULT_PENDING_DELETES. Their memory is reserved here, once. */
#define LOUM_DEFAULT_LOOPS 16
#define LOUM_MAX_LOOPS 256
#define LOUM_DEFAULT_PENDING_DELETES 1024
#define LOUM_MAX_PENDING_DELETES 65536
LOUM_API LOUM_NODISCARD loum_status loum_ecs_world_new(int32_t max_loops, int32_t max_pending_deletes,
                                                       loum_world* out);
LOUM_API LOUM_NODISCARD loum_status loum_ecs_world_free(loum_world world);

/* How many allocations Flecs has made in this process, every world together: its malloc, calloc
 * and realloc calls, counted atomically by the allocator we give it. For tests and benchmarks: two
 * readings around a tick tell whether it allocated, provided no other thread uses Flecs meanwhile
 * (decision 49). */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_allocations(int64_t* out);

/* What an instance gets from its prefab at spawn. */
#define LOUM_INSTANTIATE_OVERRIDE 0   /* copied into each instance: per-entity state */
#define LOUM_INSTANTIATE_INHERIT 1    /* read from the prefab: shared, never written */

/* The largest component: far above any real one, so a wrong size can't make Flecs allocate wildly.
 * The alignment is at most what malloc guarantees: Flecs allocates its columns by size only. */
#define LOUM_MAX_COMPONENT_SIZE 65536
#define LOUM_MAX_COMPONENT_ALIGNMENT 16

/* A component of `size` bytes (1 to LOUM_MAX_COMPONENT_SIZE), aligned to `alignment` (a power of
 * two up to LOUM_MAX_COMPONENT_ALIGNMENT, dividing `size`); or, with `size` and `alignment` 0, a
 * tag: no data, only presence, added with loum_ecs_add. `name` is a "::" path
 * (Messy::Game::NeedValue) of `name_length` bytes, or NULL with length 0 for no name: one flat
 * name, for debugging, with no scope entity made for its parts. Each segment holds only ASCII
 * letters, digits, '_' and '-', and isn't "_" or "this" (else LOUM_BAD_ARGUMENT). A name already
 * in use is LOUM_ALREADY_EXISTS. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_component_new(loum_world world, const char* name,
                                                           int32_t name_length, int32_t size,
                                                           int32_t alignment, int32_t on_instantiate,
                                                           uint64_t* out);

/* Keeps a component made by loum_ecs_component_new in Flecs' sparse storage, never fragmenting
 * tables (DontFragment, decisions 253 and 259): an entity taking or losing it, or a pair of it,
 * moves no row, for data few entities hold that changes often (a trait's stacks); no query names
 * it (loum_ecs_query_new). Anything but such a component is LOUM_UNKNOWN_COMPONENT; a tag or
 * a relationship, LOUM_BAD_ARGUMENT. Before any entity has ever held it or a pair of it, either
 * half, and before a query uses it (LOUM_IN_USE): Flecs keeps a component's storage as it first is. Not
 * while a loop runs (LOUM_ITERATING). Again on a sparse one, LOUM_OK. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_component_sparse(loum_world world, uint64_t component);

LOUM_API LOUM_NODISCARD loum_status loum_ecs_entity_new(loum_world world, uint64_t* out);
/* As loum_ecs_entity_new, named `name` (`name_length` bytes): plain segments joined by "::", each
 * of ASCII letters, digits, '_' and '-', only for debugging (decision 44), shown by the Explorer
 * (decision 361). A name in use is LOUM_ALREADY_EXISTS; an empty or bad one, LOUM_BAD_ARGUMENT;
 * while a loop runs, LOUM_ITERATING (a name is looked up). */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_entity_new_named(loum_world world, const char* name,
                                                              int32_t name_length, uint64_t* out);
/* LOUM_IN_USE while a live query uses the entity (a term's component or target, or a
 * relationship it reads up or groups by): free the query first. Deleting a query's entity frees
 * the query. While a loop runs the delete waits for the last loop to end (the entity stays alive
 * until then), and the entity can't be used as a component id or pair target meanwhile
 * (LOUM_DEAD_ENTITY); past the world's max_pending_deletes, LOUM_ITERATING: delete after the loop.
 * A reflection type (loum_ecs_meta_*), its flags and a component it described live as long as
 * their world: LOUM_IN_USE. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_entity_delete(loum_world world, uint64_t entity);
/* `out` is false for a dead entity, and for Flecs' own entities, which every function refuses;
 * only a bad world is an error. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_is_alive(loum_world world, uint64_t entity, bool* out);
/* `out` is true when `entity` is a plain id, not 0, whose index Flecs issued and no live entity holds at that
 * generation: what a save calls a dead reference. False for a live one, for an id with any bit past its index and
 * generation, a pair's or a flag's among them, and for an index never issued: none was ever an entity. Flecs keeps
 * only an index's current generation, so a generation it never reached reads as gone too: no handle Loum gave out
 * holds one, and nothing else can tell. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_is_gone(loum_world world, uint64_t entity, bool* out);

/* A prefab: a template that queries skip and spawns copy. `base` is the prefab it inherits from
 * (its `is` in GD.yaml), or 0: a base with LOUM_MAX_CHAIN bases above it already is
 * LOUM_BAD_ARGUMENT. `name` as for components. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_prefab_new(loum_world world, const char* name,
                                                        int32_t name_length, uint64_t base,
                                                        uint64_t* out);

/* Spawns `count` instances of `prefab` in one call, writing their ids to `out` (`out_length`
 * entries, at least `count`). Each instance gets its own copy of the chain's override components
 * (for an exclusive relationship, the nearest prefab's pair only) and reads the inherited ones
 * from the prefabs. With `component` not 0, each instance also gets
 * its own value of it, read from `values`: `count` values of `size` bytes, the first for the first
 * instance (an entity's SimId, decision 140), within the buffer's `values_length` bytes. It's a
 * per-unit component or pair, checked as loum_ecs_set checks one; a shared one, which lives on
 * prefabs, is LOUM_BAD_ARGUMENT. With `component` 0, `size` and `values_length` are 0 and
 * `values` NULL. A sparse pair's target is noted first, as for loum_ecs_set, so this can be
 * LOUM_OUT_OF_MEMORY with nothing spawned. */
/* After its first spawn, or the first prefab derived from it, a prefab (and every base above it)
 * keeps its list of per-unit components: adding a new one (set or add) or removing one it has is
 * LOUM_ALREADY_SPAWNED, since Flecs keeps building instances and derived prefabs with the list it
 * had then. Their values still change (later spawns copy the new ones), and shared (inherited)
 * components change freely. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_spawn(loum_world world, uint64_t prefab, int32_t count,
                                                   uint64_t* out, int32_t out_length, uint64_t component,
                                                   int32_t size, const void* values, int32_t values_length);

/* Spawns as loum_ecs_spawn does, `component` and its values alike, each instance made in its final table at once
 * (#94): what an instance of `prefab` holds with that column, less the `remove_count` ids of `removes`, each one it
 * holds, then plus the `add_count` ids of `adds`, each one it doesn't hold by then. Each instance's table and values
 * are what loum_ecs_spawn then loum_ecs_remove and loum_ecs_add or loum_ecs_set on each instance give, without the
 * moves, which leave the rows they leave allocated in the prefab's table (a load of units changed in play). Flecs runs
 * none of its on-add work for a row filled straight into a given table, its instantiate among it: a sparse value the
 * chain's prefabs hold isn't copied to it, a prefab's children wouldn't be made (a prefab or a base with any is
 * LOUM_BAD_ARGUMENT), and no OnSet is forwarded (Loum sets no hook or observer). An id to remove is a
 * component, tag or pair of ours, not `component` (else LOUM_UNKNOWN_COMPONENT, or LOUM_BAD_ARGUMENT for one an
 * instance doesn't hold or `component`). An id to add is checked as loum_ecs_add checks a tag or a pair, a
 * relationship's pair as a link from a new instance, which nothing links to yet, or as loum_ecs_set checks a per-unit
 * component or pair holding data, whose value is zeros: neither inherited, nor sparse, nor a tag's pair over a sparse
 * component (LOUM_BAD_ARGUMENT). During a loop it is LOUM_ITERATING, as loum_ecs_spawn is. Each list is NULL when
 * its count is 0. LOUM_FAILED, with nothing spawned, if Flecs makes no table or the rows aren't where it put them; on
 * any status but LOUM_OK, `out` holds no live entity this call made. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_spawn_shaped(loum_world world, uint64_t prefab, int32_t count,
                                                          uint64_t* out, int32_t out_length, uint64_t component,
                                                          int32_t size, const void* values, int32_t values_length,
                                                          const uint64_t* removes, int32_t remove_count,
                                                          const uint64_t* adds, int32_t add_count);

/* The id of the pair (`first`, `second`), such as (NeedValue, hunger): a component and the entity
 * it's about. Both must be live entities, neither a pair nor a wildcard. The id stays valid while
 * both live; its encoding is Flecs' business, so it's only ever built here. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_pair(loum_world world, uint64_t first, uint64_t second,
                                                  uint64_t* out);

/* `id` is a component or a pair; `size` must be its size. A pair's type is its first's, or its
 * second's when the first is a tag (no data); a relationship's pair holds none
 * (LOUM_UNKNOWN_COMPONENT: loum_ecs_add adds it). A tag's pair over a sparse component is
 * LOUM_BAD_ARGUMENT: it would be in no table and under no list of targets, and so in no save. A component
 * inherited from prefabs (LOUM_INSTANTIATE_INHERIT; for a pair, its first's rule) is set on prefabs only, else
 * LOUM_NOT_A_PREFAB. A query's own entity holds nothing (LOUM_BAD_ARGUMENT). A sparse pair the entity doesn't own yet
 * has its target noted first (loum_ecs_sparse_target_note), whose list may have to grow, so this can be
 * LOUM_OUT_OF_MEMORY with nothing set; noting it ahead leaves a set nothing of ours to ask for. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_set(loum_world world, uint64_t entity, uint64_t id,
                                                 int32_t size, const void* value);
/* Copies the value, owned or inherited from the entity's prefab, into `out`; LOUM_NOT_FOUND if none. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_get(loum_world world, uint64_t entity, uint64_t id,
                                                 int32_t size, void* out);
LOUM_API LOUM_NODISCARD loum_status loum_ecs_has(loum_world world, uint64_t entity, uint64_t id,
                                                 bool* out);
LOUM_API LOUM_NODISCARD loum_status loum_ecs_remove(loum_world world, uint64_t entity, uint64_t id);

/* What a save reads between two ticks (decision 392): entity_type and sparse_holders are never part of a tick,
 * and both are LOUM_ITERATING while a loop runs, what's queued not showing.
 *
 * What `entity` itself holds, in its table, as C# may name it: what it inherits from a prefab, a sparse
 * component and Flecs' own ids left out, an (IsA, base) among those. Row i is the component `firsts[i]`,
 * or the pair (`firsts[i]`, `seconds[i]`), 0 for none, of `sizes[i]` bytes, 0 for a tag or a relationship.
 * `count` is how many there are, of which at most `capacity` are written: all three arrays are `capacity`
 * long, and may be NULL with capacity 0, to ask how many. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_entity_type(loum_world world, uint64_t entity, uint64_t* firsts,
                                                         uint64_t* seconds, int32_t* sizes, int32_t capacity,
                                                         int32_t* count);
/* Every holder of a sparse component (loum_ecs_component_sparse), which no query of ours names: of
 * `id`, the component itself or one pair of it (loum_ecs_pair), a prefab that holds it among them. Row i is
 * `holders[i]`, its value at `values` + i * `size`, `size` being the component's (LOUM_WRONG_SIZE otherwise,
 * and LOUM_BAD_ARGUMENT under 1). `count` is how many rows there are, in no promised order, of which at most
 * `capacity` are written: `holders` is `capacity` long and `values` `values_length` bytes, at least `capacity` *
 * `size` (LOUM_BAD_ARGUMENT otherwise); both may be NULL with capacity 0 and values_length 0, to ask how many.
 * It takes one id: Flecs' wildcard walk over a component's pairs stops at the first pair with no holders left,
 * which outlives its last one, so the caller names the targets it knows. Anything but a data component of ours
 * or a live pair of one is LOUM_UNKNOWN_COMPONENT, a wildcard among those; one that isn't sparse is
 * LOUM_BAD_ARGUMENT. It makes a query for the walk, with no entity, so it takes no id. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_sparse_holders(loum_world world, uint64_t id, uint64_t* holders,
                                                            void* values, int64_t values_length, int32_t size,
                                                            int32_t capacity, int32_t* count);
/* What to ask loum_ecs_sparse_holders of for `component`, a sparse component, in no promised order: the id alive at
 * each index a target of it was noted at, whether that has a pair yet or not, a later entity at a dead target's index
 * among them, which simply has no holders. So nothing with a pair is left out, and something with none may be in.
 * loum_ecs_set and loum_ecs_spawn note each target, and every route to a pair passes them. At most `capacity` are
 * written and `count` says how many there are; NULL with capacity 0 asks how many. LOUM_UNKNOWN_COMPONENT for
 * anything but one of ours, LOUM_BAD_ARGUMENT for one that isn't sparse. Not while a loop runs (LOUM_ITERATING):
 * never part of a tick. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_sparse_targets(loum_world world, uint64_t component, uint64_t* targets,
                                                            int32_t capacity, int32_t* count);
/* Notes `target` ahead of `component`'s first pair of it, so this list takes no memory for it in a tick, Flecs
 * still making its own record of the pair then, and a page of it per 64 ids of its holders (decision 404):
 * LOUM_UNKNOWN_COMPONENT and LOUM_BAD_ARGUMENT as above, LOUM_DEAD_ENTITY for a target no pair can have,
 * LOUM_OUT_OF_MEMORY if the list can't grow. Allowed while a loop runs. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_sparse_target_note(loum_world world, uint64_t component, uint64_t target);

/* Adds `id`, a tag or a pair whose first is a tag: an id that holds data is LOUM_BAD_ARGUMENT (set
 * it, with its value). A pair (relationship, target) is a link of a chain Flecs walks: one that
 * would loop back to `entity`, or make a chain longer than LOUM_MAX_CHAIN, is LOUM_BAD_ARGUMENT;
 * while a loop runs it's LOUM_ITERATING, since the links added meanwhile wait unseen. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_add(loum_world world, uint64_t entity, uint64_t id);

/* Queries. A query is an entity of its world (a plain 64-bit id, checked on every call, deleted
 * with its world); its terms are ids and variable indexes, never names. */
#define LOUM_MAX_TERMS 16
#define LOUM_MAX_VARS 8
#define LOUM_NO_VAR (-1)

#define LOUM_INOUT_DEFAULT 0   /* written for owned components, read for shared ones */
#define LOUM_INOUT_IN 1
#define LOUM_INOUT_OUT 2
#define LOUM_INOUT_INOUT 3

#define LOUM_OPER_AND 0
#define LOUM_OPER_OPTIONAL 1
#define LOUM_OPER_NOT 2

#define LOUM_SOURCE_DEFAULT 0  /* the entity, or up its `is` chain for shared components */
#define LOUM_SOURCE_SELF 1     /* the entity itself only */
/* LOUM_SOURCE_UP reads up the entity's `trav` chain, from its target to the first entity holding
 * the component: one value a chunk. With several targets, Flecs tries them by id, each one's
 * chain before the next. */
#define LOUM_SOURCE_UP 2       /* up the entity's `trav` chain: one value a chunk */

/* One term: the component `first`, alone or paired with `second` (an entity) or with the
 * variable `second_var` (0 to LOUM_MAX_VARS - 1, the same index meaning the same value in every
 * term: `$need`). `second` is 0 when `second_var` is set or the term isn't a pair. `trav` is the
 * relationship a LOUM_SOURCE_UP term reads up (loum_ecs_relationship_new), 0 for any other
 * source. */
typedef struct loum_term {
    uint64_t first;
    uint64_t second;
    int32_t second_var;
    int32_t inout;
    int32_t oper;
    int32_t source;
    uint64_t trav;
} loum_term;

/* A relationship (decision 255): an entity whose pairs (relationship, target) a query can read
 * up (LOUM_SOURCE_UP) and group by. A prefab's pair is copied to each instance at spawn, so an
 * instance owns it, which Flecs' traversal needs; a prefab derived from another gets its base's
 * too. `name` as for prefabs. `flags` are its Flecs traits (decision 269): 0, or LOUM_RELATIONSHIP_*
 * values combined with `|`; any other bit is LOUM_BAD_ARGUMENT. While a loop runs, LOUM_ITERATING.
 *
 * Exclusive: an entity has at most one target; adding a pair replaces the one it had, such as
 * the pair a derived prefab got from its base (decision 266).
 *
 * Its pairs make chains, each link from an entity to its target, which Flecs walks up and down;
 * prefabs' bases are links of every chain too. A chain never loops, and C# makes none longer
 * than LOUM_MAX_CHAIN links (loum_ecs_add, loum_ecs_prefab_new); deriving prefabs and spawning
 * add at most LOUM_MAX_CHAIN + 1 below, within Flecs' limit. */
#define LOUM_MAX_CHAIN 63
#define LOUM_RELATIONSHIP_EXCLUSIVE 1   /* one target an entity */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_relationship_new(loum_world world, const char* name,
                                                              int32_t name_length, int32_t flags,
                                                              uint64_t* out);

/* At least one term is LOUM_OPER_AND: a query of only Not and Optional terms would match every
 * entity with no component, Flecs' own included (LOUM_BAD_ARGUMENT). A sparse component
 * (loum_ecs_component_sparse), as a term or as either half of its pair, is LOUM_BAD_ARGUMENT. `group_by`, 0 or a
 * relationship (decision 256), groups the matched tables by the target of the entities'
 * (group_by, target) pair, in no promised order: each chunk then says its group, and
 * loum_ecs_iter_begin_group visits one group alone. An entity with several targets is in the
 * group of the first, by id, only. A grouped query has no variable
 * (LOUM_BAD_ARGUMENT): Flecs can't group the tables of one. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_query_new(loum_world world, const loum_term* terms,
                                                       int32_t count, uint64_t group_by, uint64_t* out);
/* A query for one walk between two ticks (decision 383), the calls below taking it as any query's: with no entity,
 * so making and freeing it touch no id, and no cache, so the world keeps nothing up for it. Being no entity,
 * loum_ecs_entity_delete says LOUM_DEAD_ENTITY of it and loum_ecs_is_alive false. What's refused is as above, but
 * for `group_by`, which it hasn't. Freed by loum_ecs_query_free, or with its world. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_query_new_transient(loum_world world, const loum_term* terms,
                                                                 int32_t count, uint64_t* out);
LOUM_API LOUM_NODISCARD loum_status loum_ecs_query_free(loum_world world, uint64_t query);
/* How many entities the query matches now; an entity counts once per value of its variables. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_query_count(loum_world world, uint64_t query, int32_t* out);
/* The query in Flecs' query language, for debugging: writes up to `capacity` bytes (no NUL) to
 * `out` and the full length to `length`. Call with `out` NULL and capacity 0 to get the length. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_query_str(loum_world world, uint64_t query, char* out,
                                                       int32_t capacity, int32_t* length);

/* Iterating a query, one chunk per call: every matching entity of one table (and, with
 * variables, one value of them). A query runs at most one loop at a time, kept here:
 *
 *   loum_ecs_iter_begin(world, query);              (LOUM_QUERY_BUSY if its loop already runs)
 *   while (loum_ecs_iter_next(world, query, &chunk, &more) == LOUM_OK && more) { ... }
 *   loum_ecs_iter_end(world, query);                (always, also after leaving early)
 *
 * A world runs at most the `max_loops` it was made with at once, else LOUM_TOO_MANY_LOOPS;
 * looping never allocates. While any loop of the world runs, values the entities already have
 * are written at once, while adds, removes and deletes wait and apply in order when the last
 * loop ends; spawning, adding a relationship's pair, creating components, prefabs, named entities,
 * relationships or queries, making a component sparse, describing a type (loum_ecs_meta_bits and
 * loum_ecs_meta_struct) and serving the Explorer are LOUM_ITERATING. Freeing the query or its
 * world ends its loop first. */
typedef struct loum_chunk {
    int32_t count;              /* rows */
    uint32_t set_mask;          /* bit i: term i matched (an Optional term may not, a Not never) */
    uint32_t self_mask;         /* bit i: term i is on the rows themselves, one value per row */
    int32_t reserved;
    const uint64_t* entities;   /* `count` ids */
    /* Term i's values: `count` of them if its self_mask bit is set, else one, shared (from a
     * prefab). NULL when not set or for a component without data. */
    void* fields[LOUM_MAX_TERMS];
    uint64_t vars[LOUM_MAX_VARS];   /* each variable's value in this chunk, 0 when unused */
    uint64_t group;                 /* a grouped query's: the rows' target of its relationship, 0 for rows
                                       without one; always 0 for an ungrouped query */
} loum_chunk;

LOUM_API LOUM_NODISCARD loum_status loum_ecs_iter_begin(loum_world world, uint64_t query);
/* As loum_ecs_iter_begin, visiting only the tables of `group` (a target of the query's group_by
 * relationship, or 0 for entities without one); a group no table is in gives no chunk. A query
 * made without group_by is LOUM_BAD_ARGUMENT; otherwise the same statuses as loum_ecs_iter_begin. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_iter_begin_group(loum_world world, uint64_t query,
                                                               uint64_t group);
/* Fills `out` with the next chunk and sets `more`; `more` false once every chunk was given. The
 * pointers in `out` point into the matched tables, which no call moves while any loop of the
 * world runs: they stay valid until this loop ends (iter_end, or its query or world freed), also
 * after `more` came back false, so a caller may keep every chunk of the loop (Loum's worker pool
 * does, decisions 183 and 185). `set` still writes values in place at once, so a reader on
 * another thread must not overlap any call on this world. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_iter_next(loum_world world, uint64_t query, loum_chunk* out,
                                                       bool* more);
LOUM_API LOUM_NODISCARD loum_status loum_ecs_iter_end(loum_world world, uint64_t query);
/* Decision 511: columns of the chunk `query`'s loop last gave that aren't its terms, a named trait's stats and the
 * words holding its bit, taken once a chunk. For each of the `count` ids (a component or a pair of one, never a tag):
 * `out[i]` the column in the chunk's table at its first row, one value a row, and `self[i]` 1, written in place as a
 * chunk's fields are; else, `self[i]` 0, the one value its rows share, read only: their prefab's (an inherited
 * component), or else, when `relationship` isn't 0, the one the target of their pair with it holds (a type's
 * companion); else NULL. Valid while the loop's chunk is, as its fields are. LOUM_NOT_ITERATING when the query's loop
 * doesn't run, gave no chunk with rows yet, or gave its last; LOUM_BAD_ARGUMENT for a count below 0 or above
 * LOUM_MAX_COLUMNS, arrays missing for a count above 0, a relationship that isn't one of ours, or an id that's a tag,
 * a relationship's pair or a sparse component; LOUM_UNKNOWN_COMPONENT for an id that isn't ours; LOUM_DEAD_ENTITY
 * for an id deleted during the loop. */
#define LOUM_MAX_COLUMNS 256
LOUM_API LOUM_NODISCARD loum_status loum_ecs_iter_columns(loum_world world, uint64_t query, const uint64_t* ids,
                                                          int32_t count, uint64_t relationship, const void** out,
                                                          uint8_t* self);

/* The Flecs Explorer (decisions 261 and 357 to 367): a read-only window on the world, for
 * debugging. loum_ecs_explorer_open makes the world's Flecs REST server, which opens no socket:
 * Loum's own front (C#, decision 362) listens and hands each GET to loum_ecs_explorer_request. A
 * world serving already is LOUM_ALREADY_EXISTS. A release build has no REST server, nor Flecs'
 * HTTP code or statistics (decisions 363 and 365): every loum_ecs_explorer_* is LOUM_UNAVAILABLE
 * there, before anything but the world's check. Opening, answering, a frame's start and end and
 * closing aren't done while a loop runs (LOUM_ITERATING): the REST server reads the world;
 * copying a reply out is. Answering allocates; it is never part of a tick (A1). Freeing the world
 * closes it. */
#define LOUM_EXPLORER_MAX_REQUEST 8192   /* a request's target, in bytes */
#define LOUM_EXPLORER_MAX_PARAMS 32      /* its '?', '&' and '=' in all: what Flecs' parser holds */
#define LOUM_EXPLORER_MAX_FRAME_US 1000000 /* a frame's length on sim time: a tick is at most a second */
/* Starts serving. `frame_us` is the clock of Flecs' statistics' windows and timers (decisions 364
 * and 372): 0 for the wall clock, Flecs measuring each frame; else every frame is that long, the
 * sim's tick in microseconds, 1 to LOUM_EXPLORER_MAX_FRAME_US (LOUM_BAD_ARGUMENT otherwise). Ticks
 * per second and frame time are measured on the wall clock either way. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_explorer_open(loum_world world, int32_t frame_us);
/* Answers one GET. `request` (`request_length` bytes, 1 to LOUM_EXPLORER_MAX_REQUEST) is its target
 * as the client wrote it: "/" and a path, then its parameters, at most LOUM_EXPLORER_MAX_PARAMS of
 * '?', '&' and '=' in all, every byte printable ASCII but a space (LOUM_BAD_ARGUMENT otherwise).
 * Only what reads (decision 359): another path is answered 404 without the REST server. `code` is
 * the reply's HTTP status and `length` its body's size in bytes, waiting for
 * loum_ecs_explorer_reply. A world not serving is LOUM_NOT_FOUND. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_explorer_request(loum_world world, const char* request,
                                                              int32_t request_length, int32_t* code,
                                                              int32_t* length);
/* Copies the last reply's body into `out` (`capacity` bytes, at least its length: LOUM_BAD_ARGUMENT
 * otherwise) and forgets it. None waiting is LOUM_NOT_FOUND. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_explorer_reply(loum_world world, char* out, int32_t capacity);
/* Flecs' statistics around a tick (decisions 358, 364 and 367): _frame_begin opens Flecs' frame,
 * its length the time since the last one, on the wall clock; _frame_end runs Flecs' statistics
 * systems and closes it, so its frame time is the tick's. A world not serving is LOUM_NOT_FOUND; a
 * frame begun while one is open LOUM_ALREADY_EXISTS, one ended with none open LOUM_NOT_FOUND. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_explorer_frame_begin(loum_world world);
LOUM_API LOUM_NODISCARD loum_status loum_ecs_explorer_frame_end(loum_world world);
/* Stops serving, a frame still open closed first. A world not serving is LOUM_NOT_FOUND. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_explorer_close(loum_world world);

/* Reflection, so the Explorer shows a component's values field by field (decision 360). A type is
 * an entity: a primitive's (loum_ecs_meta_primitive), a flags type's (loum_ecs_meta_bits) or a
 * struct's (loum_ecs_meta_struct). Names are lists: `count` of them, each `name_lengths[i]` bytes of
 * `names` in turn (`names_length` bytes in all), each a plain segment (loum_ecs_entity_new_named's)
 * and never twice. Making a type isn't done while a loop runs (LOUM_ITERATING). */
#define LOUM_META_BOOL 1
#define LOUM_META_I8 2
#define LOUM_META_U8 3
#define LOUM_META_I16 4
#define LOUM_META_U16 5
#define LOUM_META_I32 6
#define LOUM_META_U32 7
#define LOUM_META_I64 8
#define LOUM_META_U64 9
#define LOUM_META_F32 10
#define LOUM_META_F64 11
#define LOUM_META_ENTITY 12   /* an entity id, shown by its name */
#define LOUM_META_MAX_MEMBERS 32   /* a struct's members, or a flags type's named bits */

/* The type of a primitive, one of LOUM_META_*. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_meta_primitive(loum_world world, int32_t kind, uint64_t* out);
/* A new 32-bit flags type named `name`, its bit i named by the i-th of `count` names (at most
 * LOUM_META_MAX_MEMBERS); an empty name leaves its bit unnamed, and at least one is named (Flecs
 * makes no flags type of none: LOUM_BAD_ARGUMENT). A name in use is LOUM_ALREADY_EXISTS. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_meta_bits(loum_world world, const char* name,
                                                       int32_t name_length, const char* names,
                                                       int32_t names_length, const int32_t* name_lengths,
                                                       int32_t count, uint64_t* out);
/* A struct of `count` members (1 to LOUM_META_MAX_MEMBERS), laid out as C lays them out: member i
 * named by the i-th name (none empty), of the type `types[i]`, `counts[i]` of it (1 for one, up to
 * 65535 for an array). `component` is one of this world's components, described in place, or 0
 * for a new struct type named `name` (ignored for a component); `out` is the type either way. A
 * component is only described when the members' size is exactly its own and their alignment at
 * most its own (LOUM_WRONG_SIZE otherwise, the component untouched), and only once
 * (LOUM_ALREADY_EXISTS after). Members laid out past LOUM_MAX_COMPONENT_SIZE bytes are
 * LOUM_BAD_ARGUMENT. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_meta_struct(loum_world world, uint64_t component,
                                                         const char* name, int32_t name_length,
                                                         const char* names, int32_t names_length,
                                                         const int32_t* name_lengths, const uint64_t* types,
                                                         const int32_t* counts, int32_t count, uint64_t* out);

#ifdef __cplusplus
}
#endif

#endif
