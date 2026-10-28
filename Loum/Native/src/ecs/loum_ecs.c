#include "loum_ecs.h"
#include "flecs.h"

/* A loum_world is a Flecs world; the cast stays inside this file. */

loum_world* loum_ecs_world_new(void) { return (loum_world*)ecs_init(); }

void loum_ecs_world_free(loum_world* world) { ecs_fini((ecs_world_t*)world); }
