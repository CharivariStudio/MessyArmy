// loum_ecs.h's functions. Each one is a thin noexcept shim: it checks every argument, in every
// build (Flecs' own asserts are compiled out in Release), then calls Flecs. A bad call returns a
// status; it never reaches Flecs. Inside, statuses are the typed loum::Status; each function's
// body runs in `boundary`, the one place that turns it into the C loum_status.

#include "loum_ecs.h"

#include <algorithm>
#include <array>
#include <cstdint>
#include <cstring>
#include <limits>
#include <memory>
#include <span>
#include <string>
#include <string_view>

#include "iterations.hpp"
#include "loum_native.h"
#include "status.hpp"
#include "world_registry.hpp"

// The sizes C# expects (Loum/Interop/Native.Ecs.cs), each tested there too (B6).
constexpr std::size_t csharp_term_size = 32;
constexpr std::size_t csharp_chunk_size = 216;
static_assert(sizeof(bool) == 1, "C# reads a bool out-parameter as one byte");
static_assert(sizeof(loum_world) == sizeof(std::uint64_t));
static_assert(sizeof(loum_term) == csharp_term_size, "C#'s LoumTerm has the same layout");
static_assert(sizeof(loum_chunk) == csharp_chunk_size, "C#'s LoumChunk has the same layout");
static_assert(LOUM_MAX_TERMS <= std::numeric_limits<decltype(loum_chunk::set_mask)>::digits,
              "set_mask and self_mask hold one bit per term");
static_assert(LOUM_MAX_TERMS <= FLECS_TERM_COUNT_MAX && LOUM_MAX_VARS <= FLECS_QUERY_VARIABLE_COUNT_MAX);

namespace {

using loum::boundary;
using loum::Status;
using loum::ecs::iterations;
using loum::ecs::registry;
using loum::ecs::var_names;

[[nodiscard]] auto is_alive(const ecs_world_t& world, std::uint64_t entity) noexcept -> bool {
    return entity != 0 && !ecs_id_is_pair(entity) && ecs_is_alive(&world, entity);
}

// A component or pair of this world that holds data, and whose size is `size`.
[[nodiscard]] auto check_data(const ecs_world_t& world, std::uint64_t component_id, std::int32_t size) noexcept
    -> Status {
    if (component_id == 0 || !ecs_id_is_valid(&world, component_id)) { return Status::unknown_component; }
    const ecs_type_info_t* info = ecs_get_type_info(&world, component_id);
    if (info == nullptr) { return Status::unknown_component; }
    return info->size == size ? Status::ok : Status::wrong_size;
}

[[nodiscard]] constexpr auto is_power_of_two(std::int32_t value) noexcept -> bool {
    return value > 0 && (value & (value - 1)) == 0;
}

// Flecs' match-anything entities: fine in a query term, never in a pair that holds data.
[[nodiscard]] auto is_wildcard(std::uint64_t entity) noexcept -> bool {
    return entity == EcsWildcard || entity == EcsAny;
}

[[nodiscard]] auto is_prefab(const ecs_world_t& world, std::uint64_t entity) noexcept -> bool {
    return is_alive(world, entity) && ecs_has_id(&world, entity, EcsPrefab);
}

// A live query of this world: an entity that holds Flecs' query object.
[[nodiscard]] auto find_query(const ecs_world_t& world, std::uint64_t query) noexcept -> const ecs_query_t* {
    return is_alive(world, query) ? ecs_query_get(&world, query) : nullptr;   // NULL for any other entity
}

[[nodiscard]] constexpr auto in_range(std::int32_t value, std::int32_t first, std::int32_t last) noexcept -> bool {
    return value >= first && value <= last;
}

// Checks one term and fills Flecs' version of it.
[[nodiscard]] auto to_flecs(const ecs_world_t& world, const loum_term& term, ecs_term_t& out) noexcept -> Status {
    if (!in_range(term.inout, LOUM_INOUT_DEFAULT, LOUM_INOUT_INOUT) ||
        !in_range(term.oper, LOUM_OPER_AND, LOUM_OPER_NOT) ||
        !in_range(term.source, LOUM_SOURCE_DEFAULT, LOUM_SOURCE_SELF) ||
        !in_range(term.second_var, LOUM_NO_VAR, LOUM_MAX_VARS - 1) ||
        (term.second_var != LOUM_NO_VAR && term.second != 0) || is_wildcard(term.first) || is_wildcard(term.second)) {
        return Status::bad_argument;
    }
    if (!is_alive(world, term.first) || (term.second != 0 && !is_alive(world, term.second))) {
        return Status::dead_entity;
    }

    constexpr std::array inouts{EcsInOutDefault, EcsIn, EcsOut, EcsInOut};
    constexpr std::array opers{EcsAnd, EcsOptional, EcsNot};
    out.first.id = term.first;
    if (term.second_var != LOUM_NO_VAR) {
        out.second.id = EcsIsVariable;
        out.second.name = var_names[static_cast<std::size_t>(term.second_var)];
    } else if (term.second != 0) {
        out.second.id = term.second;
    }
    if (term.source == LOUM_SOURCE_SELF) { out.src.id = EcsThis | EcsSelf; }
    out.inout = static_cast<std::int16_t>(inouts[static_cast<std::size_t>(term.inout)]);
    out.oper = static_cast<std::int16_t>(opers[static_cast<std::size_t>(term.oper)]);
    return Status::ok;
}

// Spawning and creating components, prefabs or queries change the world in ways a deferred world
// can't queue, so they wait for the loops to end.
[[nodiscard]] auto is_iterating(const ecs_world_t& world) noexcept -> bool {
    return iterations(world).any();
}

// A name passed as pointer + length: NULL with length 0 is no name.
[[nodiscard]] constexpr auto is_valid_name(const char* name, std::int32_t length) noexcept -> bool {
    return length >= 0 && (name != nullptr || length == 0);
}

// Flecs wants a NUL-terminated name, or nullptr for none.
[[nodiscard]] auto to_path(const char* name, std::int32_t length) -> std::string {
    return std::string{std::string_view{name == nullptr ? "" : name, static_cast<std::size_t>(length)}};
}

// A named or anonymous entity; names are "::" paths and only for debugging.
[[nodiscard]] auto new_entity(ecs_world_t& world, const std::string& path) noexcept -> ecs_entity_t {
    ecs_entity_desc_t desc{};
    desc.name = path.empty() ? nullptr : path.c_str();
    desc.sep = "::";
    desc.root_sep = "::";
    return ecs_entity_init(&world, &desc);
}

}   // namespace

