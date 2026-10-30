#include "iterations.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>

#include "loum_ecs.h"
#include "status.hpp"

namespace loum::ecs {

auto Iterations::begin(ecs_world_t& world, std::uint64_t query_id, const ecs_query_t& query) noexcept -> Status {
    if (loops_.contains(query_id)) { return Status::query_busy; }
    return loops_.add(query_id, Status::too_many_loops, [&](Loop& loop) -> loum::Status {
        for (std::size_t i = 0; i < var_names.size(); ++i) { loop.vars[i] = ecs_query_find_var(&query, var_names[i]); }
        ecs_defer_begin(&world);
        loop.it = ecs_query_iter(&world, &query);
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
    for (std::int8_t i = 0; i < iter.field_count; ++i) {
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
}

void attach_iterations(ecs_world_t& world, std::int32_t max_loops) {
    auto owned = std::make_unique<Iterations>(max_loops);
    // Flecs owns it from here, and frees it in ecs_fini through this callback.
    ecs_set_ctx(&world, owned.release(), [](void* context) -> void {
        const std::unique_ptr<Iterations> freed{static_cast<Iterations*>(context)};
    });
}

auto has_iterations(const ecs_world_t& world) noexcept -> bool {
    return ecs_get_ctx(&world) != nullptr;
}

auto iterations(const ecs_world_t& world) noexcept -> Iterations& {
    return *static_cast<Iterations*>(ecs_get_ctx(&world));
}

}   // namespace loum::ecs
