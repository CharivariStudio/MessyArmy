/* loum_ecs.h: our flat layer over Flecs. Flecs' own structs never cross it; worlds are checked
 * handles, entities and components plain 64-bit ids. Values come back through out-parameters;
 * no pointer into Flecs' memory is ever returned. Nothing here finds an entity by its name: names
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
 * 1 to LOUM_MAX_LOOPS, or 0 for LOUM_DEFAULT_LOOPS. Their memory is reserved here, once. */
#define LOUM_DEFAULT_LOOPS 16
#define LOUM_MAX_LOOPS 256
LOUM_API LOUM_NODISCARD loum_status loum_ecs_world_new(int32_t max_loops, loum_world* out);
LOUM_API LOUM_NODISCARD loum_status loum_ecs_world_free(loum_world world);

/* What an instance gets from its prefab at spawn. */
#define LOUM_INSTANTIATE_OVERRIDE 0   /* copied into each instance: per-entity state */
#define LOUM_INSTANTIATE_INHERIT 1    /* read from the prefab: shared, never written */

/* A component of `size` bytes. `name` is a "::" path (Messy::Game::NeedValue) of `name_length`
 * bytes, or NULL with length 0 for no name. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_component_new(loum_world world, const char* name,
                                                           int32_t name_length, int32_t size,
                                                           int32_t alignment, int32_t on_instantiate,
                                                           uint64_t* out);

LOUM_API LOUM_NODISCARD loum_status loum_ecs_entity_new(loum_world world, uint64_t* out);
LOUM_API LOUM_NODISCARD loum_status loum_ecs_entity_delete(loum_world world, uint64_t entity);
/* `out` is false for a dead entity; only a bad world is an error. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_is_alive(loum_world world, uint64_t entity, bool* out);

/* A prefab: a template that queries skip and spawns copy. `base` is the prefab it inherits from
 * (its `is` in GD.yaml), or 0. `name` as for components. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_prefab_new(loum_world world, const char* name,
                                                        int32_t name_length, uint64_t base,
                                                        uint64_t* out);

/* Spawns `count` instances of `prefab` in one call, writing their ids to `out` (`out_length`
 * entries, at least `count`). Each instance gets its own copy of the chain's override components
 * and reads the inherited ones from the prefabs. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_spawn(loum_world world, uint64_t prefab, int32_t count,
                                                   uint64_t* out, int32_t out_length);

/* The id of the pair (`first`, `second`), such as (NeedValue, hunger): a component and the entity
 * it's about. Both must be live entities, neither a pair nor a wildcard. The id stays valid while
 * both live; its encoding is Flecs' business, so it's only ever built here. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_pair(loum_world world, uint64_t first, uint64_t second,
                                                  uint64_t* out);

/* `id` is a component or a pair; `size` must be its size (a pair's is its first's). */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_set(loum_world world, uint64_t entity, uint64_t id,
                                                 int32_t size, const void* value);
/* Copies the value, owned or inherited from the entity's prefab, into `out`; LOUM_NOT_FOUND if none. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_get(loum_world world, uint64_t entity, uint64_t id,
                                                 int32_t size, void* out);
LOUM_API LOUM_NODISCARD loum_status loum_ecs_has(loum_world world, uint64_t entity, uint64_t id,
                                                 bool* out);
LOUM_API LOUM_NODISCARD loum_status loum_ecs_remove(loum_world world, uint64_t entity, uint64_t id);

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

/* One term: the component `first`, alone or paired with `second` (an entity) or with the
 * variable `second_var` (0 to LOUM_MAX_VARS - 1, the same index meaning the same value in every
 * term: `$need`). `second` is 0 when `second_var` is set or the term isn't a pair. */
typedef struct loum_term {
    uint64_t first;
    uint64_t second;
    int32_t second_var;
    int32_t inout;
    int32_t oper;
    int32_t source;
} loum_term;

LOUM_API LOUM_NODISCARD loum_status loum_ecs_query_new(loum_world world, const loum_term* terms,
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
 * looping never allocates. While any loop of the world runs, values the entities already have are written at once, while
 * adds, removes and deletes wait and apply in order when the last loop ends; spawning, and
 * creating components, prefabs or queries, are LOUM_ITERATING. Freeing the query or its world
 * ends its loop first. */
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
} loum_chunk;

LOUM_API LOUM_NODISCARD loum_status loum_ecs_iter_begin(loum_world world, uint64_t query);
/* Fills `out` with the next chunk and sets `more`; `more` false once every chunk was given. The
 * pointers in `out` are valid until the next call for this query. */
LOUM_API LOUM_NODISCARD loum_status loum_ecs_iter_next(loum_world world, uint64_t query, loum_chunk* out,
                                                       bool* more);
LOUM_API LOUM_NODISCARD loum_status loum_ecs_iter_end(loum_world world, uint64_t query);

#ifdef __cplusplus
}
#endif

#endif
