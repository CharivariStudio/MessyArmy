#include "messy_ecs.h"

#include <stdlib.h>
#include <string.h>

#include "flecs.h"

#define W(world) ((ecs_world_t*)(world))

struct messy_iter {
    ecs_iter_t it;
    int32_t done;
};

messy_world* messy_world_new(void) { return (messy_world*)ecs_init(); }

void messy_world_free(messy_world* world) { ecs_fini(W(world)); }

messy_id messy_builtin(int32_t which) {
    switch (which) {
    case MESSY_IS_A: return EcsIsA;
    case MESSY_CHILD_OF: return EcsChildOf;
    case MESSY_WILDCARD: return EcsWildcard;
    case MESSY_ON_INSTANTIATE: return EcsOnInstantiate;
    case MESSY_INHERIT: return EcsInherit;
    case MESSY_ON_DELETE_TARGET: return EcsOnDeleteTarget;
    case MESSY_REMOVE: return EcsRemove;
    default: return 0;
    }
}

messy_id messy_component(messy_world* world, const char* name, int32_t size, int32_t alignment) {
    ecs_entity_desc_t entity = {0};
    entity.name = name;
    entity.use_low_id = true;
    ecs_component_desc_t desc = {0};
    desc.entity = ecs_entity_init(W(world), &entity);
    desc.type.size = size;
    desc.type.alignment = size > 0 ? alignment : 0;
    return ecs_component_init(W(world), &desc);
}

messy_id messy_entity(messy_world* world, const char* name) {
    if (!name) return ecs_new(W(world));
    ecs_entity_desc_t desc = {0};
    desc.name = name;
    return ecs_entity_init(W(world), &desc);
}

messy_id messy_prefab(messy_world* world, const char* name) {
    messy_id e = messy_entity(world, name);
    ecs_add_id(W(world), e, EcsPrefab);
    return e;
}

messy_id messy_lookup(messy_world* world, const char* name) { return ecs_lookup(W(world), name); }

void messy_delete(messy_world* world, messy_id entity) { ecs_delete(W(world), entity); }

int32_t messy_is_alive(messy_world* world, messy_id entity) { return ecs_is_alive(W(world), entity); }

messy_id messy_pair(messy_id first, messy_id second) { return ecs_make_pair(first, second); }

void messy_add(messy_world* world, messy_id entity, messy_id id) { ecs_add_id(W(world), entity, id); }

void messy_remove(messy_world* world, messy_id entity, messy_id id) { ecs_remove_id(W(world), entity, id); }

int32_t messy_has(messy_world* world, messy_id entity, messy_id id) { return ecs_has_id(W(world), entity, id); }

int32_t messy_owns(messy_world* world, messy_id entity, messy_id id) { return ecs_owns_id(W(world), entity, id); }

const void* messy_get(messy_world* world, messy_id entity, messy_id id) { return ecs_get_id(W(world), entity, id); }

void* messy_get_mut(messy_world* world, messy_id entity, messy_id id) { return ecs_get_mut_id(W(world), entity, id); }

void messy_set(messy_world* world, messy_id entity, messy_id id, int32_t size, const void* value) {
    ecs_set_id(W(world), entity, id, (size_t)size, value);
}

messy_id messy_target(messy_world* world, messy_id entity, messy_id relation, int32_t index) {
    return ecs_get_target(W(world), entity, relation, index);
}

void messy_defer_begin(messy_world* world) { ecs_defer_begin(W(world)); }

void messy_defer_end(messy_world* world) { ecs_defer_end(W(world)); }

messy_query* messy_query_new(messy_world* world, const messy_id* terms, int32_t count) {
    ecs_query_desc_t desc = {0};
    for (int32_t i = 0; i < count && i < FLECS_TERM_COUNT_MAX; i++) desc.terms[i].id = terms[i];
    return (messy_query*)ecs_query_init(W(world), &desc);
}

void messy_query_free(messy_query* query) { ecs_query_fini((ecs_query_t*)query); }

int32_t messy_query_count(messy_query* query) { return ecs_query_count((ecs_query_t*)query).entities; }

messy_iter* messy_query_iter(messy_world* world, messy_query* query) {
    messy_iter* iter = (messy_iter*)malloc(sizeof(messy_iter));
    iter->it = ecs_query_iter(W(world), (ecs_query_t*)query);
    iter->done = 0;
    return iter;
}

int32_t messy_iter_next(messy_iter* iter, int32_t* count, const messy_id** entities) {
    if (iter->done) return 0;
    if (!ecs_query_next(&iter->it)) {
        iter->done = 1;  /* an exhausted iterator has already released its resources */
        return 0;
    }
    *count = iter->it.count;
    *entities = iter->it.entities;
    return 1;
}

void* messy_iter_field(messy_iter* iter, int32_t index, int32_t size) {
    return ecs_field_w_size(&iter->it, (size_t)size, (int8_t)index);
}

int32_t messy_iter_field_is_self(messy_iter* iter, int32_t index) {
    return ecs_field_is_self(&iter->it, (int8_t)index);
}

void messy_iter_free(messy_iter* iter) {
    if (!iter->done) ecs_iter_fini(&iter->it);
    free(iter);
}
