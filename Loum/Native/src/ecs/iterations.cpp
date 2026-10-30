#include "iterations.hpp"

#include <new>

namespace loum::ecs {

Status Iterations::begin(ecs_world_t& world, std::uint64_t id, const ecs_query_t& query) noexcept {
    if (loops_.contains(id)) return Status::query_busy;
    return loops_.add(id, Status::too_many_loops, [&](Loop& loop) {
        for (std::size_t i = 0; i < var_names.size(); ++i) loop.vars[i] = ecs_query_find_var(&query, var_names[i]);
        ecs_defer_begin(&world);
        loop.it = ecs_query_iter(&world, &query);
        return Status::ok;
    });
}

Status Iterations::next(std::uint64_t id, loum_chunk& out, bool& more) noexcept {
    return loops_.with(id, Status::not_iterating, [&](Loop& loop) {
        more = !loop.done && ecs_query_next(&loop.it);   // false also frees the iterator
        loop.done = !more;
        if (more) to_chunk(loop, out);
        else out = loum_chunk{};
        return Status::ok;
    });
}

Status Iterations::end(ecs_world_t& world, std::uint64_t id) noexcept {
    const Status status = loops_.remove(id, Status::not_iterating, stop);
    if (status == Status::ok) ecs_defer_end(&world);   // applies the queue when it was the last loop
    return status;
}

void Iterations::end_all(ecs_world_t& world) noexcept {
    loops_.clear([&](Loop& loop) {
        stop(loop);
        ecs_defer_end(&world);
    });
}

void Iterations::stop(Loop& loop) noexcept {
    if (!loop.done) ecs_iter_fini(&loop.it);   // a loop left early (break, exception)
}

// Not const: Flecs reads variables through a mutable iterator.
void Iterations::to_chunk(Loop& loop, loum_chunk& out) noexcept {
    ecs_iter_t& it = loop.it;
    out = loum_chunk{};
    out.count = it.count;
    out.entities = it.entities;
    for (std::int8_t i = 0; i < it.field_count; ++i) {
        if (!ecs_field_is_set(&it, i)) continue;
        const auto bit = 1u << static_cast<unsigned>(i);
        out.set_mask |= bit;
        if (ecs_field_is_self(&it, i)) out.self_mask |= bit;
        if (const std::size_t size = ecs_field_size(&it, i); size != 0) out.fields[i] = ecs_field_w_size(&it, size, i);
    }
    for (std::size_t v = 0; v < loop.vars.size(); ++v)
        if (loop.vars[v] >= 0) out.vars[v] = ecs_iter_get_var(&it, loop.vars[v]);
}

bool attach_iterations(ecs_world_t& world, std::int32_t max_loops) noexcept {
    auto* owned = new (std::nothrow) Iterations{max_loops};
    if (owned == nullptr) return false;
    if (!owned->reserved()) {
        delete owned;
        return false;
    }
    ecs_set_ctx(&world, owned, [](void* context) { delete static_cast<Iterations*>(context); });   // freed by ecs_fini
    return true;
}

Iterations& iterations(const ecs_world_t& world) noexcept {
    return *static_cast<Iterations*>(ecs_get_ctx(&world));
}

}  // namespace loum::ecs
