// loum_ecs.h's functions. Each one is a thin noexcept shim: it checks every argument, in every
// build (Flecs' own asserts are compiled out in Release), then calls Flecs. A bad call returns a
// status; it never reaches Flecs.

#include <algorithm>
#include <array>
#include <cstring>
#include <memory>
#include <new>
#include <span>
#include <string>
#include <string_view>

#include "iterations.hpp"
#include "loum_ecs.h"
#include "world_registry.hpp"

static_assert(sizeof(bool) == 1, "C# reads a bool out-parameter as one byte");
static_assert(sizeof(loum_world) == 8);
static_assert(sizeof(loum_term) == 32, "C#'s LoumTerm has the same layout");
static_assert(sizeof(loum_chunk) == 216, "C#'s LoumChunk has the same layout");
static_assert(LOUM_MAX_TERMS <= 32, "set_mask and self_mask hold one bit per term");
static_assert(LOUM_MAX_TERMS <= FLECS_TERM_COUNT_MAX && LOUM_MAX_VARS <= FLECS_QUERY_VARIABLE_COUNT_MAX);

namespace {

using loum::ecs::iterations;
using loum::ecs::registry;
using loum::ecs::var_names;

// Runs `body`, turning an escaping exception (only allocation can throw here) into a status.
template <class Body>
[[nodiscard]] loum_status guarded(Body&& body) noexcept {
    try {
        return body();
    } catch (const std::bad_alloc&) {
        return LOUM_OUT_OF_MEMORY;
    } catch (...) {
        return LOUM_FAILED;
    }
}

[[nodiscard]] bool is_alive(const ecs_world_t& world, std::uint64_t entity) noexcept {
    return entity != 0 && !ECS_IS_PAIR(entity) && ecs_is_alive(&world, entity);
}

// A component or pair of this world that holds data, and whose size is `size`.
[[nodiscard]] loum_status check_data(const ecs_world_t& world, std::uint64_t id, std::int32_t size) noexcept {
    if (id == 0 || !ecs_id_is_valid(&world, id)) return LOUM_UNKNOWN_COMPONENT;
    const ecs_type_info_t* info = ecs_get_type_info(&world, id);
    if (info == nullptr) return LOUM_UNKNOWN_COMPONENT;
    return info->size == size ? LOUM_OK : LOUM_WRONG_SIZE;
}

[[nodiscard]] constexpr bool is_power_of_two(std::int32_t value) noexcept {
    return value > 0 && (value & (value - 1)) == 0;
}

// Flecs' match-anything entities: fine in a query term, never in a pair that holds data.
[[nodiscard]] bool is_wildcard(std::uint64_t entity) noexcept {
    return entity == EcsWildcard || entity == EcsAny;
}

[[nodiscard]] bool is_prefab(const ecs_world_t& world, std::uint64_t entity) noexcept {
    return is_alive(world, entity) && ecs_has_id(&world, entity, EcsPrefab);
}

// A live query of this world: an entity that holds Flecs' query object.
[[nodiscard]] const ecs_query_t* find_query(const ecs_world_t& world, std::uint64_t query) noexcept {
    return is_alive(world, query) ? ecs_query_get(&world, query) : nullptr;   // NULL for any other entity
}

[[nodiscard]] constexpr bool in_range(std::int32_t value, std::int32_t first, std::int32_t last) noexcept {
    return value >= first && value <= last;
}

// Checks one term and fills Flecs' version of it.
[[nodiscard]] loum_status to_flecs(const ecs_world_t& world, const loum_term& term, ecs_term_t& out) noexcept {
    if (!in_range(term.inout, LOUM_INOUT_DEFAULT, LOUM_INOUT_INOUT) ||
        !in_range(term.oper, LOUM_OPER_AND, LOUM_OPER_NOT) ||
        !in_range(term.source, LOUM_SOURCE_DEFAULT, LOUM_SOURCE_SELF) ||
        !in_range(term.second_var, LOUM_NO_VAR, LOUM_MAX_VARS - 1) ||
        (term.second_var != LOUM_NO_VAR && term.second != 0) || is_wildcard(term.first) ||
        is_wildcard(term.second))
        return LOUM_BAD_ARGUMENT;
    if (!is_alive(world, term.first) || (term.second != 0 && !is_alive(world, term.second)))
        return LOUM_DEAD_ENTITY;

    constexpr std::array inouts{EcsInOutDefault, EcsIn, EcsOut, EcsInOut};
    constexpr std::array opers{EcsAnd, EcsOptional, EcsNot};
    out.first.id = term.first;
    if (term.second_var != LOUM_NO_VAR) {
        out.second.id = EcsIsVariable;
        out.second.name = var_names[static_cast<std::size_t>(term.second_var)];
    } else if (term.second != 0) {
        out.second.id = term.second;
    }
    if (term.source == LOUM_SOURCE_SELF) out.src.id = EcsThis | EcsSelf;
    out.inout = static_cast<std::int16_t>(inouts[static_cast<std::size_t>(term.inout)]);
    out.oper = static_cast<std::int16_t>(opers[static_cast<std::size_t>(term.oper)]);
    return LOUM_OK;
}

// Spawning and creating components, prefabs or queries change the world in ways a deferred world
// can't queue, so they wait for the loops to end.
[[nodiscard]] bool is_iterating(const ecs_world_t& world) noexcept { return iterations(world).any(); }

// Fills a chunk from Flecs' current one. Not const: Flecs reads variables through a mutable iterator.
void to_chunk(loum::ecs::Iteration& iteration, loum_chunk& out) noexcept {
    ecs_iter_t& it = iteration.it;
    out = loum_chunk{};
    out.count = it.count;
    out.entities = it.entities;
    for (std::int8_t i = 0; i < it.field_count; ++i) {
        if (!ecs_field_is_set(&it, i)) continue;
        const auto bit = 1u << static_cast<unsigned>(i);
        out.set_mask |= bit;
        if (ecs_field_is_self(&it, i)) out.self_mask |= bit;
        if (const std::size_t size = ecs_field_size(&it, i); size != 0)
            out.fields[i] = ecs_field_w_size(&it, size, i);
    }
    for (std::size_t v = 0; v < iteration.vars.size(); ++v)
        if (iteration.vars[v] >= 0) out.vars[v] = ecs_iter_get_var(&it, iteration.vars[v]);
}

// A name passed as pointer + length: NULL with length 0 is no name.
[[nodiscard]] constexpr bool is_valid_name(const char* name, std::int32_t length) noexcept {
    return length >= 0 && (name != nullptr || length == 0);
}

// Flecs wants a NUL-terminated name, or nullptr for none.
[[nodiscard]] std::string to_path(const char* name, std::int32_t length) {
    return std::string{std::string_view{name == nullptr ? "" : name, static_cast<std::size_t>(length)}};
}

// A named or anonymous entity; names are "::" paths and only for debugging.
[[nodiscard]] ecs_entity_t new_entity(ecs_world_t& world, const std::string& path) noexcept {
    ecs_entity_desc_t desc{};
    desc.name = path.empty() ? nullptr : path.c_str();
    desc.sep = "::";
    desc.root_sep = "::";
    return ecs_entity_init(&world, &desc);
}

}  // namespace

