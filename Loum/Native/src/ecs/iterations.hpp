// The query loops running in one world. Each query has at most one (decision 28), kept here, so
// C# only ever holds the query's id; a second begin on the same query is Status::query_busy. While
// any loop runs, the world is deferred (decision 29): values already there are written at once,
// adds, removes and deletes are queued and applied, in order, when the last loop ends. A loop's chunk also gives
// columns that aren't its query's terms, a named trait's stats and bits (decision 511, `columns`).
//
// The slots are reserved with the world, `max_loops` of them (decision 31): a loop never
// allocates, and one too many is Status::too_many_loops. A world's Iterations is part of its
// WorldState (world_state.hpp).

#ifndef LOUM_ECS_ITERATIONS_HPP
#define LOUM_ECS_ITERATIONS_HPP

#include <array>
#include <cstdint>
#include <optional>
#include <span>
#include <tuple>

#include "flecs.h"

#include "fixed_table.hpp"
#include "loum_ecs.h"

namespace loum::ecs {

// Query variables are named by their index ("v0".."v7"): local to the query, so they exist in
// every build, unlike entity names.
inline constexpr std::array<const char*, LOUM_MAX_VARS> var_names{"v0", "v1", "v2", "v3", "v4", "v5", "v6", "v7"};

class Iterations {
public:
    // Throws std::bad_alloc when the slots can't be reserved.
    explicit Iterations(std::int32_t max_loops) : loops_{max_loops} {}

    [[nodiscard]] auto any() const noexcept -> bool { return loops_.any(); }

    // Starts `query`'s loop and defers the world. Status::query_busy if it already runs,
    // Status::too_many_loops if every slot is in use. A grouped query's chunks say their group;
    // `only` narrows its loop to one group (`grouped` must be true then).
    [[nodiscard]] auto begin(ecs_world_t& world, std::uint64_t query_id, const ecs_query_t& query, bool grouped,
                             std::optional<std::uint64_t> only) noexcept -> Status;

    // Fills `out` with the loop's next chunk; `more` is false once every chunk was given.
    // Status::not_iterating if the query's loop doesn't run.
    [[nodiscard]] auto next(std::uint64_t query_id, loum_chunk& out, bool& more) noexcept -> Status;

    // Decision 511: for the chunk the loop last gave, each of `ids`' column in its table (`self` 1) or else the one
    // value its rows share, their prefab's or, `relationship` not 0, its target's (`self` 0), or NULL.
    // Status::not_iterating if the loop doesn't run or gave no chunk with rows; Status::bad_argument for spans of
    // different lengths. The ids are checked by the caller.
    [[nodiscard]] auto columns(const ecs_world_t& world, std::uint64_t query_id, std::span<const std::uint64_t> ids,
                               std::uint64_t relationship, std::span<const void*> out,
                               std::span<std::uint8_t> self) const noexcept -> Status;

    // Ends `query`'s loop; the world's queued changes apply once no loop is left.
    // Status::not_iterating if it doesn't run.
    [[nodiscard]] auto end(ecs_world_t& world, std::uint64_t query_id) noexcept -> Status;

    // Ends every loop: the world is about to be freed.
    void end_all(ecs_world_t& world) noexcept;

private:
    struct Loop {
        ecs_iter_t it{};
        std::array<std::int32_t, LOUM_MAX_VARS> vars{};   // Flecs' index of v0..v7, -1 when unused
        bool done = false;                                // ecs_query_next said no more, and freed `it`
        bool grouped = false;                             // its query has group_by: chunks say their group
    };
    static_assert(std::tuple_size_v<decltype(Loop::vars)> == var_names.size(), "one slot per variable name");

    static void stop(Loop& loop) noexcept;
    static void to_chunk(Loop& loop, loum_chunk& out) noexcept;

    FixedTable<std::uint64_t, Loop> loops_;
};

}   // namespace loum::ecs

#endif   // LOUM_ECS_ITERATIONS_HPP
