// world_state.hpp: the query use counts, the deletes waiting for the loops, a walk's queries with no entity, each
// sparse component's targets, and attaching the state to a world.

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

void QueryUses::add(std::uint64_t query, std::span<const loum_term> terms, std::uint64_t group_by) {
    constexpr std::size_t ids_per_term = 3;   // its component, its fixed target, the relationship it reads up
    std::vector<std::uint64_t> used;
    used.reserve((terms.size() * ids_per_term) + 1);
    for (const loum_term& term : terms) {
        used.push_back(term.first);
        if (term.second != 0) { used.push_back(term.second); }
        if (term.trav != 0) { used.push_back(term.trav); }
    }
    if (group_by != 0) { used.push_back(group_by); }
    // Every allocation first (a zero count left behind by a throw is harmless), then the counting,
    // which can't fail.
    for (const std::uint64_t entity : used) { counts_.try_emplace(entity, 0); }
    const auto [entry, added] = by_query_.emplace(query, Entry{.used = std::move(used), .group_by = group_by});
    if (!added) { return; }   // already recorded: a query id is only ever added once
    for (const std::uint64_t entity : entry->second.used) { ++counts_.find(entity)->second; }
}

void QueryUses::release(std::uint64_t query) noexcept {
    const auto entry = by_query_.find(query);
    if (entry == by_query_.end()) { return; }
    for (const std::uint64_t entity : entry->second.used) {
        const auto count = counts_.find(entity);
        if (count != counts_.end() && --count->second == 0) { counts_.erase(count); }
    }
    by_query_.erase(entry);
}

auto QueryUses::contains(std::uint64_t query) const noexcept -> bool {
    return by_query_.contains(query);
}

auto QueryUses::group_by(std::uint64_t query) const noexcept -> std::uint64_t {
    const auto entry = by_query_.find(query);
    return entry == by_query_.end() ? 0 : entry->second.group_by;
}

auto QueryUses::is_used(std::uint64_t entity) const noexcept -> bool {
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
    return count_ != 0 && std::ranges::binary_search(pending(), entity);   // empty: the usual case
}

void attach_state(ecs_world_t& world, std::int32_t max_loops, std::int32_t max_pending_deletes) {
    // Throws std::bad_alloc.
    auto owned = std::make_unique<WorldState>(Iterations{max_loops}, QueryUses{}, PendingDeletes{max_pending_deletes});
    // The spawned mark: under Flecs' own scope, so C# never reaches it, and never copied from a
    // prefab to its instances.
    owned->spawned = ecs_new_w_pair(&world, EcsChildOf, EcsFlecs);
    ecs_set_name(&world, owned->spawned, "loum_spawned");   // the Explorer shows it by name (decision 361)
    ecs_add_pair(&world, owned->spawned, EcsOnInstantiate, EcsDontInherit);
    // Flecs owns it from here, and frees it in ecs_fini through this callback.
    ecs_set_ctx(&world, owned.release(), [](void* context) -> void {
        const std::unique_ptr<WorldState> freed{static_cast<WorldState*>(context)};
    });
}

auto TransientQueries::add(OwnedQuery query) -> std::uint64_t {
    // A flag bit no entity's id holds (is_ours refuses it): no call taking an entity can mistake this for one.
    constexpr std::uint64_t handle_flag = std::uint64_t{1} << 62U;
    static_assert((handle_flag & ECS_ID_FLAGS_MASK) != 0);
    const std::uint64_t handle = handle_flag | ++made_;
    by_handle_.insert_or_assign(handle, std::move(query));
    return handle;
}

auto TransientQueries::contains(std::uint64_t handle) const noexcept -> bool {
    return by_handle_.contains(handle);
}

auto TransientQueries::remove(std::uint64_t handle) noexcept -> bool {
    return by_handle_.erase(handle) != 0;
}

void SparseTargets::add_component(std::uint64_t component) {
    by_component_.try_emplace(component);
}

void SparseTargets::note(std::uint64_t component, std::uint64_t target) {
    const auto found = by_component_.find(component);
    if (found == by_component_.end()) { return; }
    std::vector<std::uint64_t>& words = found->second;
    const auto index = static_cast<std::uint32_t>(target);   // an id's low half: its generation is above it
    const std::size_t word = index / bits_per_word;
    if (word >= words.size()) { words.resize(word + 1); }   // every bit stays as it was if this throws
    words[word] |= std::uint64_t{1} << (index % bits_per_word);
}

auto SparseTargets::contains(std::uint64_t component) const noexcept -> bool {
    return by_component_.contains(component);
}

auto has_state(const ecs_world_t& world) noexcept -> bool {
    return ecs_get_ctx(&world) != nullptr;
}

auto state_of(ecs_world_t& world) noexcept -> WorldState& {
    return *static_cast<WorldState*>(ecs_get_ctx(&world));
}

}   // namespace loum::ecs
