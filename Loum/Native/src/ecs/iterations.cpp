#include "iterations.hpp"

#include <new>
#include <utility>

namespace loum::ecs {

Iteration* Iterations::find(std::uint64_t query) noexcept {
    const auto found = running_.find(query);
    return found == running_.end() ? nullptr : found->second.get();
}

loum_status Iterations::begin(ecs_world_t& world, std::uint64_t id, const ecs_query_t& query) {
    if (running_.contains(id)) return LOUM_QUERY_BUSY;

    auto iteration = std::make_unique<Iteration>();
    for (std::size_t i = 0; i < var_names.size(); ++i) iteration->vars[i] = ecs_query_find_var(&query, var_names[i]);
    Iteration& started = *running_.emplace(id, std::move(iteration)).first->second;   // the last call that can throw

    ecs_defer_begin(&world);
    started.it = ecs_query_iter(&world, &query);
    return LOUM_OK;
}

loum_status Iterations::end(ecs_world_t& world, std::uint64_t id) noexcept {
    const auto found = running_.find(id);
    if (found == running_.end()) return LOUM_NOT_ITERATING;
    const std::unique_ptr<Iteration> iteration = std::move(found->second);
    running_.erase(found);
    finish(world, *iteration);
    return LOUM_OK;
}

void Iterations::end_all(ecs_world_t& world) noexcept {
    for (auto& [id, iteration] : running_) finish(world, *iteration);
    running_.clear();
}

void Iterations::finish(ecs_world_t& world, Iteration& iteration) noexcept {
    if (!iteration.done) ecs_iter_fini(&iteration.it);   // a loop left early (break, exception)
    ecs_defer_end(&world);                              // applies the queue when it's the last loop
}

bool attach_iterations(ecs_world_t& world) noexcept {
    auto* owned = new (std::nothrow) Iterations{};
    if (owned == nullptr) return false;
    ecs_set_ctx(&world, owned, [](void* context) { delete static_cast<Iterations*>(context); });   // freed by ecs_fini
    return true;
}

Iterations& iterations(const ecs_world_t& world) noexcept {
    return *static_cast<Iterations*>(ecs_get_ctx(&world));
}

}  // namespace loum::ecs
