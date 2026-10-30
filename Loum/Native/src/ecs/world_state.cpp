// world_state.hpp: the query use counts, the deletes waiting for the loops, and attaching the
// state to a world.

#include "world_state.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <span>
#include <utility>
#include <vector>

#include "flecs.h"

#include "loum_ecs.h"
#include "status.hpp"

namespace loum::ecs {

void QueryUses::add(const ecs_world_t& world, std::uint64_t query, std::span<const loum_term> terms) {
    std::vector<std::uint64_t> used;
    const auto use = [&](std::uint64_t entity) -> void {
        for (std::uint64_t scope = entity; scope != 0; scope = ecs_get_parent(&world, scope)) { used.push_back(scope); }
    };
    for (const loum_term& term : terms) {
        use(term.first);
        if (term.second != 0) { use(term.second); }
    }
    // Every allocation first (a zero count left behind by a throw is harmless), then the counting,
    // which can't fail.
    for (const std::uint64_t entity : used) { counts_.try_emplace(entity, 0); }
    const auto [entry, added] = by_query_.emplace(query, std::move(used));
    if (!added) { return; }   // already recorded: a query id is only ever added once
    for (const std::uint64_t entity : entry->second) { ++counts_.find(entity)->second; }
}

void QueryUses::release(std::uint64_t query) noexcept {
    const auto entry = by_query_.find(query);
    if (entry == by_query_.end()) { return; }
    for (const std::uint64_t entity : entry->second) {
        const auto count = counts_.find(entity);
        if (count != counts_.end() && --count->second == 0) { counts_.erase(count); }
    }
    by_query_.erase(entry);
}

auto QueryUses::contains(std::uint64_t query) const noexcept -> bool {
    return by_query_.contains(query);
}

auto QueryUses::is_used_at_or_below(std::uint64_t entity) const noexcept -> bool {
    const auto count = counts_.find(entity);
    return count != counts_.end() && count->second > 0;
}

PendingDeletes::PendingDeletes(std::int32_t capacity) : slots_(static_cast<std::size_t>(capacity)) {}

auto PendingDeletes::pending() const noexcept -> std::span<const std::uint64_t> {
    return std::span{slots_}.first(count_);
}

auto PendingDeletes::add(std::uint64_t entity) noexcept -> Status {
    const auto place = static_cast<std::size_t>(std::ranges::lower_bound(pending(), entity) - pending().begin());
    if (place < count_ && slots_[place] == entity) { return Status::ok; }   // deleted twice: once is enough
    if (count_ == slots_.size()) { return Status::iterating; }
    // Shift the larger ones up by one inside the slots: plain moves of integers, which can't throw.
    const std::span all{slots_};
    std::ranges::move_backward(all.subspan(place, count_ - place),
                               all.begin() + static_cast<std::ptrdiff_t>(count_ + 1));
    slots_[place] = entity;
    ++count_;
    return Status::ok;
}

auto PendingDeletes::contains(std::uint64_t entity) const noexcept -> bool {
    return std::ranges::binary_search(pending(), entity);
}

auto PendingDeletes::is_at_or_above(const ecs_world_t& world, std::uint64_t entity) const noexcept -> bool {
    if (count_ == 0) { return false; }   // no loop deleted anything: the usual case
    for (std::uint64_t scope = entity; scope != 0; scope = ecs_get_parent(&world, scope)) {
        if (contains(scope)) { return true; }
    }
    return false;
}

void attach_state(ecs_world_t& world, std::int32_t max_loops, std::int32_t max_pending_deletes) {
    // Throws std::bad_alloc.
    auto owned = std::make_unique<WorldState>(Iterations{max_loops}, QueryUses{}, PendingDeletes{max_pending_deletes});
    // Flecs owns it from here, and frees it in ecs_fini through this callback.
    ecs_set_ctx(&world, owned.release(), [](void* context) -> void {
        const std::unique_ptr<WorldState> freed{static_cast<WorldState*>(context)};
    });
}

auto has_state(const ecs_world_t& world) noexcept -> bool {
    return ecs_get_ctx(&world) != nullptr;
}

auto state_of(ecs_world_t& world) noexcept -> WorldState& {
    return *static_cast<WorldState*>(ecs_get_ctx(&world));
}

}   // namespace loum::ecs
