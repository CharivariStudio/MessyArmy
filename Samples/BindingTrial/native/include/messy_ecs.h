/* The C layer the C# binding sits on: flat functions, opaque handles, plain types only.
 * It hides Flecs' own structs (ecs_iter_t, descriptors) so C# never depends on their layout,
 * and nothing in it calls back into the caller. */
#ifndef MESSY_ECS_H
#define MESSY_ECS_H

#include <stdint.h>

#if defined(_WIN32)
#define MESSY_API __declspec(dllexport)
#else
#define MESSY_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef uint64_t messy_id;
typedef struct messy_world messy_world;
typedef struct messy_query messy_query;
typedef struct messy_iter messy_iter;

enum messy_builtin {
    MESSY_IS_A = 0,
    MESSY_CHILD_OF = 1,
    MESSY_WILDCARD = 2,
    MESSY_ON_INSTANTIATE = 3,
    MESSY_INHERIT = 4,
    MESSY_ON_DELETE_TARGET = 5,
    MESSY_REMOVE = 6,
};

MESSY_API messy_world* messy_world_new(void);
MESSY_API void messy_world_free(messy_world* world);
MESSY_API messy_id messy_builtin(int32_t which);

/* A component with data (size > 0) or a tag (size 0). */
MESSY_API messy_id messy_component(messy_world* world, const char* name, int32_t size, int32_t alignment);

MESSY_API messy_id messy_entity(messy_world* world, const char* name); /* name may be NULL */
MESSY_API messy_id messy_prefab(messy_world* world, const char* name);
MESSY_API messy_id messy_lookup(messy_world* world, const char* name);
MESSY_API void messy_delete(messy_world* world, messy_id entity);
MESSY_API int32_t messy_is_alive(messy_world* world, messy_id entity);

MESSY_API messy_id messy_pair(messy_id first, messy_id second);
MESSY_API void messy_add(messy_world* world, messy_id entity, messy_id id);
MESSY_API void messy_remove(messy_world* world, messy_id entity, messy_id id);
MESSY_API int32_t messy_has(messy_world* world, messy_id entity, messy_id id);
MESSY_API int32_t messy_owns(messy_world* world, messy_id entity, messy_id id);
MESSY_API const void* messy_get(messy_world* world, messy_id entity, messy_id id);
MESSY_API void* messy_get_mut(messy_world* world, messy_id entity, messy_id id);
MESSY_API void messy_set(messy_world* world, messy_id entity, messy_id id, int32_t size, const void* value);
MESSY_API messy_id messy_target(messy_world* world, messy_id entity, messy_id relation, int32_t index);

MESSY_API void messy_defer_begin(messy_world* world);
MESSY_API void messy_defer_end(messy_world* world);

/* A query over `count` ids (components, tags or pairs), every term owned or inherited. */
MESSY_API messy_query* messy_query_new(messy_world* world, const messy_id* terms, int32_t count);
MESSY_API void messy_query_free(messy_query* query);
MESSY_API int32_t messy_query_count(messy_query* query);

/* Iteration in blocks: each block is one table; fields are contiguous arrays of `count`. */
MESSY_API messy_iter* messy_query_iter(messy_world* world, messy_query* query);
MESSY_API int32_t messy_iter_next(messy_iter* iter, int32_t* count, const messy_id** entities);
MESSY_API void* messy_iter_field(messy_iter* iter, int32_t index, int32_t size);
MESSY_API int32_t messy_iter_field_is_self(messy_iter* iter, int32_t index);
MESSY_API void messy_iter_free(messy_iter* iter);

/* A C++ kernel: one step toward the goal on each axis, for `count` units (x, y int32 pairs). */
MESSY_API void messy_kernel_walk(int32_t count, int32_t* pos, const int32_t* goal);
/* Trial kernel for the speed comparison: decrements and clamps StatV.raw. */
MESSY_API void messy_kernel_decay(int32_t count, void* stats);
/* Trial kernel: decrements and clamps `count` raw values against limits shared by the block. */
MESSY_API void messy_kernel_decay_lean(int32_t count, int64_t* raw, int64_t min, int64_t max);

#ifdef __cplusplus
}
#endif

#endif
