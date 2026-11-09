// Our native state for one Flecs world, kept as its Flecs context: the query loops running in it
// (decisions 28 to 31), how many queries use each entity (decision 35), so an entity a query still
// uses can't be deleted, the deletes waiting for the loops to end (decision 37), the queries of a walk that
// have no entity (decision 383), and each sparse component's targets. The registry attaches it when it
// makes the world and lends it, with the world, for the length of each call (decision 36).

#ifndef LOUM_ECS_WORLD_STATE_HPP
#define LOUM_ECS_WORLD_STATE_HPP

#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <span>
#include <utility>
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

// A query freed with what made it, as a unique_ptr's deleter.
struct QueryFini {
    void operator()(ecs_query_t* query) const noexcept { ecs_query_fini(query); }
};
using OwnedQuery = std::unique_ptr<ecs_query_t, QueryFini>;

// The queries made for one walk between two ticks (decision 383): with no entity and no cache, so making
// and freeing one touches no id, where a query's own entity takes the id at the head of Flecs' free list
// and bumps its generation. Each is named by a handle carrying a flag bit, so it's never an entity's id.
class TransientQueries {
public:
    // Keeps `query`; returns its handle. Throws std::bad_alloc: only called inside `boundary`.
    [[nodiscard]] auto add(OwnedQuery query) -> std::uint64_t;

    // Whether `handle` names one.
    [[nodiscard]] auto contains(std::uint64_t handle) const noexcept -> bool;

    // Returns `use(const ecs_query_t&)` on the query behind `handle`, lent for the call (O2);
    // Status::not_a_query when it isn't one.
    template <class Fn>
    [[nodiscard]] auto with(std::uint64_t handle, Fn&& use) const -> Status {
        const auto found = by_handle_.find(handle);
        return found == by_handle_.end() ? Status::not_a_query : std::forward<Fn>(use)(*found->second);
    }

    // Frees the query behind `handle`: false when it isn't one.
    auto remove(std::uint64_t handle) noexcept -> bool;

    // Frees them all: the world is about to go, and takes what they use with it.
    void clear() noexcept { by_handle_.clear(); }

private:
    std::map<std::uint64_t, OwnedQuery> by_handle_;   // ordered: never a hash in the sim (D2)
    std::uint64_t made_ = 0;
};

// The targets each sparse component's pairs were given: what a save asks for one at a time, since Flecs'
// wildcard walk over a component's pairs stops at the first with no holders left, which outlives its last
// one, and would silently lose the pairs behind it. Kept here because every route to a pair passes through
// the native side. One bitmap per component, by entity index: noting a target is a lookup and a bit test, so
// one noted ahead costs a tick nothing of ours, and a target that dies leaves no entry, only its bit, for
// whatever takes its index next. So the bits say "ask this index", no more: listing them finds the id alive at
// each, which may hold no pair at all (decision 403). Flecs makes its own record of a pair at its first holder,
// and a page of it per 64 ids of its holders (decision 404).
class SparseTargets {
public:
    static constexpr std::uint32_t bits_per_word = 64;

    // `component` is sparse from now on. Throws std::bad_alloc: only called inside `boundary`.
    void add_component(std::uint64_t component);

    // Notes `target` of a pair of `component`; nothing for a component that isn't sparse. Throws
    // std::bad_alloc when its index is past the bitmap: only called inside `boundary`.
    void note(std::uint64_t component, std::uint64_t target);

    // Whether `component` is sparse.
    [[nodiscard]] auto contains(std::uint64_t component) const noexcept -> bool;

    // Returns `use(std::span<std::uint64_t>)` on a sparse component's bitmap, its words lent for the call (O2);
    // Status::bad_argument for one that isn't.
    template <class Fn>
    [[nodiscard]] auto with(std::uint64_t component, Fn&& use) -> Status {
        const auto found = by_component_.find(component);
        return found == by_component_.end() ? Status::bad_argument
                                            : std::forward<Fn>(use)(std::span<std::uint64_t>{found->second});
    }

private:
    std::map<std::uint64_t, std::vector<std::uint64_t>> by_component_;   // ordered: never a hash in the sim (D2)
};

// A plain aggregate: its parts guard their own state. `spawned` is the internal tag a prefab gets
// at its first spawn (decision 45): Flecs caches how it builds an instance, so a per-unit
// component changed on the prefab afterwards would never reach later instances. `explorer` is
// the world's Flecs Explorer REST server while it serves (decision 357), closed before the world goes.
struct WorldState {
    Iterations loops;
    QueryUses uses;
    PendingDeletes deletes;
    TransientQueries transients;
    SparseTargets targets;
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