extern "C" {

loum_status loum_ecs_world_new(loum_world* out) {
    if (out == nullptr) return LOUM_BAD_ARGUMENT;
    return registry().create(*out);
}

loum_status loum_ecs_world_free(loum_world world) { return registry().destroy(world); }

loum_status loum_ecs_component_new(loum_world handle, const char* name, std::int32_t name_length,
                                   std::int32_t size, std::int32_t alignment,
                                   std::int32_t on_instantiate, std::uint64_t* out) {
    ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (out == nullptr || !is_valid_name(name, name_length)) return LOUM_BAD_ARGUMENT;
    if (size <= 0 || !is_power_of_two(alignment) || size % alignment != 0) return LOUM_BAD_ARGUMENT;
    if (on_instantiate != LOUM_INSTANTIATE_OVERRIDE && on_instantiate != LOUM_INSTANTIATE_INHERIT)
        return LOUM_BAD_ARGUMENT;
    if (is_iterating(*world)) return LOUM_ITERATING;

    return guarded([&] {
        const ecs_entity_t entity = new_entity(*world, to_path(name, name_length));
        if (entity == 0) return LOUM_FAILED;
        if (ecs_has(world, entity, EcsComponent)) return LOUM_ALREADY_EXISTS;

        ecs_component_desc_t component_desc{};
        component_desc.entity = entity;
        component_desc.type.size = size;
        component_desc.type.alignment = alignment;
        const ecs_entity_t component = ecs_component_init(world, &component_desc);
        if (component == 0) return LOUM_FAILED;

        ecs_add_pair(world, component, EcsOnInstantiate,
                     on_instantiate == LOUM_INSTANTIATE_INHERIT ? EcsInherit : EcsOverride);
        *out = component;
        return LOUM_OK;
    });
}

loum_status loum_ecs_entity_new(loum_world handle, std::uint64_t* out) {
    ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (out == nullptr) return LOUM_BAD_ARGUMENT;
    *out = ecs_new(world);
    return LOUM_OK;
}

loum_status loum_ecs_entity_delete(loum_world handle, std::uint64_t entity) {
    ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (!is_alive(*world, entity)) return LOUM_DEAD_ENTITY;
    ecs_delete(world, entity);
    return LOUM_OK;
}

loum_status loum_ecs_is_alive(loum_world handle, std::uint64_t entity, bool* out) {
    const ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (out == nullptr) return LOUM_BAD_ARGUMENT;
    *out = is_alive(*world, entity);
    return LOUM_OK;
}

loum_status loum_ecs_prefab_new(loum_world handle, const char* name, std::int32_t name_length,
                                std::uint64_t base, std::uint64_t* out) {
    ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (out == nullptr || !is_valid_name(name, name_length)) return LOUM_BAD_ARGUMENT;
    if (base != 0 && !is_prefab(*world, base)) return LOUM_NOT_A_PREFAB;
    if (is_iterating(*world)) return LOUM_ITERATING;

    return guarded([&] {
        const ecs_entity_t prefab = new_entity(*world, to_path(name, name_length));
        if (prefab == 0) return LOUM_FAILED;
        ecs_add_id(world, prefab, EcsPrefab);
        if (base != 0) ecs_add_pair(world, prefab, EcsIsA, base);
        *out = prefab;
        return LOUM_OK;
    });
}

loum_status loum_ecs_spawn(loum_world handle, std::uint64_t prefab, std::int32_t count, std::uint64_t* out,
                           std::int32_t out_length) {
    ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (out == nullptr || count <= 0 || out_length < count) return LOUM_BAD_ARGUMENT;
    if (!is_prefab(*world, prefab)) return LOUM_NOT_A_PREFAB;
    if (is_iterating(*world)) return LOUM_ITERATING;   // Flecs' bulk spawn can't be deferred

    const std::span<std::uint64_t> ids{out, static_cast<std::size_t>(count)};
    ecs_bulk_desc_t desc{};
    desc.count = count;
    desc.ids[0] = ecs_pair(EcsIsA, prefab);
    const ecs_entity_t* created = ecs_bulk_init(world, &desc);   // Flecs' storage: copied out at once
    if (created == nullptr) return LOUM_FAILED;
    std::copy_n(created, ids.size(), ids.begin());
    return LOUM_OK;
}

loum_status loum_ecs_pair(loum_world handle, std::uint64_t first, std::uint64_t second, std::uint64_t* out) {
    const ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (out == nullptr || is_wildcard(first) || is_wildcard(second)) return LOUM_BAD_ARGUMENT;
    if (!is_alive(*world, first) || !is_alive(*world, second)) return LOUM_DEAD_ENTITY;
    *out = ecs_pair(first, second);
    return LOUM_OK;
}

loum_status loum_ecs_set(loum_world handle, std::uint64_t entity, std::uint64_t id, std::int32_t size,
                         const void* value) {
    ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (value == nullptr) return LOUM_BAD_ARGUMENT;
    if (!is_alive(*world, entity)) return LOUM_DEAD_ENTITY;
    if (const loum_status status = check_data(*world, id, size); status != LOUM_OK) return status;

    ecs_set_id(world, entity, id, static_cast<std::size_t>(size), value);
    return LOUM_OK;
}

loum_status loum_ecs_get(loum_world handle, std::uint64_t entity, std::uint64_t id, std::int32_t size,
                         void* out) {
    const ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (out == nullptr) return LOUM_BAD_ARGUMENT;
    if (!is_alive(*world, entity)) return LOUM_DEAD_ENTITY;
    if (const loum_status status = check_data(*world, id, size); status != LOUM_OK) return status;

    const void* value = ecs_get_id(world, entity, id);   // owned, or inherited from the prefab
    if (value == nullptr) return LOUM_NOT_FOUND;
    std::memcpy(out, value, static_cast<std::size_t>(size));   // the pointer never leaves this function
    return LOUM_OK;
}

loum_status loum_ecs_has(loum_world handle, std::uint64_t entity, std::uint64_t id, bool* out) {
    const ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (out == nullptr) return LOUM_BAD_ARGUMENT;
    if (!is_alive(*world, entity)) return LOUM_DEAD_ENTITY;
    if (id == 0 || !ecs_id_is_valid(world, id)) return LOUM_UNKNOWN_COMPONENT;
    *out = ecs_has_id(world, entity, id);
    return LOUM_OK;
}

loum_status loum_ecs_remove(loum_world handle, std::uint64_t entity, std::uint64_t id) {
    ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (!is_alive(*world, entity)) return LOUM_DEAD_ENTITY;
    if (id == 0 || !ecs_id_is_valid(world, id)) return LOUM_UNKNOWN_COMPONENT;
    ecs_remove_id(world, entity, id);
    return LOUM_OK;
}

loum_status loum_ecs_query_new(loum_world handle, const loum_term* terms, std::int32_t count, std::uint64_t* out) {
    ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (terms == nullptr || out == nullptr || !in_range(count, 1, LOUM_MAX_TERMS)) return LOUM_BAD_ARGUMENT;
    if (is_iterating(*world)) return LOUM_ITERATING;

    ecs_query_desc_t desc{};
    const std::span<const loum_term> input{terms, static_cast<std::size_t>(count)};
    for (std::size_t i = 0; i < input.size(); ++i)
        if (const loum_status status = to_flecs(*world, input[i], desc.terms[i]); status != LOUM_OK) return status;
    desc.cache_kind = EcsQueryCacheAuto;   // systems run the same queries every tick
    desc.entity = ecs_new(world);

    if (ecs_query_init(world, &desc) == nullptr) {   // a term Flecs can't evaluate
        ecs_delete(world, desc.entity);
        return LOUM_FAILED;
    }
    *out = desc.entity;
    return LOUM_OK;
}

loum_status loum_ecs_query_free(loum_world handle, std::uint64_t query) {
    ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (find_query(*world, query) == nullptr) return LOUM_NOT_A_QUERY;
    (void)iterations(*world).end(*world, query);   // its loop, if one runs: LOUM_NOT_ITERATING is fine
    ecs_delete(world, query);   // frees the query object with it (once every loop ended)
    return LOUM_OK;
}

loum_status loum_ecs_query_count(loum_world handle, std::uint64_t query, std::int32_t* out) {
    const ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (out == nullptr) return LOUM_BAD_ARGUMENT;
    const ecs_query_t* found = find_query(*world, query);
    if (found == nullptr) return LOUM_NOT_A_QUERY;
    *out = ecs_query_count(found).entities;
    return LOUM_OK;
}

loum_status loum_ecs_query_str(loum_world handle, std::uint64_t query, char* out, std::int32_t capacity,
                               std::int32_t* length) {
    const ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (length == nullptr || capacity < 0 || (out == nullptr && capacity != 0)) return LOUM_BAD_ARGUMENT;
    const ecs_query_t* found = find_query(*world, query);
    if (found == nullptr) return LOUM_NOT_A_QUERY;

    const auto free_text = [](char* text) noexcept { ecs_os_free(text); };
    const std::unique_ptr<char, decltype(free_text)> text{ecs_query_str(found), free_text};
    if (text == nullptr) return LOUM_FAILED;
    const std::string_view view{text.get()};
    *length = static_cast<std::int32_t>(view.size());
    std::copy_n(view.begin(), std::min(view.size(), static_cast<std::size_t>(capacity)), out);
    return LOUM_OK;
}

loum_status loum_ecs_iter_begin(loum_world handle, std::uint64_t query) {
    ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    const ecs_query_t* found = find_query(*world, query);
    if (found == nullptr) return LOUM_NOT_A_QUERY;
    return guarded([&] { return iterations(*world).begin(*world, query, *found); });
}

loum_status loum_ecs_iter_next(loum_world handle, std::uint64_t query, loum_chunk* out, bool* more) {
    const ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (out == nullptr || more == nullptr) return LOUM_BAD_ARGUMENT;
    if (find_query(*world, query) == nullptr) return LOUM_NOT_A_QUERY;
    loum::ecs::Iteration* iteration = iterations(*world).find(query);
    if (iteration == nullptr) return LOUM_NOT_ITERATING;

    if (iteration->done || !ecs_query_next(&iteration->it)) {   // false also frees the iterator
        iteration->done = true;
        *out = loum_chunk{};
        *more = false;
        return LOUM_OK;
    }
    to_chunk(*iteration, *out);
    *more = true;
    return LOUM_OK;
}

loum_status loum_ecs_iter_end(loum_world handle, std::uint64_t query) {
    ecs_world_t* world = registry().find(handle);
    if (world == nullptr) return LOUM_BAD_WORLD;
    if (find_query(*world, query) == nullptr) return LOUM_NOT_A_QUERY;
    return iterations(*world).end(*world, query);
}

}  // extern "C"
