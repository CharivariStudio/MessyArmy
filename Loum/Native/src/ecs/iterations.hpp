// The query loops running in one world. Each query has at most one (decision 28), kept here, so
// C# only ever holds the query's id; a second begin on the same query is LOUM_QUERY_BUSY. While
// any loop runs, the world is deferred (decision 29): values already there are written at once,
// adds, removes and deletes are queued and applied, in order, when the last loop ends.
//
// A world's Iterations is its Flecs context, attached by the registry when the world is made.

#pragma once

#include <array>
#include <cstdint>
#include <map>
#include <memory>

#include "flecs.h"
#include "loum_ecs.h"

namespace loum::ecs {

// Query variables are named by their index ("v0".."v7"): local to the query, so they exist in
// every build, unlike entity names.
inline constexpr std::array<const char*, LOUM_MAX_VARS> var_names{"v0", "v1", "v2", "v3",
                                                                  "v4", "v5", "v6", "v7"};

struct Iteration {
    ecs_iter_t it{};
    std::array<std::int32_t, LOUM_MAX_VARS> vars{};   // Flecs' index of v0..v7, -1 when unused
    bool done = false;                                 // ecs_query_next said no more, and freed `it`
};

class Iterations {
public:
    // The query's running loop, or nullptr.
    [[nodiscard]] Iteration* find(std::uint64_t query) noexcept;

    [[nodiscard]] bool any() const noexcept { return !running_.empty(); }

    // Starts `query`'s loop and defers the world; LOUM_QUERY_BUSY if it already runs. Can throw
    // std::bad_alloc, before anything started.
    [[nodiscard]] loum_status begin(ecs_world_t& world, std::uint64_t id, const ecs_query_t& query);

    // Ends `query`'s loop; the world's queued changes apply once no loop is left.
    // LOUM_NOT_ITERATING if it doesn't run.
    [[nodiscard]] loum_status end(ecs_world_t& world, std::uint64_t id) noexcept;

    // Ends every loop: the world is about to be freed.
    void end_all(ecs_world_t& world) noexcept;

private:
    static void finish(ecs_world_t& world, Iteration& iteration) noexcept;

    std::map<std::uint64_t, std::unique_ptr<Iteration>> running_;   // ordered: never a hash in the sim
};

// Gives a new world its Iterations; false when out of memory.
[[nodiscard]] bool attach_iterations(ecs_world_t& world) noexcept;

// The world's loops. Every world of the registry has them.
[[nodiscard]] Iterations& iterations(const ecs_world_t& world) noexcept;

}  // namespace loum::ecs
