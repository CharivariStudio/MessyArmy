// Our native state for one Flecs world, kept as its Flecs context: the query loops running in it
// (decisions 28 to 31), how many queries use each entity (decision 35), so an entity a query still
// uses can't be deleted, and the deletes waiting for the loops to end (decision 37). The registry attaches it when it
// makes the world and lends it, with the world, for the length of each call (decision 36).

#ifndef LOUM_ECS_WORLD_STATE_HPP
#define LOUM_ECS_WORLD_STATE_HPP

#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <span>
#include <vector>

#include "flecs.h"

#include "explorer.hpp"
#include "iterations.hpp"
#include "loum_ecs.h"
#include "status.hpp"

namespace loum::ecs {

// The live queries, and how many of them use each entity: a term's component, fixed target or
// relationship read up, and the relationship it's grouped by.
// Names are flat (decision 44), so no entity of ours has a parent and a delete never cascades: a
// delete is one lookup.
class QueryUses {
public:
    // Records `query`, what it uses and the relationship it's grouped by (0 for none). All or
    // nothing: throws std::bad_alloc before counting anything, so it's only called inside `boundary`.
    void add(std::uint64_t query, std::span<const loum_term> terms, std::uint64_t group_by);

    // Forgets `query`. A query already forgotten (freed while a loop defers its delete, then freed
    // again) has nothing left, so nothing is uncounted twice.
    void release(std::uint64_t query) noexcept;

    // Whether `query` is a live query: made and not yet freed. A freed query's entity may outlive
    // it until the loops end (its delete is deferred), but it's no longer a query to C#.
    [[nodiscard]] auto contains(std::uint64_t query) const noexcept -> bool;

    // Whether a live query uses `entity`.
    [[nodiscard]] auto is_used(std::uint64_t entity) const noexcept -> bool;

    // The relationship a live query is grouped by, 0 when it isn't (or isn't a live query).
    [[nodiscard]] auto group_by(std::uint64_t query) const noexcept -> std::uint64_t;

private:
    struct Entry {
        std::vector<std::uint64_t> used;
        std::uint64_t group_by = 0;
    };

    std::map<std::uint64_t, Entry> by_query_;   // ordered: never a hash in the sim (D2)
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

    // Whether `entity` awaits its delete.
    [[nodiscard]] auto contains(std::uint64_t entity) const noexcept -> bool;

    // The last loop ended: every delete has been applied.
    void clear() noexcept { count_ = 0; }

private:
    [[nodiscard]] auto pending() const noexcept -> std::span<const std::uint64_t>;

    std::vector<std::uint64_t> slots_;   // sized once by the constructor, never resized
    std::size_t count_ = 0;              // the first count_ slots, sorted
};

// A plain aggregate: its parts guard their own state. `spawned` is the internal tag a prefab gets
// at its first spawn (decision 45): Flecs caches how it builds an instance, so a per-unit
// component changed on the prefab afterwards would never reach later instances. `explorer` is
// the world's Flecs Explorer REST server while it serves (decision 357), closed before the world goes.
struct WorldState {
    Iterations loops;
    QueryUses uses;
    PendingDeletes deletes;
    std::uint64_t spawned = 0;
    std::unique_ptr<Explorer> explorer;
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
