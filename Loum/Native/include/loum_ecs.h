/* loum_ecs.h: our flat layer over Flecs. Flecs' own structs never cross it. */

#ifndef LOUM_ECS_H
#define LOUM_ECS_H

#include "loum_native.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct loum_world loum_world;

LOUM_API loum_world* loum_ecs_world_new(void);
LOUM_API void loum_ecs_world_free(loum_world* world);

#ifdef __cplusplus
}
#endif

#endif
