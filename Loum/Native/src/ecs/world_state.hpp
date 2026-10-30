// Our native state for one Flecs world, kept as its Flecs context: the query loops running in it
// (decisions 28 to 31), how many queries use each entity (decision 35), so an entity a query still
// uses can't be deleted, and the deletes waiting for the loops to end (decision 37). The registry attaches it when it
// makes the world and lends it, with the world, for the length of each call (decision 36).

#ifndef LOUM_ECS_WORLD_STATE_HPP
#define LOUM_ECS_WORLD_STATE_HPP

#include <cstddef>
#include <cstdint>
#include <map>
#include <span>
#include <vector>

#include "flecs.h"

#include "iterations.hpp"
#include "loum_ecs.h"
#include "status.hpp"

namespace loum::ecs {

// The live queries, and how many of them use each entity: a term's component or fixed target, and
// every scope above it, since deleting a scope deletes what's under it (ChildOf cascades). The
// scopes are recorded when the query is made: nothing in the ABI renames or reparents an entity,
// so they can't change, and a delete is one lookup with no Flecs call.
class QueryUses {
public:
    // Records `query` and what it uses. All or nothing: throws std::bad_alloc before counting
    // anything, so it's only called inside `boundary`.
    void add(const ecs_world_t& world, std::uint64_t query, std::span<const loum_term> terms);

    // Forgets `query`. A query already forgotten (freed while a loop defers its delete, then freed
    // again) has nothing left, so nothing is uncounted twice.
    void release(std::uint64_t query) noexcept;

    // Whether `query` is a live query: made and not yet freed. A freed query's entity may outlive
    // it until the loops end (its delete is deferred), but it's no longer a query to C#.
    [[nodiscard]] auto contains(std::uint64_t query) const noexcept -> bool;

    // Whether deleting `entity` would delete something a live query uses: the entity, or what is
    // under it.
    [[nodiscard]] auto is_used_at_or_below(std::uint64_t entity) const noexcept -> bool;

private:
    std::map<std::uint64_t, std::vector<std::uint64_t>> by_query_;   // ordered: never a hash in the sim (D2)
    std::map<std::uint64_t, std::int32_t> counts_;
};

// The entities deleted while loops run (decision 37). Their delete waits for the last loop to end
// (decision 29), so Flecs still finds them alive; used as a component id or a pair target in that
// time, Flecs would queue an add after the delete and crash applying it. Reserved with the world,
// `capacity` of them, kept sorted: adding never allocates, and finding is a binary search, done
// only while loops run.
class PendingDeletes {
public:
    // Throws std::bad_alloc when the memory can't be reserved.
    explicit PendingDeletes(std::int32_t capacity);

    // Records `entity`; Status::iterating when the list is full (the caller deletes after the loop).
    [[nodiscard]] auto add(std::uint64_t entity) noexcept -> Status;

    // Whether `entity` or a scope above it awaits its delete: deleting a scope deletes what's
    // under it.
    [[nodiscard]] auto is_at_or_above(const ecs_world_t& world, std::uint64_t entity) const noexcept -> bool;

    // The last loop ended: every delete has been applied.
    void clear() noexcept { count_ = 0; }

private:
    [[nodiscard]] auto contains(std::uint64_t entity) const noexcept -> bool;
    [[nodiscard]] auto pending() const noexcept -> std::span<const std::uint64_t>;

    std::vector<std::uint64_t> slots_;   // sized once by the constructor, never resized
    std::size_t count_ = 0;              // the first count_ slots, sorted
};

// A plain aggregate: its parts guard their own state.
struct WorldState {
    Iterations loops;
    QueryUses uses;
    PendingDeletes deletes;
};

// Gives a new world its state, with `max_loops` loop slots and room for `max_pending_deletes`
// deletes while loops run; Flecs frees it in ecs_fini. Throws std::bad_alloc: only called inside
// `boundary`.
void attach_state(ecs_world_t& world, std::int32_t max_loops, std::int32_t max_pending_deletes);

// Whether the world has its state yet: a world whose attach failed is freed without one.
[[nodiscard]] auto has_state(const ecs_world_t& world) noexcept -> bool;

// O2: a reference into Flecs' context. Only the registry calls it, to lend the state to one native
// call (WorldRegistry::with) or to end the loops before freeing the world.
[[nodiscard]] auto state_of(ecs_world_t& world) noexcept -> WorldState&;

}   // namespace loum::ecs

#endif   // LOUM_ECS_WORLD_STATE_HPP
