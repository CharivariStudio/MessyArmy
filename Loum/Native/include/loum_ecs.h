/* loum_ecs.h: the only entry point of loum_native. Flat C functions, opaque handles and plain
 * types; Flecs' own structs never cross it. No callback ever goes from native code into C#. */

#ifndef LOUM_ECS_H
#define LOUM_ECS_H

#include <stdint.h>

#if defined(_WIN32)
#  if defined(LOUM_BUILDING)
#    define LOUM_API __declspec(dllexport)
#  else
#    define LOUM_API __declspec(dllimport)
#  endif
#else
#  define LOUM_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct loum_world loum_world;

/* Bumped on every change to this header, and checked by Loum.Ecs at startup. */
#define LOUM_ECS_ABI_VERSION 1
LOUM_API int32_t loum_ecs_abi_version(void);

LOUM_API loum_world* loum_ecs_world_new(void);
LOUM_API void loum_ecs_world_free(loum_world* world);

#ifdef __cplusplus
}
#endif

#endif
