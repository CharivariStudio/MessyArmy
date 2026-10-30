// The query loops running in one world. Each query has at most one (decision 28), kept here, so
// C# only ever holds the query's id; a second begin on the same query is Status::query_busy. While
// any loop runs, the world is deferred (decision 29): values already there are written at once,
// adds, removes and deletes are queued and applied, in order, when the last loop ends.
//
// The slots are reserved with the world, `max_loops` of them (decision 31): a loop never
// allocates, and one too many is Status::too_many_loops. A world's Iterations is its Flecs context,
// attached by the registry when the world is made.

#ifndef LOUM_ECS_ITERATIONS_HPP
#define LOUM_ECS_ITERATIONS_HPP

#include <array>
#include <cstdint>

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
    // Status::too_many_loops if every slot is in use.
    [[nodiscard]] auto begin(ecs_world_t& world, std::uint64_t query_id, const ecs_query_t& query) noexcept -> Status;

    // Fills `out` with the loop's next chunk; `more` is false once every chunk was given.
    // Status::not_iterating if the query's loop doesn't run.
    [[nodiscard]] auto next(std::uint64_t query_id, loum_chunk& out, bool& more) noexcept -> Status;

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
    };

    static void stop(Loop& loop) noexcept;
    static void to_chunk(Loop& loop, loum_chunk& out) noexcept;

    FixedTable<std::uint64_t, Loop> loops_;
};

// Gives a new world its Iterations, with `max_loops` slots. Throws std::bad_alloc: only called
// inside `boundary`.
void attach_iterations(ecs_world_t& world, std::int32_t max_loops);

// Whether the world has them yet: a world whose attach failed is freed without.
[[nodiscard]] auto has_iterations(const ecs_world_t& world) noexcept -> bool;

// The world's loops. Every world of the registry has them.
[[nodiscard]] auto iterations(const ecs_world_t& world) noexcept -> Iterations&;

}   // namespace loum::ecs

#endif   // LOUM_ECS_ITERATIONS_HPP
