// iterations.hpp: starting, stepping and ending a world's query loops, filling a chunk, and reading a chunk's
// columns that aren't its terms (decision 511).

#include "iterations.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>

#include "loum_ecs.h"
#include "status.hpp"

namespace loum::ecs {

auto Iterations::begin(ecs_world_t& world, std::uint64_t query_id, const ecs_query_t& query, bool grouped,
                       std::optional<std::uint64_t> only) noexcept -> Status {
    if (loops_.contains(query_id)) { return Status::query_busy; }
    if (only.has_value() && !grouped) { return Status::bad_argument; }   // Flecs would fail on an ungrouped query
    return loops_.add(query_id, Status::too_many_loops, [&](Loop& loop) -> loum::Status {
        for (std::size_t i = 0; i < loop.vars.size(); ++i) { loop.vars[i] = ecs_query_find_var(&query, var_names[i]); }
        ecs_defer_begin(&world);
        loop.it = ecs_query_iter(&world, &query);
        loop.grouped = grouped;
        if (only.has_value()) {
            ecs_iter_set_group(&loop.it, *only);   // a group no table is in: no chunk (Flecs gives an empty result)
        }
        return Status::ok;
    });
}

auto Iterations::next(std::uint64_t query_id, loum_chunk& out, bool& more) noexcept -> Status {
    return loops_.with(query_id, Status::not_iterating, [&](Loop& loop) -> loum::Status {
        more = !loop.done && ecs_query_next(&loop.it);   // false also frees the iterator
        loop.done = !more;
        if (more) {
            to_chunk(loop, out);
        } else {
            out = loum_chunk{};
        }
        return Status::ok;
    });
}

auto Iterations::columns(const ecs_world_t& world, std::uint64_t query_id, std::span<const std::uint64_t> ids,
                         std::uint64_t relationship, std::span<const void*> out,
                         std::span<std::uint8_t> self) const noexcept -> Status {
    if (out.size() != ids.size() || self.size() != ids.size()) { return Status::bad_argument; }   // I1
    return loops_.with(query_id, Status::not_iterating, [&](const Loop& loop) -> loum::Status {
        const ecs_iter_t& iter = loop.it;
        if (loop.done || iter.count <= 0 || iter.table == nullptr) { return Status::not_iterating; }
        const ecs_entity_t first = std::span{iter.entities, static_cast<std::size_t>(iter.count)}.front();
        // The relationship's target, looked up once, at the first id the rows hold neither themselves nor inherit.
        ecs_entity_t target = 0;
        bool looked = false;
        for (std::size_t i = 0; i < ids.size(); ++i) {
            const void* column = ecs_table_get_id(&world, iter.table, ids[i], iter.offset);
            self[i] = column != nullptr ? 1 : 0;
            if (column == nullptr) {
                // Inherited (LOUM_INSTANTIATE_INHERIT) only: the rows hold none of it, so their prefab's, through IsA;
                // a component their prefab holds and they'd have a copy of gives none here.
                column = ecs_get_id(&world, first, ids[i]);
            }
            if (column == nullptr && relationship != 0) {
                if (!looked) {
                    target = ecs_get_target(&world, first, relationship, 0);
                    looked = true;
                }
                if (target != 0) { column = ecs_get_id(&world, target, ids[i]); }
            }
            // B3: no `out` pointer is a loum_chunk's: the rows' own columns (written in place, as a chunk's fields) and
            // the one value they share (read only) live as long as the chunk's fields, no table moving while a loop
            // runs (decision 29).
            out[i] = column;
        }
        return Status::ok;
    });
}

auto Iterations::end(ecs_world_t& world, std::uint64_t query_id) noexcept -> Status {
    const Status status = loops_.remove(query_id, Status::not_iterating, stop);
    if (status == Status::ok) {
        ecs_defer_end(&world);   // applies the queue when it was the last loop
    }
    return status;
}

void Iterations::end_all(ecs_world_t& world) noexcept {
    loops_.clear([&](Loop& loop) -> void {
        stop(loop);
        ecs_defer_end(&world);
    });
}

void Iterations::stop(Loop& loop) noexcept {
    if (!loop.done) {
        ecs_iter_fini(&loop.it);   // a loop left early (break, exception)
    }
}

// Not const: Flecs reads variables through a mutable iterator.
void Iterations::to_chunk(Loop& loop, loum_chunk& out) noexcept {
    ecs_iter_t& iter = loop.it;
    out = loum_chunk{};
    out.count = iter.count;
    out.entities = iter.entities;
    // Flecs never gives more fields than terms, and query_new allows LOUM_MAX_TERMS; bounded here
    // anyway, against `fields` (I1).
    const auto fields = static_cast<std::int8_t>(std::min<int>(iter.field_count, LOUM_MAX_TERMS));
    for (std::int8_t i = 0; i < fields; ++i) {
        if (!ecs_field_is_set(&iter, i)) { continue; }
        const auto bit = 1U << static_cast<unsigned>(i);
        out.set_mask |= bit;
        if (ecs_field_is_self(&iter, i)) { out.self_mask |= bit; }
        if (const std::size_t size = ecs_field_size(&iter, i); size != 0) {
            out.fields[i] = ecs_field_w_size(&iter, size, i);
        }
    }
    for (std::size_t var = 0; var < loop.vars.size(); ++var) {
        if (loop.vars[var] >= 0) { out.vars[var] = ecs_iter_get_var(&iter, loop.vars[var]); }
    }
    if (loop.grouped) { out.group = ecs_iter_get_group(&iter); }   // only a cached, grouped query has one
}

}   // namespace loum::ecs