extern "C" {

auto loum_ecs_world_new(std::int32_t max_loops, loum_world* out) -> loum_status {
    return boundary([&]() -> Status {
        if (out == nullptr || !in_range(max_loops, 0, LOUM_MAX_LOOPS)) { return Status::bad_argument; }
        return registry().create(max_loops == 0 ? LOUM_DEFAULT_LOOPS : max_loops, *out);
    });
}

auto loum_ecs_world_free(loum_world world) -> loum_status {
    return boundary([&]() -> Status { return registry().destroy(world); });
}

auto loum_ecs_component_new(loum_world handle, const char* name, std::int32_t name_length, std::int32_t size,
                            std::int32_t alignment, std::int32_t on_instantiate, std::uint64_t* out) -> loum_status {
    return boundary([&]() -> Status {
        ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (out == nullptr || !is_valid_name(name, name_length)) { return Status::bad_argument; }
        if (size <= 0 || !is_power_of_two(alignment) || size % alignment != 0) { return Status::bad_argument; }
        if (on_instantiate != LOUM_INSTANTIATE_OVERRIDE && on_instantiate != LOUM_INSTANTIATE_INHERIT) {
            return Status::bad_argument;
        }
        if (is_iterating(*world)) { return Status::iterating; }

        const ecs_entity_t entity = new_entity(*world, to_path(name, name_length));
        if (entity == 0) { return Status::failed; }
        if (ecs_has(world, entity, EcsComponent)) { return Status::already_exists; }

        ecs_component_desc_t component_desc{};
        component_desc.entity = entity;
        component_desc.type.size = size;
        component_desc.type.alignment = alignment;
        const ecs_entity_t component = ecs_component_init(world, &component_desc);
        if (component == 0) { return Status::failed; }

        ecs_add_pair(world, component, EcsOnInstantiate,
                     on_instantiate == LOUM_INSTANTIATE_INHERIT ? EcsInherit : EcsOverride);
        *out = component;
        return Status::ok;
    });
}

auto loum_ecs_entity_new(loum_world handle, std::uint64_t* out) -> loum_status {
    return boundary([&]() -> Status {
        ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (out == nullptr) { return Status::bad_argument; }
        *out = ecs_new(world);
        return Status::ok;
    });
}

auto loum_ecs_entity_delete(loum_world handle, std::uint64_t entity) -> loum_status {
    return boundary([&]() -> Status {
        ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (!is_alive(*world, entity)) { return Status::dead_entity; }
        ecs_delete(world, entity);
        return Status::ok;
    });
}

auto loum_ecs_is_alive(loum_world handle, std::uint64_t entity, bool* out) -> loum_status {
    return boundary([&]() -> Status {
        const ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (out == nullptr) { return Status::bad_argument; }
        *out = is_alive(*world, entity);
        return Status::ok;
    });
}

auto loum_ecs_prefab_new(loum_world handle, const char* name, std::int32_t name_length, std::uint64_t base,
                         std::uint64_t* out) -> loum_status {
    return boundary([&]() -> Status {
        ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (out == nullptr || !is_valid_name(name, name_length)) { return Status::bad_argument; }
        if (base != 0 && !is_prefab(*world, base)) { return Status::not_a_prefab; }
        if (is_iterating(*world)) { return Status::iterating; }

        const ecs_entity_t prefab = new_entity(*world, to_path(name, name_length));
        if (prefab == 0) { return Status::failed; }
        ecs_add_id(world, prefab, EcsPrefab);
        if (base != 0) { ecs_add_pair(world, prefab, EcsIsA, base); }
        *out = prefab;
        return Status::ok;
    });
}

auto loum_ecs_spawn(loum_world handle, std::uint64_t prefab, std::int32_t count, std::uint64_t* out,
                    std::int32_t out_length) -> loum_status {
    return boundary([&]() -> Status {
        ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (out == nullptr || count <= 0 || out_length < count) { return Status::bad_argument; }
        if (!is_prefab(*world, prefab)) { return Status::not_a_prefab; }
        if (is_iterating(*world)) {
            return Status::iterating;   // Flecs' bulk spawn can't be deferred
        }

        const std::span<std::uint64_t> ids{out, static_cast<std::size_t>(count)};
        ecs_bulk_desc_t desc{};
        desc.count = count;
        desc.ids[0] = ecs_pair(EcsIsA, prefab);
        const ecs_entity_t* created = ecs_bulk_init(world, &desc);   // Flecs' storage: copied out at once
        if (created == nullptr) { return Status::failed; }
        std::copy_n(created, ids.size(), ids.begin());
        return Status::ok;
    });
}

auto loum_ecs_pair(loum_world handle, std::uint64_t first, std::uint64_t second, std::uint64_t* out) -> loum_status {
    return boundary([&]() -> Status {
        const ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (out == nullptr || is_wildcard(first) || is_wildcard(second)) { return Status::bad_argument; }
        if (!is_alive(*world, first) || !is_alive(*world, second)) { return Status::dead_entity; }
        *out = ecs_pair(first, second);
        return Status::ok;
    });
}

auto loum_ecs_set(loum_world handle, std::uint64_t entity, std::uint64_t component_id, std::int32_t size,
                  const void* value) -> loum_status {
    return boundary([&]() -> Status {
        ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (value == nullptr) { return Status::bad_argument; }
        if (!is_alive(*world, entity)) { return Status::dead_entity; }
        if (const Status status = check_data(*world, component_id, size); status != Status::ok) { return status; }

        ecs_set_id(world, entity, component_id, static_cast<std::size_t>(size), value);
        return Status::ok;
    });
}

auto loum_ecs_get(loum_world handle, std::uint64_t entity, std::uint64_t component_id, std::int32_t size, void* out)
    -> loum_status {
    return boundary([&]() -> Status {
        const ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (out == nullptr) { return Status::bad_argument; }
        if (!is_alive(*world, entity)) { return Status::dead_entity; }
        if (const Status status = check_data(*world, component_id, size); status != Status::ok) { return status; }

        const void* value = ecs_get_id(world, entity, component_id);   // owned, or inherited from the prefab
        if (value == nullptr) { return Status::not_found; }
        std::memcpy(out, value, static_cast<std::size_t>(size));   // the pointer never leaves this function
        return Status::ok;
    });
}

auto loum_ecs_has(loum_world handle, std::uint64_t entity, std::uint64_t component_id, bool* out) -> loum_status {
    return boundary([&]() -> Status {
        const ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (out == nullptr) { return Status::bad_argument; }
        if (!is_alive(*world, entity)) { return Status::dead_entity; }
        if (component_id == 0 || !ecs_id_is_valid(world, component_id)) { return Status::unknown_component; }
        *out = ecs_has_id(world, entity, component_id);
        return Status::ok;
    });
}

auto loum_ecs_remove(loum_world handle, std::uint64_t entity, std::uint64_t component_id) -> loum_status {
    return boundary([&]() -> Status {
        ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (!is_alive(*world, entity)) { return Status::dead_entity; }
        if (component_id == 0 || !ecs_id_is_valid(world, component_id)) { return Status::unknown_component; }
        ecs_remove_id(world, entity, component_id);
        return Status::ok;
    });
}

auto loum_ecs_query_new(loum_world handle, const loum_term* terms, std::int32_t count, std::uint64_t* out)
    -> loum_status {
    return boundary([&]() -> Status {
        ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (terms == nullptr || out == nullptr || !in_range(count, 1, LOUM_MAX_TERMS)) { return Status::bad_argument; }
        if (is_iterating(*world)) { return Status::iterating; }

        ecs_query_desc_t desc{};
        const std::span<const loum_term> input{terms, static_cast<std::size_t>(count)};
        for (std::size_t i = 0; i < input.size(); ++i) {
            if (const Status status = to_flecs(*world, input[i], desc.terms[i]); status != Status::ok) {
                return status;
            }
        }
        desc.cache_kind = EcsQueryCacheAuto;   // systems run the same queries every tick
        desc.entity = ecs_new(world);

        if (ecs_query_init(world, &desc) == nullptr) {   // a term Flecs can't evaluate
            ecs_delete(world, desc.entity);
            return Status::failed;
        }
        *out = desc.entity;
        return Status::ok;
    });
}

auto loum_ecs_query_free(loum_world handle, std::uint64_t query) -> loum_status {
    return boundary([&]() -> Status {
        ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (find_query(*world, query) == nullptr) { return Status::not_a_query; }
        (void)iterations(*world).end(*world, query);   // its loop, if one runs: Status::not_iterating is fine
        ecs_delete(world, query);                      // frees the query object with it (once every loop ended)
        return Status::ok;
    });
}

auto loum_ecs_query_count(loum_world handle, std::uint64_t query, std::int32_t* out) -> loum_status {
    return boundary([&]() -> Status {
        const ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (out == nullptr) { return Status::bad_argument; }
        const ecs_query_t* found = find_query(*world, query);
        if (found == nullptr) { return Status::not_a_query; }
        *out = ecs_query_count(found).entities;
        return Status::ok;
    });
}

auto loum_ecs_query_str(loum_world handle, std::uint64_t query, char* out, std::int32_t capacity, std::int32_t* length)
    -> loum_status {
    return boundary([&]() -> Status {
        const ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (length == nullptr || capacity < 0 || (out == nullptr && capacity != 0)) { return Status::bad_argument; }
        const ecs_query_t* found = find_query(*world, query);
        if (found == nullptr) { return Status::not_a_query; }

        const auto free_text = [](char* text) noexcept -> void {
            ecs_os_free(text);
        };
        const std::unique_ptr<char, decltype(free_text)> text{ecs_query_str(found), free_text};
        if (text == nullptr) { return Status::failed; }
        const std::string_view view{text.get()};
        *length = static_cast<std::int32_t>(view.size());
        std::copy_n(view.begin(), std::min(view.size(), static_cast<std::size_t>(capacity)), out);
        return Status::ok;
    });
}

auto loum_ecs_iter_begin(loum_world handle, std::uint64_t query) -> loum_status {
    return boundary([&]() -> Status {
        ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        const ecs_query_t* found = find_query(*world, query);
        if (found == nullptr) { return Status::not_a_query; }
        return iterations(*world).begin(*world, query, *found);
    });
}

auto loum_ecs_iter_next(loum_world handle, std::uint64_t query, loum_chunk* out, bool* more) -> loum_status {
    return boundary([&]() -> Status {
        const ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (out == nullptr || more == nullptr) { return Status::bad_argument; }
        if (find_query(*world, query) == nullptr) { return Status::not_a_query; }
        return iterations(*world).next(query, *out, *more);
    });
}

auto loum_ecs_iter_end(loum_world handle, std::uint64_t query) -> loum_status {
    return boundary([&]() -> Status {
        ecs_world_t* world = registry().find(handle);
        if (world == nullptr) { return Status::bad_world; }
        if (find_query(*world, query) == nullptr) { return Status::not_a_query; }
        return iterations(*world).end(*world, query);
    });
}

}   // extern "C"
